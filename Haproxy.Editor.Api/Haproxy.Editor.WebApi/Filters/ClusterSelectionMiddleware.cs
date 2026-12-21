using Haproxy.Editor.Abstractions.Exceptions;
using Haproxy.Editor.Abstractions.Interfaces.Services;

namespace Haproxy.Editor.Filters;

/// <summary>
///     Selects the HAProxy cluster of the request from the <see cref="HeaderName" /> header. Without it, the request
///     targets the default cluster, so single-cluster clients keep working unchanged.
/// </summary>
public sealed class ClusterSelectionMiddleware(RequestDelegate next)
{
	public const string HeaderName = "X-Haproxy-Cluster";

	public async Task InvokeAsync(HttpContext context, IClusterContext clusters)
	{
		var requested = context.Request.Headers[HeaderName].ToString();
		if (string.IsNullOrWhiteSpace(requested))
		{
			await next(context);
			return;
		}

		IDisposable scope;
		try
		{
			scope = clusters.Use(requested.Trim());
		}
		catch (ResourceNotFoundException exception)
		{
			await Results.Problem(statusCode: StatusCodes.Status400BadRequest, title: "Unknown HAProxy cluster.", detail: exception.Message)
				.ExecuteAsync(context);
			return;
		}

		using (scope)
		{
			await next(context);
		}
	}
}
