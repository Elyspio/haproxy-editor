using Haproxy.Editor.Abstractions.Configurations;

namespace Haproxy.Editor.Abstractions.Data;

/// <summary>
///     A managed HAProxy cluster as listed to clients. Carries no URL or credential.
/// </summary>
public sealed record ClusterSummary
{
	public required string Id { get; init; }

	public required string Name { get; init; }

	public bool IsDefault { get; init; }

	public List<ClusterInstanceSummary> Instances { get; init; } = [];
}

public sealed record ClusterInstanceSummary
{
	public required string Name { get; init; }

	public required HaproxyInstanceRole Role { get; init; }
}

/// <summary>
///     Live state of every instance of a cluster: reachability, configuration identity and VIP ownership.
/// </summary>
public sealed record ClusterStatus
{
	public required string Id { get; init; }

	public required string Name { get; init; }

	/// <summary>
	///     Name of the instance currently answering on the VIP, when <see cref="ClusterConfig.VipUrl" /> is set and
	///     its hostname matches an instance.
	/// </summary>
	public string? VipHolder { get; init; }

	/// <summary>
	///     Why the VIP owner is unknown: probe failure or a hostname matching no instance.
	/// </summary>
	public string? VipError { get; init; }

	/// <summary>
	///     True when every reachable replica serves the primary's configuration.
	/// </summary>
	public bool InSync { get; init; }

	public List<ClusterInstanceStatus> Instances { get; init; } = [];

	public DateTimeOffset CheckedAt { get; init; }
}

public sealed record ClusterInstanceStatus
{
	public required string Name { get; init; }

	public required HaproxyInstanceRole Role { get; init; }

	public bool Reachable { get; init; }

	public string? Error { get; init; }

	public string? Hostname { get; init; }

	public string? ApiVersion { get; init; }

	public int? UptimeSeconds { get; init; }

	/// <summary>
	///     Data Plane API configuration version. Informational only: a replica's own API may count differently.
	/// </summary>
	public long? ConfigVersion { get; init; }

	/// <summary>
	///     SHA-256 of the configuration file, ignoring the Data Plane API bookkeeping header lines.
	/// </summary>
	public string? ConfigHash { get; init; }

	/// <summary>
	///     Whether this instance serves the primary's configuration. Null for the primary itself and when either
	///     side could not be read.
	/// </summary>
	public bool? InSync { get; init; }

	public bool HoldsVip { get; init; }
}
