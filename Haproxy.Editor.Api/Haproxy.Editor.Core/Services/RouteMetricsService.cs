using System.Text;
using Haproxy.Editor.Abstractions.Data;
using Haproxy.Editor.Abstractions.Interfaces.Services;
using Haproxy.Editor.Abstractions.Configurations;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using ZiggyCreatures.Caching.Fusion;

namespace Haproxy.Editor.Core.Services;

public sealed class RouteMetricsService(
	IHaproxyService haproxy,
	IClusterContext clusters,
	IOptionsMonitor<AppConfig> options,
	IFusionCache cache,
	ILogger<RouteMetricsService> logger) : IRouteMetricsService
{
	public const string MetricName = "haproxy_editor_backend_route_info";

	private const string CacheKey = "haproxy:route-metrics:v2";

	/// <summary>
	///     Prometheus scrapes every 15 seconds; caching keeps the Data Plane API at one configuration read per window.
	/// </summary>
	private static readonly TimeSpan CacheDuration = TimeSpan.FromSeconds(30);

	public async Task<string> GetPrometheusExposition(CancellationToken cancellationToken = default)
	{
		return await cache.GetOrSetAsync(
			CacheKey,
			RenderAllClusters,
			entry => entry.SetDuration(CacheDuration),
			cancellationToken);
	}

	/// <summary>
	///     One block per cluster, labelled with its id. An unreachable cluster is skipped rather than failing the
	///     scrape: its series go stale, the other clusters keep reporting.
	/// </summary>
	private async Task<string> RenderAllClusters(CancellationToken cancellationToken)
	{
		var all = options.CurrentValue.ResolveClusters();
		var multi = all.Count > 1;
		var builder = new StringBuilder(Header);

		foreach (var cluster in all)
		{
			try
			{
				using var scope = clusters.Use(cluster.Id);
				builder.Append(RenderSeries(await haproxy.GetConfig(cancellationToken), multi ? cluster.Id : null));
			}
			catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
			{
				logger.LogWarning(exception, "Skipping route metrics of HAProxy cluster {Cluster}", cluster.Id);
			}
		}

		return builder.ToString();
	}

	private static readonly string Header = new StringBuilder()
		.Append("# HELP ").Append(MetricName)
		.Append(" Frontends routing to each HAProxy backend in the live configuration. Join on proxy with haproxy_backend_* series.\n")
		.Append("# TYPE ").Append(MetricName).Append(" gauge\n")
		.ToString();

	/// <summary>
	///     Renders one series per backend. A backend appears once even when several frontends route to it, so a
	///     <c>group_left</c> join on <c>proxy</c> can never turn many-to-many.
	/// </summary>
	public static string Render(HaproxyResourceSnapshot config, string? cluster = null)
	{
		return Header + RenderSeries(config, cluster);
	}

	private static string RenderSeries(HaproxyResourceSnapshot config, string? cluster)
	{
		var defaultMode = config.Defaults.Select(d => d.Mode).FirstOrDefault(m => !string.IsNullOrWhiteSpace(m));
		var routes = config.Backends.ToDictionary(
			b => b.Name,
			_ => new SortedSet<string>(StringComparer.Ordinal),
			StringComparer.Ordinal);
		var frontendModes = new Dictionary<string, string?>(StringComparer.Ordinal);

		foreach (var frontend in config.Frontends)
		{
			var targets = frontend.BackendSwitchingRules.Select(r => r.BackendName).Append(frontend.DefaultBackend);
			foreach (var backend in targets)
			{
				if (string.IsNullOrWhiteSpace(backend)) continue;
				if (!routes.TryGetValue(backend, out var frontends)) routes[backend] = frontends = new SortedSet<string>(StringComparer.Ordinal);
				frontends.Add(frontend.Name);
				frontendModes.TryAdd(backend, frontend.Mode);
			}
		}

		var backendModes = config.Backends.ToDictionary(b => b.Name, b => b.Mode, StringComparer.Ordinal);
		var builder = new StringBuilder();


		foreach (var (backend, frontends) in routes.OrderBy(r => r.Key, StringComparer.Ordinal))
		{
			var joined = string.Join(",", frontends);
			var mode = backendModes.GetValueOrDefault(backend) ?? frontendModes.GetValueOrDefault(backend) ?? defaultMode ?? "http";
			var route = frontends.Count == 0 ? $"(unrouted) → {backend}" : $"{joined} → {backend}";

			builder.Append(MetricName)
				.Append("{proxy=\"").Append(Escape(backend))
				.Append("\",frontends=\"").Append(Escape(joined))
				.Append("\",route=\"").Append(Escape(route))
				.Append("\",mode=\"").Append(Escape(mode.ToLowerInvariant()));
			if (cluster is not null) builder.Append("\",cluster=\"").Append(Escape(cluster));
			builder.Append("\"} 1\n");
		}

		return builder.ToString();
	}

	private static string Escape(string value) => value.Replace("\\", @"\\").Replace("\"", "\\\"").Replace("\n", @"\n");
}
