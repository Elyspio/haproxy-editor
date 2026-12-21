using Haproxy.Editor.Abstractions.Data;
using Haproxy.Editor.Abstractions.Interfaces.Services;
using Haproxy.Editor.Core.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using Shouldly;
using Xunit;
using ZiggyCreatures.Caching.Fusion;

namespace Haproxy.Editor.Core.Tests;

public class RouteMetricsServiceTests
{
	[Fact]
	public void Render_emits_one_series_per_backend_with_every_frontend_that_routes_to_it()
	{
		var config = new HaproxyResourceSnapshot
		{
			Defaults = [new HaproxyDefaultsResource { Name = "defaults", Mode = "http" }],
			Frontends =
			[
				new HaproxyFrontendResource
				{
					Name = "https",
					Mode = "http",
					DefaultBackend = "default_error",
					BackendSwitchingRules =
					[
						new HaproxyBackendSwitchingRuleResource { BackendName = "kube", Cond = "if", CondTest = "host_a" },
						new HaproxyBackendSwitchingRuleResource { BackendName = "kube", Cond = "if", CondTest = "host_b" },
						new HaproxyBackendSwitchingRuleResource { BackendName = "registry", Cond = "if", CondTest = "host_c" },
					],
				},
				new HaproxyFrontendResource { Name = "fg_postgres", Mode = "tcp", DefaultBackend = "postgres" },
				new HaproxyFrontendResource { Name = "http", Mode = "http", DefaultBackend = "kube" },
			],
			Backends =
			[
				new HaproxyBackendResource { Name = "kube" },
				new HaproxyBackendResource { Name = "registry" },
				new HaproxyBackendResource { Name = "postgres", Mode = "tcp" },
				new HaproxyBackendResource { Name = "default_error" },
			],
		};

		var lines = RouteMetricsService.Render(config).Split('\n', StringSplitOptions.RemoveEmptyEntries);

		lines.ShouldBe([
			"# HELP haproxy_editor_backend_route_info Frontends routing to each HAProxy backend in the live configuration. Join on proxy with haproxy_backend_* series.",
			"# TYPE haproxy_editor_backend_route_info gauge",
			"haproxy_editor_backend_route_info{proxy=\"default_error\",frontends=\"https\",route=\"https → default_error\",mode=\"http\"} 1",
			"haproxy_editor_backend_route_info{proxy=\"kube\",frontends=\"http,https\",route=\"http,https → kube\",mode=\"http\"} 1",
			"haproxy_editor_backend_route_info{proxy=\"postgres\",frontends=\"fg_postgres\",route=\"fg_postgres → postgres\",mode=\"tcp\"} 1",
			"haproxy_editor_backend_route_info{proxy=\"registry\",frontends=\"https\",route=\"https → registry\",mode=\"http\"} 1",
		]);
	}

	[Fact]
	public void Render_keeps_unrouted_backends_takes_the_frontend_mode_and_escapes_label_values()
	{
		var config = new HaproxyResourceSnapshot
		{
			Frontends = [new HaproxyFrontendResource { Name = "k3s_api", Mode = "TCP", DefaultBackend = "k3s\"api" }],
			Backends = [new HaproxyBackendResource { Name = "k3s\"api" }, new HaproxyBackendResource { Name = "spare" }],
		};

		var output = RouteMetricsService.Render(config);

		output.ShouldContain("haproxy_editor_backend_route_info{proxy=\"k3s\\\"api\",frontends=\"k3s_api\",route=\"k3s_api → k3s\\\"api\",mode=\"tcp\"} 1\n");
		output.ShouldContain("haproxy_editor_backend_route_info{proxy=\"spare\",frontends=\"\",route=\"(unrouted) → spare\",mode=\"http\"} 1\n");
	}

	[Fact]
	public async Task GetPrometheusExposition_reads_the_configuration_once_per_cache_window()
	{
		var haproxy = Substitute.For<IHaproxyService>();
		haproxy.GetConfig(Arg.Any<CancellationToken>()).Returns(new HaproxyResourceSnapshot { Backends = [new HaproxyBackendResource { Name = "kube" }] });
		await using var provider = new ServiceCollection().AddFusionCache().Services.BuildServiceProvider();
		var service = new RouteMetricsService(haproxy, TestClusters.Context(TestClusters.Spu), TestClusters.Options(TestClusters.Spu), provider.GetRequiredService<IFusionCache>(), NullLogger<RouteMetricsService>.Instance);

		var first = await service.GetPrometheusExposition(TestContext.Current.CancellationToken);
		var second = await service.GetPrometheusExposition(TestContext.Current.CancellationToken);

		second.ShouldBe(first);
		first.ShouldContain("proxy=\"kube\"");
		await haproxy.Received(1).GetConfig(Arg.Any<CancellationToken>());
	}
}
