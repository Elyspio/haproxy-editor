using Elyspio.Utils.Telemetry;
using Haproxy.Editor.Abstractions.Data;
using Haproxy.Editor.Abstractions.Interfaces.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Haproxy.Editor.Controllers;

[ApiController]
[Authorize]
[Route("clusters")]
public sealed class ClustersController(IClusterService clusters, ILogger<ClustersController> logger) : ControllerBase
{
	[HttpGet(Name = "ListClusters")]
	public IReadOnlyList<ClusterSummary> List()
	{
		using var trace = logger.Trace();
		return clusters.List();
	}

	[HttpGet("{clusterId}/status", Name = "GetClusterStatus")]
	public async Task<ClusterStatus> GetStatus(string clusterId, CancellationToken cancellationToken)
	{
		using var trace = logger.Trace($"{Log.F(clusterId)}");
		return await clusters.GetStatus(clusterId, cancellationToken);
	}
}
