using Haproxy.Editor.Abstractions.Configurations;
using Haproxy.Editor.Abstractions.Data;

namespace Haproxy.Editor.Abstractions.Interfaces.Services;

/// <summary>
///     The cluster the current operation targets. Ambient (async-local) so the singleton services keep their
///     signatures: the HTTP pipeline and MCP tools select a cluster, everything below reads it.
/// </summary>
public interface IClusterContext
{
	/// <summary>
	///     The selected cluster, or the default one when nothing selected it.
	/// </summary>
	ClusterConfig Current { get; }

	/// <summary>
	///     The first configured cluster, used when nothing is selected.
	/// </summary>
	ClusterConfig Default { get; }

	/// <summary>
	///     Selects a cluster until the returned scope is disposed.
	/// </summary>
	/// <exception cref="Exceptions.ResourceNotFoundException">The cluster is not configured.</exception>
	IDisposable Use(string clusterId);
}

public interface IClusterService
{
	IReadOnlyList<ClusterSummary> List();

	/// <summary>
	///     Probes every instance of the cluster. Never throws for an unreachable instance: it is reported instead.
	/// </summary>
	Task<ClusterStatus> GetStatus(string clusterId, CancellationToken cancellationToken = default);
}
