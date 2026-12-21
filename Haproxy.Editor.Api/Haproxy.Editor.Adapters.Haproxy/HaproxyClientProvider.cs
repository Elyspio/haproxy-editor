using Haproxy.Editor.Abstractions.Configurations;

namespace Haproxy.Editor.Adapters.Haproxy;

/// <summary>
///     Hands out Data Plane API clients by cluster and instance.
/// </summary>
public interface IHaproxyClientProvider
{
	/// <summary>
	///     The client of the cluster's single writable instance.
	/// </summary>
	HaproxyClient Primary(ClusterConfig cluster);

	HaproxyClient Instance(ClusterConfig cluster, HaproxyInstanceConfig instance);

	/// <summary>
	///     The client reaching the Data Plane API through the VIP, or null when the cluster declares none.
	/// </summary>
	HaproxyClient? Vip(ClusterConfig cluster);

	/// <summary>
	///     Reads an instance's configuration file as text. The generated client cannot: it parses this
	///     <c>text/plain</c> route as JSON.
	/// </summary>
	Task<string> ReadRawConfiguration(ClusterConfig cluster, HaproxyInstanceConfig instance, CancellationToken cancellationToken);
}

public sealed class HaproxyClientProvider(IHttpClientFactory httpClientFactory) : IHaproxyClientProvider
{
	public static string ClientName(string clusterId, string instanceName) => $"HaproxyDataPlane:{clusterId}:{instanceName}";

	public static string VipClientName(string clusterId) => $"HaproxyDataPlane:{clusterId}:vip";

	public HaproxyClient Primary(ClusterConfig cluster)
	{
		var primary = cluster.Instances.SingleOrDefault(i => i.Role == HaproxyInstanceRole.Primary)
			?? throw new InvalidOperationException($"Cluster '{cluster.Id}' must declare exactly one primary instance.");
		return Instance(cluster, primary);
	}

	public HaproxyClient Instance(ClusterConfig cluster, HaproxyInstanceConfig instance)
	{
		return Create(ClientName(cluster.Id, instance.Name));
	}

	public HaproxyClient? Vip(ClusterConfig cluster)
	{
		return string.IsNullOrWhiteSpace(cluster.VipUrl) ? null : Create(VipClientName(cluster.Id));
	}

	public async Task<string> ReadRawConfiguration(ClusterConfig cluster, HaproxyInstanceConfig instance, CancellationToken cancellationToken)
	{
		var http = httpClientFactory.CreateClient(ClientName(cluster.Id, instance.Name));
		using var request = new HttpRequestMessage(HttpMethod.Get, "services/haproxy/configuration/raw");
		request.Headers.Accept.ParseAdd("text/plain");
		using var response = await http.SendAsync(request, cancellationToken);
		response.EnsureSuccessStatusCode();
		return await response.Content.ReadAsStringAsync(cancellationToken);
	}

	private HaproxyClient Create(string name)
	{
		return new HaproxyClient(httpClientFactory.CreateClient(name)) { ReadResponseAsString = true };
	}
}
