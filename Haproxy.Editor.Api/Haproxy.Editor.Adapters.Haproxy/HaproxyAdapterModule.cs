using System.Net.Http.Headers;
using System.Text;
using Haproxy.Editor.Abstractions.Configurations;
using Haproxy.Editor.Abstractions.Injections;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Haproxy.Editor.Adapters.Haproxy;

public class HaproxyAdapterModule : IModule
{
	/// <inheritdoc />
	public void Load(IServiceCollection services, IConfiguration configuration)
	{
		// One named client per instance, plus one per VIP endpoint: base address, credentials and TLS policy differ
		// per node, and IHttpClientFactory keys handler pools by name. Only the set of names is read here; every
		// setting is read from the options when a client is built, so later configuration sources still apply.
		// Adding a cluster or an instance therefore needs a restart.
		var clusters = configuration.GetSection(AppConfig.Section).Get<AppConfig>()?.ResolveClusters() ?? [];
		foreach (var cluster in clusters)
		{
			foreach (var instance in cluster.Instances)
			{
				var instanceName = instance.Name;
				AddDataPlaneClient(services, HaproxyClientProvider.ClientName(cluster.Id, instanceName), cluster.Id,
					c => c.Instances.First(i => i.Name == instanceName).BaseUrl);
			}

			if (!string.IsNullOrWhiteSpace(cluster.VipUrl))
			{
				AddDataPlaneClient(services, HaproxyClientProvider.VipClientName(cluster.Id), cluster.Id, c => c.VipUrl!);
			}
		}

		services.AddSingleton<IHaproxyClientProvider, HaproxyClientProvider>();
	}

	private static void AddDataPlaneClient(IServiceCollection services, string name, string clusterId, Func<ClusterConfig, string> baseUrl)
	{
		services.AddHttpClient(name, (serviceProvider, client) =>
			{
				var cluster = Cluster(serviceProvider, clusterId);

				client.BaseAddress = new Uri(baseUrl(cluster).TrimEnd('/') + "/");
				client.Timeout = TimeSpan.FromSeconds(cluster.TimeoutSeconds);

				if (!string.IsNullOrWhiteSpace(cluster.Token))
				{
					client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", cluster.Token);
				}
				else if (!string.IsNullOrWhiteSpace(cluster.Username))
				{
					var raw = Convert.ToBase64String(Encoding.UTF8.GetBytes($"{cluster.Username}:{cluster.Password ?? string.Empty}"));
					client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Basic", raw);
				}
			})
			.ConfigurePrimaryHttpMessageHandler(serviceProvider => new HttpClientHandler
			{
				ServerCertificateCustomValidationCallback = Cluster(serviceProvider, clusterId).IgnoreTlsErrors
					? (_, _, _, _) => true
					: null
			});
	}

	private static ClusterConfig Cluster(IServiceProvider serviceProvider, string clusterId)
	{
		return serviceProvider.GetRequiredService<IOptionsMonitor<AppConfig>>().CurrentValue.ResolveClusters()
			.First(c => c.Id == clusterId);
	}
}
