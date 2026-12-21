using Haproxy.Editor.Abstractions.Configurations;
using Haproxy.Editor.Core.Services;
using Microsoft.Extensions.Options;
using NSubstitute;

namespace Haproxy.Editor.Core.Tests;

/// <summary>
///     The two clusters of the Elylan setup: the internal pair first (default), then the public edge pair.
/// </summary>
internal static class TestClusters
{
	public static readonly ClusterConfig Spu = new()
	{
		Id = "spu",
		Name = "Internal",
		VipUrl = "https://10.0.0.20:5555/v3",
		Instances =
		[
			new HaproxyInstanceConfig { Name = "ely-proxy-01", Role = HaproxyInstanceRole.Primary, BaseUrl = "https://ely-proxy-01:5555/v3" },
			new HaproxyInstanceConfig { Name = "ely-proxy-02", BaseUrl = "https://ely-proxy-02:5555/v3" }
		]
	};

	public static readonly ClusterConfig Pub = new()
	{
		Id = "pub",
		Name = "Public edge",
		Instances =
		[
			new HaproxyInstanceConfig { Name = "ely-edge-01", Role = HaproxyInstanceRole.Primary, BaseUrl = "https://ely-edge-01:5555/v3" },
			new HaproxyInstanceConfig { Name = "ely-edge-02", BaseUrl = "https://ely-edge-02:5555/v3" }
		]
	};

	public static IOptionsMonitor<AppConfig> Options(params ClusterConfig[] clusters)
	{
		var options = Substitute.For<IOptionsMonitor<AppConfig>>();
		options.CurrentValue.Returns(new AppConfig { Clusters = clusters.Length == 0 ? [Spu, Pub] : [.. clusters] });
		return options;
	}

	public static ClusterContext Context(params ClusterConfig[] clusters) => new(Options(clusters));
}
