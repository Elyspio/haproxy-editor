using System.Text;
using Haproxy.Editor.Abstractions.Data;
using Haproxy.Editor.Abstractions.Interfaces.Services;
using ZiggyCreatures.Caching.Fusion;

namespace Haproxy.Editor.Core.Services;

public sealed class RouteMetricsService(IHaproxyService haproxy, IFusionCache cache) : IRouteMetricsService
{
	public const string MetricName = "haproxy_editor_backend_route_info";

	private const string CacheKey = "haproxy:route-metrics:v1";

	/// <summary>
	///     Prometheus scrapes every 15 seconds; caching keeps the Data Plane API at one configuration read per window.
	/// </summary>
	private static readonly TimeSpan CacheDuration = TimeSpan.FromSeconds(30);

	public async Task<string> GetPrometheusExposition(CancellationToken cancellationToken = default)
	{
		return await cache.GetOrSetAsync(
			CacheKey,
			async token => Render(await haproxy.GetConfig(token)),
			options => options.SetDuration(CacheDuration),
			cancellationToken);
	}

	/// <summary>
	///     Renders one series per backend. A backend appears once even when several frontends route to it, so a
	///     <c>group_left</c> join on <c>proxy</c> can never turn many-to-many.
	/// </summary>
	public static string Render(HaproxyResourceSnapshot config)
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
		var builder = new StringBuilder()
			.Append("# HELP ").Append(MetricName)
			.Append(" Frontends routing to each HAProxy backend in the live configuration. Join on proxy with haproxy_backend_* series.\n")
			.Append("# TYPE ").Append(MetricName).Append(" gauge\n");

		foreach (var (backend, frontends) in routes.OrderBy(r => r.Key, StringComparer.Ordinal))
		{
			var joined = string.Join(",", frontends);
			var mode = backendModes.GetValueOrDefault(backend) ?? frontendModes.GetValueOrDefault(backend) ?? defaultMode ?? "http";
			var route = frontends.Count == 0 ? $"(unrouted) → {backend}" : $"{joined} → {backend}";

			builder.Append(MetricName)
				.Append("{proxy=\"").Append(Escape(backend))
				.Append("\",frontends=\"").Append(Escape(joined))
				.Append("\",route=\"").Append(Escape(route))
				.Append("\",mode=\"").Append(Escape(mode.ToLowerInvariant()))
				.Append("\"} 1\n");
		}

		return builder.ToString();
	}

	private static string Escape(string value) => value.Replace("\\", @"\\").Replace("\"", "\\\"").Replace("\n", @"\n");
}
