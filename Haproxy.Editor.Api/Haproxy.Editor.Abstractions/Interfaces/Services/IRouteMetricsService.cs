namespace Haproxy.Editor.Abstractions.Interfaces.Services;

/// <summary>
///     Publishes the frontend to backend routing of the live HAProxy configuration as Prometheus metrics.
/// </summary>
/// <remarks>
///     HAProxy's built-in exporter labels backend counters with the backend name only, so it cannot tell which
///     frontend a request came through. Joining its <c>haproxy_backend_*</c> series on <c>proxy</c> with the info
///     metric rendered here adds that missing <c>frontends</c> label.
/// </remarks>
public interface IRouteMetricsService
{
	/// <summary>
	///     Renders the routing info metric in the Prometheus text exposition format.
	/// </summary>
	/// <param name="cancellationToken">Token that cancels the request.</param>
	/// <returns>The exposition body, ready to serve on <c>/metrics</c>.</returns>
	Task<string> GetPrometheusExposition(CancellationToken cancellationToken = default);
}
