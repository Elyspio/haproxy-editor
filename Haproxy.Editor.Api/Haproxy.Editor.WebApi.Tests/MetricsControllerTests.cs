using System.Reflection;
using Haproxy.Editor.Abstractions.Interfaces.Services;
using Haproxy.Editor.Controllers;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging.Abstractions;
using Shouldly;
using Xunit;

namespace Haproxy.Editor.WebApi.Tests;

public sealed class MetricsControllerTests
{
	[Fact]
	public void Metrics_endpoint_is_anonymous_and_hidden_from_the_api_description()
	{
		typeof(MetricsController).GetCustomAttribute<AllowAnonymousAttribute>().ShouldNotBeNull();
		typeof(MetricsController).GetCustomAttribute<ApiExplorerSettingsAttribute>()?.IgnoreApi.ShouldBe(true);
	}

	[Fact]
	public async Task Get_serves_the_exposition_as_prometheus_text()
	{
		var controller = new MetricsController(new StubRouteMetricsService("metric 1\n"), NullLogger<MetricsController>.Instance);

		var result = await controller.Get(TestContext.Current.CancellationToken);

		result.Content.ShouldBe("metric 1\n");
		result.ContentType.ShouldBe("text/plain; version=0.0.4; charset=utf-8");
	}

	private sealed class StubRouteMetricsService(string body) : IRouteMetricsService
	{
		public Task<string> GetPrometheusExposition(CancellationToken cancellationToken = default) => Task.FromResult(body);
	}
}
