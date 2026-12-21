using System.Text.Json.Serialization;

namespace Haproxy.Editor.Abstractions.Configurations;

/// <summary>
///     Represents the application configuration section.
/// </summary>
public class AppConfig
{
	/// <summary>
	///     The configuration section name.
	/// </summary>
	public const string Section = "App";

	/// <summary>
	///     Single-instance Data Plane API settings. Kept for existing deployments: when <see cref="Clusters" /> is empty,
	///     it becomes one cluster named <see cref="LegacyClusterId" /> with a single primary instance.
	/// </summary>
	public DataPlaneApiConfig? DataPlaneApi { get; init; }

	/// <summary>
	///     The HAProxy clusters this editor manages. The first one is selected when a request names none.
	/// </summary>
	public List<ClusterConfig> Clusters { get; init; } = [];

	/// <summary>
	///     Identifier of the cluster synthesized from <see cref="DataPlaneApi" />.
	/// </summary>
	public const string LegacyClusterId = "default";

	/// <summary>
	///     The effective clusters: <see cref="Clusters" />, or the legacy single instance.
	/// </summary>
	public IReadOnlyList<ClusterConfig> ResolveClusters()
	{
		if (Clusters.Count > 0) return Clusters;
		if (DataPlaneApi is null) throw new InvalidOperationException($"{Section}: configure {nameof(Clusters)} or {nameof(DataPlaneApi)}.");

		return
		[
			new ClusterConfig
			{
				Id = LegacyClusterId,
				Name = "HAProxy",
				Username = DataPlaneApi.Username,
				Password = DataPlaneApi.Password,
				Token = DataPlaneApi.Token,
				IgnoreTlsErrors = DataPlaneApi.IgnoreTlsErrors,
				TimeoutSeconds = DataPlaneApi.TimeoutSeconds,
				Instances = [new HaproxyInstanceConfig { Name = "primary", Role = HaproxyInstanceRole.Primary, BaseUrl = DataPlaneApi.BaseUrl }]
			}
		];
	}
}

/// <summary>
///     One HAProxy pair (or group) sharing a configuration: a single primary written through its Data Plane API, and
///     replicas that pull that configuration on their own and are only ever read.
/// </summary>
public class ClusterConfig
{
	/// <summary>
	///     Stable identifier, used in the <c>X-Haproxy-Cluster</c> header, metrics and stored exposures.
	/// </summary>
	public required string Id { get; init; }

	/// <summary>
	///     Display name.
	/// </summary>
	public required string Name { get; init; }

	/// <summary>
	///     Basic-auth user shared by every instance of the cluster (replicas sync the same userlist).
	/// </summary>
	public string? Username { get; init; }

	/// <summary>
	///     Basic-auth password shared by every instance of the cluster.
	/// </summary>
	public string? Password { get; init; }

	/// <summary>
	///     Bearer token, preferred over basic authentication when set.
	/// </summary>
	public string? Token { get; init; }

	/// <summary>
	///     Ignore TLS certificate validation errors.
	/// </summary>
	public bool IgnoreTlsErrors { get; init; }

	/// <summary>
	///     Request timeout, in seconds.
	/// </summary>
	public int TimeoutSeconds { get; init; } = 30;

	/// <summary>
	///     Optional Data Plane API URL reached through the cluster's floating address. Its reported hostname tells
	///     which instance currently holds the VIP. Never used for writes.
	/// </summary>
	public string? VipUrl { get; init; }

	/// <summary>
	///     The instances of the cluster. Exactly one must be <see cref="HaproxyInstanceRole.Primary" />.
	/// </summary>
	public List<HaproxyInstanceConfig> Instances { get; init; } = [];
}

/// <summary>
///     One HAProxy node of a cluster.
/// </summary>
public class HaproxyInstanceConfig
{
	/// <summary>
	///     Node name, e.g. <c>ely-proxy-01</c>. Compared to the hostname the VIP endpoint reports.
	/// </summary>
	public required string Name { get; init; }

	public HaproxyInstanceRole Role { get; init; } = HaproxyInstanceRole.Replica;

	/// <summary>
	///     The node's own Data Plane API URL. Point the primary at the node, never at the VIP: after a failover the
	///     VIP lands on a replica, whose configuration is overwritten by its next synchronization.
	/// </summary>
	public required string BaseUrl { get; init; }
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum HaproxyInstanceRole
{
	Primary,
	Replica
}

/// <summary>
///     Represents Data Plane API connectivity settings.
/// </summary>
public class DataPlaneApiConfig
{
	/// <summary>
	///     The Data Plane API base URL.
	/// </summary>
	public required string BaseUrl { get; init; }

	/// <summary>
	///     Username used for basic authentication.
	/// </summary>
	public string? Username { get; init; }

	/// <summary>
	///     Password used for basic authentication.
	/// </summary>
	public string? Password { get; init; }

	/// <summary>
	///     Bearer token used for authentication.
	/// </summary>
	public string? Token { get; init; }

	/// <summary>
	///     Ignore TLS certificate validation errors.
	/// </summary>
	public bool IgnoreTlsErrors { get; init; }

	/// <summary>
	///     Request timeout, in seconds.
	/// </summary>
	public int TimeoutSeconds { get; init; } = 30;
}

/// <summary>
///     Represents the OpenID Connect configuration.
/// </summary>
public class OidcConfig
{
	/// <summary>
	///     The expected audience for the OIDC token.
	/// </summary>
	public required string Audience { get; init; }

	/// <summary>
	///     The issuer of the OIDC token.
	/// </summary>
	public required string Issuer { get; init; }
}