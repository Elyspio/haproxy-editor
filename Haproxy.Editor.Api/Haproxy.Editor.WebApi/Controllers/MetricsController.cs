using Elyspio.Utils.Telemetry;
using Haproxy.Editor.Abstractions.Interfaces.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Haproxy.Editor.Controllers;

/// <summary>
///     Prometheus scrape target. Anonymous on purpose: it only exposes frontend and backend names, which the
///     HAProxy exporter already publishes, and the API is reachable from the internal network only.
/// </summary>
[ApiController]
[AllowAnonymous]
[ApiExplorerSettings(IgnoreApi = true)]
[Route("metrics")]
public sealed class MetricsController(IRouteMetricsService metrics, ILogger<MetricsController> logger) : ControllerBase
{
	[HttpGet]
	public async Task<ContentResult> Get(CancellationToken cancellationToken)
	{
		using var trace = logger.Trace();
		var body = await metrics.GetPrometheusExposition(cancellationToken);
		return Content(body, "text/plain; version=0.0.4; charset=utf-8");
	}
}
