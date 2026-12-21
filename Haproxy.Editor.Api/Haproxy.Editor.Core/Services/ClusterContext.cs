using Haproxy.Editor.Abstractions.Configurations;
using Haproxy.Editor.Abstractions.Exceptions;
using Haproxy.Editor.Abstractions.Interfaces.Services;
using Microsoft.Extensions.Options;

namespace Haproxy.Editor.Core.Services;

public sealed class ClusterContext(IOptionsMonitor<AppConfig> options) : IClusterContext
{
	// Static on purpose: the selection belongs to the async flow, not to this (singleton) instance.
	private static readonly AsyncLocal<string?> Selected = new();

	public ClusterConfig Current
	{
		get
		{
			var clusters = options.CurrentValue.ResolveClusters();
			var id = Selected.Value;
			return id is null ? clusters[0] : Find(clusters, id);
		}
	}

	public ClusterConfig Default => options.CurrentValue.ResolveClusters()[0];

	/// <remarks>
	///     Synchronous on purpose: an async-local written by a non-async method stays visible to its caller, which
	///     is what lets middleware and MCP tools select a cluster for everything they await afterwards.
	/// </remarks>
	public IDisposable Use(string clusterId)
	{
		Find(options.CurrentValue.ResolveClusters(), clusterId);
		var previous = Selected.Value;
		Selected.Value = clusterId;
		return new Scope(previous);
	}

	private static ClusterConfig Find(IReadOnlyList<ClusterConfig> clusters, string id)
	{
		return clusters.FirstOrDefault(c => string.Equals(c.Id, id, StringComparison.Ordinal))
			?? throw new ResourceNotFoundException($"HAProxy cluster '{id}' is not configured.");
	}

	// A struct, not a class: the namespace scan in CoreModule registers every class it finds as a singleton.
	private readonly struct Scope(string? previous) : IDisposable
	{
		public void Dispose() => Selected.Value = previous;
	}
}
