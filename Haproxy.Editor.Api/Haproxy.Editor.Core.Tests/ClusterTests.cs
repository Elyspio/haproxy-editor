using Haproxy.Editor.Abstractions.Configurations;
using Haproxy.Editor.Abstractions.Data;
using Haproxy.Editor.Abstractions.Exceptions;
using Haproxy.Editor.Abstractions.Interfaces.Services;
using Haproxy.Editor.Core.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using Shouldly;
using Xunit;
using ZiggyCreatures.Caching.Fusion;
using Generated = Haproxy.Editor.Adapters.Haproxy;

namespace Haproxy.Editor.Core.Tests;

public class ClusterContextTests
{
	[Fact]
	public void Current_is_the_first_cluster_until_one_is_selected()
	{
		var context = TestClusters.Context();

		context.Current.Id.ShouldBe("spu");
		using (context.Use("pub"))
		{
			context.Current.Id.ShouldBe("pub");
		}

		context.Current.Id.ShouldBe("spu");
	}

	[Fact]
	public async Task Selection_flows_into_awaited_calls_but_not_into_concurrent_flows()
	{
		var context = TestClusters.Context();
		var other = Task.Run(async () =>
		{
			await Task.Delay(50, TestContext.Current.CancellationToken);
			return context.Current.Id;
		}, TestContext.Current.CancellationToken);

		using (context.Use("pub"))
		{
			await Task.Yield();
			context.Current.Id.ShouldBe("pub");
		}

		(await other).ShouldBe("spu");
	}

	[Fact]
	public void Selecting_an_unknown_cluster_fails()
	{
		Should.Throw<ResourceNotFoundException>(() => TestClusters.Context().Use("nope"));
	}

	[Fact]
	public void Legacy_single_instance_settings_become_the_default_cluster()
	{
		var config = new AppConfig { DataPlaneApi = new DataPlaneApiConfig { BaseUrl = "https://proxy:5555/v3", Username = "admin" } };

		var cluster = config.ResolveClusters().ShouldHaveSingleItem();

		cluster.Id.ShouldBe(AppConfig.LegacyClusterId);
		cluster.Username.ShouldBe("admin");
		cluster.Instances.ShouldHaveSingleItem().Role.ShouldBe(HaproxyInstanceRole.Primary);
	}
}

public class ClusterServiceTests
{
	private const string PrimaryConfig = "# _md5hash=aaa\n# _version=84\n# Dataplaneapi managed File\nglobal\n  daemon\n";

	[Fact]
	public void Fingerprint_ignores_the_data_plane_bookkeeping_headers()
	{
		var primary = ClusterService.Fingerprint(PrimaryConfig);
		var replica = ClusterService.Fingerprint("# _md5hash=bbb\r\n# _version=3\r\n# Dataplaneapi managed File\r\nglobal\r\n  daemon\r\n");

		replica.Hash.ShouldBe(primary.Hash);
		primary.Version.ShouldBe(84);
		replica.Version.ShouldBe(3);
		ClusterService.Fingerprint(PrimaryConfig.Replace("daemon", "nbthread 2")).Hash.ShouldNotBe(primary.Hash);
	}

	[Fact]
	public async Task GetStatus_reports_sync_state_and_the_vip_holder_per_instance()
	{
		var clients = Substitute.For<Generated.IHaproxyClientProvider>();
		Answer(clients, "ely-proxy-01", "ely-proxy-01", PrimaryConfig);
		Answer(clients, "ely-proxy-02", "ely-proxy-02", PrimaryConfig.Replace("_version=84", "_version=12"));
		var vip = Substitute.For<Generated.HaproxyClient>(new HttpClient());
		vip.GetInfoAsync(Arg.Any<CancellationToken>()).Returns(Info("ely-proxy-01"));
		clients.Vip(TestClusters.Spu).Returns(vip);

		var status = await Service(clients).GetStatus("spu", TestContext.Current.CancellationToken);

		status.InSync.ShouldBeTrue();
		status.VipHolder.ShouldBe("ely-proxy-01");
		status.Instances.Single(i => i.Name == "ely-proxy-01").InSync.ShouldBeNull();
		status.Instances.Single(i => i.Name == "ely-proxy-01").HoldsVip.ShouldBeTrue();
		status.Instances.Single(i => i.Name == "ely-proxy-02").InSync.ShouldBe(true);
		status.Instances.Single(i => i.Name == "ely-proxy-02").ConfigVersion.ShouldBe(12);
	}

	[Fact]
	public async Task GetStatus_reports_an_unreachable_or_drifted_replica_without_failing()
	{
		var clients = Substitute.For<Generated.IHaproxyClientProvider>();
		Answer(clients, "ely-edge-01", "ely-edge-01", PrimaryConfig);
		var replica = Substitute.For<Generated.HaproxyClient>(new HttpClient());
		replica.GetInfoAsync(Arg.Any<CancellationToken>()).ThrowsAsync(new HttpRequestException("Connection refused"));
		clients.Instance(TestClusters.Pub, Arg.Is<HaproxyInstanceConfig>(i => i.Name == "ely-edge-02")).Returns(replica);
		clients.ReadRawConfiguration(TestClusters.Pub, Arg.Is<HaproxyInstanceConfig>(i => i.Name == "ely-edge-02"), Arg.Any<CancellationToken>())
			.ThrowsAsync(new HttpRequestException("Connection refused"));

		var status = await Service(clients).GetStatus("pub", TestContext.Current.CancellationToken);

		status.InSync.ShouldBeFalse();
		status.VipHolder.ShouldBeNull();
		var edge2 = status.Instances.Single(i => i.Name == "ely-edge-02");
		edge2.Reachable.ShouldBeFalse();
		edge2.Error.ShouldBe("Connection refused");
		edge2.InSync.ShouldBeNull();
	}

	[Fact]
	public async Task GetStatus_flags_a_vip_answering_as_an_unknown_host()
	{
		var clients = Substitute.For<Generated.IHaproxyClientProvider>();
		Answer(clients, "ely-proxy-01", "ely-proxy-01", PrimaryConfig);
		Answer(clients, "ely-proxy-02", "ely-proxy-02", PrimaryConfig.Replace("daemon", "nbthread 2"));
		var vip = Substitute.For<Generated.HaproxyClient>(new HttpClient());
		vip.GetInfoAsync(Arg.Any<CancellationToken>()).Returns(Info("proxy-backup"));
		clients.Vip(TestClusters.Spu).Returns(vip);

		var status = await Service(clients).GetStatus("spu", TestContext.Current.CancellationToken);

		status.InSync.ShouldBeFalse();
		status.Instances.Single(i => i.Name == "ely-proxy-02").InSync.ShouldBe(false);
		status.VipHolder.ShouldBeNull();
		status.VipError.ShouldNotBeNull();
		status.VipError.ShouldContain("proxy-backup", Case.Sensitive);
	}

	[Fact]
	public void List_exposes_no_url_and_marks_the_first_cluster_default()
	{
		var list = Service(Substitute.For<Generated.IHaproxyClientProvider>()).List();

		list.Select(c => c.Id).ShouldBe(["spu", "pub"]);
		list[0].IsDefault.ShouldBeTrue();
		list[1].IsDefault.ShouldBeFalse();
		list[1].Instances.Select(i => i.Role).ShouldBe([HaproxyInstanceRole.Primary, HaproxyInstanceRole.Replica]);
	}

	private static ClusterService Service(Generated.IHaproxyClientProvider clients)
	{
		return new ClusterService(TestClusters.Options(), clients, NullLogger<ClusterService>.Instance);
	}

	private static void Answer(Generated.IHaproxyClientProvider clients, string instance, string hostname, string raw)
	{
		var cluster = instance.StartsWith("ely-edge", StringComparison.Ordinal) ? TestClusters.Pub : TestClusters.Spu;
		var client = Substitute.For<Generated.HaproxyClient>(new HttpClient());
		client.GetInfoAsync(Arg.Any<CancellationToken>()).Returns(Info(hostname));
		clients.Instance(cluster, Arg.Is<HaproxyInstanceConfig>(i => i.Name == instance)).Returns(client);
		clients.ReadRawConfiguration(cluster, Arg.Is<HaproxyInstanceConfig>(i => i.Name == instance), Arg.Any<CancellationToken>()).Returns(raw);
	}

	private static Generated.Info Info(string hostname) => new()
	{
		Api = new Generated.Api { Version = "v3.1.14" },
		System = new Generated.SystemX { Hostname = hostname, Uptime = 3600 }
	};
}

public class MultiClusterRouteMetricsTests
{
	[Fact]
	public async Task Every_cluster_is_rendered_with_its_label_and_a_failing_one_is_skipped()
	{
		var context = TestClusters.Context();
		var haproxy = Substitute.For<IHaproxyService>();
		haproxy.GetConfig(Arg.Any<CancellationToken>()).Returns(_ => context.Current.Id == "spu"
			? Task.FromResult(new HaproxyResourceSnapshot { Backends = [new HaproxyBackendResource { Name = "kube" }] })
			: Task.FromException<HaproxyResourceSnapshot>(new UpstreamDependencyException("edge down")));
		await using var provider = new ServiceCollection().AddFusionCache().Services.BuildServiceProvider();
		var service = new RouteMetricsService(haproxy, context, TestClusters.Options(), provider.GetRequiredService<IFusionCache>(),
			NullLogger<RouteMetricsService>.Instance);

		var output = await service.GetPrometheusExposition(TestContext.Current.CancellationToken);

		output.ShouldContain("proxy=\"kube\"", Case.Sensitive);
		output.ShouldContain("cluster=\"spu\"} 1\n", Case.Sensitive);
		output.ShouldNotContain("cluster=\"pub\"", Case.Sensitive);
		output.Split("# TYPE ").Length.ShouldBe(2);
		haproxy.ReceivedCalls().Count().ShouldBe(2);
	}

	[Fact]
	public void A_single_cluster_keeps_the_label_free_series()
	{
		RouteMetricsService.Render(new HaproxyResourceSnapshot { Backends = [new HaproxyBackendResource { Name = "kube" }] })
			.ShouldNotContain("cluster=", Case.Sensitive);
	}
}

public class ExposureClusterTests
{
	[Fact]
	public async Task List_keeps_the_selected_cluster_and_treats_unlabelled_exposures_as_default()
	{
		var context = TestClusters.Context();
		var repository = Substitute.For<IExposureRepository>();
		repository.ListAll(Arg.Any<CancellationToken>()).Returns([Exposure(null), Exposure("spu"), Exposure("pub")]);
		var service = Service(context, repository, Substitute.For<IHaproxyService>());

		var spu = await service.List(TestContext.Current.CancellationToken);
		IReadOnlyCollection<ExposureResource> pub;
		using (context.Use("pub")) pub = await service.List(TestContext.Current.CancellationToken);

		spu.Select(e => e.ClusterId).ShouldBe(["spu", "spu"]);
		pub.ShouldHaveSingleItem().ClusterId.ShouldBe("pub");
	}

	[Fact]
	public async Task Delete_writes_to_the_exposure_cluster_whatever_the_caller_selected()
	{
		var context = TestClusters.Context();
		var exposure = Exposure("pub") with { FrontendName = "https" };
		var repository = Substitute.For<IExposureRepository>();
		repository.Get("client", exposure.Id, Arg.Any<CancellationToken>()).Returns(exposure);
		var seen = new List<string>();
		var haproxy = Substitute.For<IHaproxyService>();
		haproxy.GetConfig(Arg.Any<CancellationToken>()).Returns(_ =>
		{
			seen.Add(context.Current.Id);
			return new HaproxyResourceSnapshot
			{
				Frontends =
				[
					new HaproxyFrontendResource
					{
						Name = "https",
						BackendSwitchingRules = [new HaproxyBackendSwitchingRuleResource { BackendName = "kube", Cond = "if", CondTest = exposure.RuleCondition }]
					}
				],
				Backends = [new HaproxyBackendResource { Name = "kube" }]
			};
		});
		haproxy.SaveConfig(Arg.Any<HaproxyResourceSnapshot>(), Arg.Any<CancellationToken>()).Returns(call =>
		{
			seen.Add(context.Current.Id);
			return call.Arg<HaproxyResourceSnapshot>();
		});

		(await Service(context, repository, haproxy).Delete("client", exposure.Id, TestContext.Current.CancellationToken)).ShouldBeTrue();

		seen.ShouldBe(["pub", "pub"]);
		context.Current.Id.ShouldBe("spu");
	}

	private static ExposureService Service(IClusterContext context, IExposureRepository repository, IHaproxyService haproxy)
	{
		var mutationLock = Substitute.For<IExposureMutationLock>();
		var lease = Substitute.For<IExposureMutationLease>();
		lease.LeaseLost.Returns(CancellationToken.None);
		mutationLock.Acquire(Arg.Any<CancellationToken>()).Returns(lease);
		return new ExposureService(haproxy, repository, mutationLock, context, NullLogger<ExposureService>.Instance);
	}

	private static ManagedExposure Exposure(string? cluster) => new()
	{
		Id = Guid.NewGuid(),
		ClusterId = cluster,
		OwnerClientId = "client",
		FrontendName = "https",
		BackendName = "kube",
		AclReferences = ["is_kube"],
		RuleCondition = "is_kube",
		CreatedAt = DateTimeOffset.UnixEpoch,
		UpdatedAt = DateTimeOffset.UnixEpoch
	};
}
