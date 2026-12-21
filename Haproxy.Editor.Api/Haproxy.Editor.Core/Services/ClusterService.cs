using System.Security.Cryptography;
using System.Text;
using Elyspio.Utils.Telemetry;
using Haproxy.Editor.Abstractions.Configurations;
using Haproxy.Editor.Abstractions.Data;
using Haproxy.Editor.Abstractions.Exceptions;
using Haproxy.Editor.Abstractions.Interfaces.Services;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Generated = Haproxy.Editor.Adapters.Haproxy;

namespace Haproxy.Editor.Core.Services;

public sealed class ClusterService(
	IOptionsMonitor<AppConfig> options,
	Generated.IHaproxyClientProvider clients,
	ILogger<ClusterService> logger) : IClusterService
{
	private const string VersionHeader = "# _version=";
	private const string HashHeader = "# _md5hash=";

	public IReadOnlyList<ClusterSummary> List()
	{
		return options.CurrentValue.ResolveClusters()
			.Select((cluster, index) => new ClusterSummary
			{
				Id = cluster.Id,
				Name = cluster.Name,
				IsDefault = index == 0,
				Instances = cluster.Instances.Select(i => new ClusterInstanceSummary { Name = i.Name, Role = i.Role }).ToList()
			})
			.ToList();
	}

	public async Task<ClusterStatus> GetStatus(string clusterId, CancellationToken cancellationToken = default)
	{
		using var _ = logger.Trace($"{Log.F(clusterId)}");

		var cluster = options.CurrentValue.ResolveClusters().FirstOrDefault(c => c.Id == clusterId)
			?? throw new ResourceNotFoundException($"HAProxy cluster '{clusterId}' is not configured.");

		var probes = cluster.Instances.Select(instance => Probe(cluster, instance, cancellationToken)).ToArray();
		var vipTask = ProbeVip(cluster, cancellationToken);
		var instances = await Task.WhenAll(probes);
		var (vipHostname, vipError) = await vipTask;

		var primaryHash = instances.FirstOrDefault(i => i.Role == HaproxyInstanceRole.Primary)?.ConfigHash;
		var vipHolder = vipHostname is null ? null : instances.FirstOrDefault(i => Matches(i, vipHostname))?.Name;
		if (vipHostname is not null && vipHolder is null) vipError = $"The VIP answers as '{vipHostname}', which matches no instance.";

		var statuses = instances
			.Select(i => i with
			{
				InSync = i.Role == HaproxyInstanceRole.Primary || primaryHash is null || i.ConfigHash is null
					? null
					: string.Equals(i.ConfigHash, primaryHash, StringComparison.Ordinal),
				HoldsVip = i.Name == vipHolder
			})
			.ToList();

		return new ClusterStatus
		{
			Id = cluster.Id,
			Name = cluster.Name,
			VipHolder = vipHolder,
			VipError = vipError,
			InSync = primaryHash is not null && statuses.Where(s => s.Role == HaproxyInstanceRole.Replica).All(s => s.InSync == true),
			Instances = statuses,
			CheckedAt = DateTimeOffset.UtcNow
		};
	}

	/// <summary>
	///     Hash of the configuration without the Data Plane API's own header lines, so a replica whose API rewrote
	///     its version counter still compares equal to the file it copied.
	/// </summary>
	public static (string Hash, long? Version) Fingerprint(string raw)
	{
		long? version = null;
		var body = new StringBuilder(raw.Length);
		foreach (var line in raw.ReplaceLineEndings("\n").Split('\n'))
		{
			if (line.StartsWith(VersionHeader, StringComparison.Ordinal))
			{
				if (long.TryParse(line.AsSpan(VersionHeader.Length), out var parsed)) version = parsed;
				continue;
			}

			if (line.StartsWith(HashHeader, StringComparison.Ordinal)) continue;
			body.Append(line).Append('\n');
		}

		var hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(body.ToString().TrimEnd('\n'))));
		return (hash, version);
	}

	private static bool Matches(ClusterInstanceStatus instance, string hostname)
	{
		return string.Equals(instance.Hostname, hostname, StringComparison.OrdinalIgnoreCase)
			|| string.Equals(instance.Name, hostname, StringComparison.OrdinalIgnoreCase);
	}

	private async Task<ClusterInstanceStatus> Probe(ClusterConfig cluster, HaproxyInstanceConfig instance, CancellationToken cancellationToken)
	{
		try
		{
			var infoTask = clients.Instance(cluster, instance).GetInfoAsync(cancellationToken);
			var rawTask = clients.ReadRawConfiguration(cluster, instance, cancellationToken);
			var info = await infoTask;
			var (hash, version) = Fingerprint(await rawTask);

			return new ClusterInstanceStatus
			{
				Name = instance.Name,
				Role = instance.Role,
				Reachable = true,
				Hostname = info.System?.Hostname,
				ApiVersion = info.Api?.Version,
				UptimeSeconds = info.System?.Uptime,
				ConfigVersion = version,
				ConfigHash = hash
			};
		}
		catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
		{
			logger.LogWarning(exception, "Probing HAProxy instance {Cluster}/{Instance} failed", cluster.Id, instance.Name);
			return new ClusterInstanceStatus
			{
				Name = instance.Name,
				Role = instance.Role,
				Reachable = false,
				Error = exception.Message
			};
		}
	}

	private async Task<(string? Hostname, string? Error)> ProbeVip(ClusterConfig cluster, CancellationToken cancellationToken)
	{
		var vip = clients.Vip(cluster);
		if (vip is null) return (null, null);

		try
		{
			var info = await vip.GetInfoAsync(cancellationToken);
			return (info.System?.Hostname, info.System?.Hostname is null ? "The VIP endpoint reported no hostname." : null);
		}
		catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
		{
			logger.LogWarning(exception, "Probing the VIP of HAProxy cluster {Cluster} failed", cluster.Id);
			return (null, exception.Message);
		}
	}
}
