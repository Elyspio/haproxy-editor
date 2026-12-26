using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;
using Haproxy.Editor.Abstractions.Data;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;
using Shouldly;
using Xunit;

namespace Haproxy.Editor.WebApi.Tests;

/// <summary>
///     Two instances of the API, without affinity, on the same real Data Plane API and MongoDB.
/// </summary>
public sealed class TwoInstanceTests(TwoInstanceTests.Stack stack) : IClassFixture<TwoInstanceTests.Stack>
{
	private static CancellationToken Token => TestContext.Current.CancellationToken;

	[DockerFact]
	public async Task A_save_based_on_a_configuration_the_other_instance_replaced_is_refused_as_a_conflict()
	{
		var fromA = await GetConfig(stack.A);
		var fromB = await GetConfig(stack.B);
		fromA.Backends.Add(new HaproxyBackendResource { Name = "stale_a", Mode = "http" });
		fromB.Backends.Add(new HaproxyBackendResource { Name = "stale_b", Mode = "http" });

		(await Save(stack.A, fromA)).StatusCode.ShouldBe(HttpStatusCode.OK);

		var validation = await stack.B.PostAsJsonAsync("/config/validate", fromB, Token);
		validation.StatusCode.ShouldBe(HttpStatusCode.Conflict);
		(await validation.Content.ReadAsStringAsync(Token)).ShouldContain("Reload");
		(await Save(stack.B, fromB)).StatusCode.ShouldBe(HttpStatusCode.Conflict);

		var reloaded = await GetConfig(stack.B);
		reloaded.Backends.Add(new HaproxyBackendResource { Name = "stale_b", Mode = "http" });
		(await Save(stack.B, reloaded)).StatusCode.ShouldBe(HttpStatusCode.OK);

		var names = (await GetConfig(stack.A)).Backends.Select(backend => backend.Name).ToArray();
		names.ShouldContain("stale_a");
		names.ShouldContain("stale_b");
	}

	[DockerFact]
	public async Task Simultaneous_saves_of_the_same_version_have_exactly_one_winner()
	{
		for (var round = 0; round < 5; round++)
		{
			var fromA = await GetConfig(stack.A);
			var fromB = await GetConfig(stack.B);
			fromA.Version.ShouldBe(fromB.Version);
			fromA.Backends.Add(new HaproxyBackendResource { Name = $"race_{round}_a", Mode = "http" });
			fromB.Backends.Add(new HaproxyBackendResource { Name = $"race_{round}_b", Mode = "http" });

			var answers = await Task.WhenAll(Save(stack.A, fromA), Save(stack.B, fromB));

			answers.Select(answer => answer.StatusCode).ShouldBe([HttpStatusCode.OK, HttpStatusCode.Conflict], ignoreOrder: true);
			var winner = answers[0].IsSuccessStatusCode ? "a" : "b";
			(await GetConfig(stack.B)).Backends.Where(backend => backend.Name.StartsWith($"race_{round}_", StringComparison.Ordinal))
				.Select(backend => backend.Name).ShouldBe([$"race_{round}_{winner}"]);
		}
	}

	[DockerFact]
	public async Task The_dashboard_follows_a_save_made_by_the_other_instance()
	{
		await GetDashboard(stack.B);

		var config = await GetConfig(stack.A);
		config.Frontends.Add(new HaproxyFrontendResource { Name = "fe_dashboard", Mode = "http" });
		(await Save(stack.A, config)).StatusCode.ShouldBe(HttpStatusCode.OK);

		// A frontend without a route target raises this alert.
		(await GetDashboard(stack.B)).Alerts.ShouldContain(alert => alert.Id == "frontend-empty-fe_dashboard");
	}

	[DockerFact]
	public async Task An_mcp_client_can_switch_instance_between_two_calls()
	{
		var initialize = await Mcp(stack.A, "initialize", new
		{
			protocolVersion = "2025-06-18", capabilities = new { }, clientInfo = new { name = "test", version = "1" },
		});
		initialize.Response.Headers.Contains("Mcp-Session-Id").ShouldBeFalse();

		var created = await CallTool(stack.B, "haproxy-editor_create", new { request = Exposure("mcp.example.test") });
		created.GetProperty("success").GetBoolean().ShouldBeTrue(created.ToString());
		var id = created.GetProperty("data").GetProperty("id").GetGuid();

		var read = await CallTool(stack.A, "haproxy-editor_get", new { id });
		read.GetProperty("success").GetBoolean().ShouldBeTrue(read.ToString());

		var deleted = await CallTool(stack.A, "haproxy-editor_delete", new { id });
		deleted.GetProperty("success").GetBoolean().ShouldBeTrue(deleted.ToString());
		(await stack.B.GetAsync($"/exposures/{id}", Token)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
	}

	[DockerFact]
	public async Task Simultaneous_mappings_from_both_instances_never_lose_one_that_was_accepted()
	{
		var answers = await Task.WhenAll(Enumerable.Range(0, 12).Select(index =>
			(index % 2 == 0 ? stack.A : stack.B).PostAsJsonAsync("/exposures", Exposure($"many-{index}.example.test"), Token)));

		answers.ShouldAllBe(answer => answer.StatusCode == HttpStatusCode.Created || answer.StatusCode == HttpStatusCode.Conflict);
		var accepted = await Task.WhenAll(answers.Where(answer => answer.IsSuccessStatusCode)
			.Select(answer => answer.Content.ReadFromJsonAsync<JsonElement>(Token)));
		accepted.ShouldNotBeEmpty();

		var acls = (await GetConfig(stack.B)).Frontends.Single(frontend => frontend.Name == "fe_main").Acls.Select(acl => acl.Name).ToArray();
		foreach (var exposure in accepted) acls.ShouldContain($"api_exposure_{exposure.GetProperty("id").GetGuid():N}");
	}

	[DockerFact]
	public async Task A_transaction_left_open_by_a_dead_instance_does_not_block_the_other()
	{
		var config = await GetConfig(stack.B);
		using var abandoned = await stack.DataPlane.PostAsync($"services/haproxy/transactions?version={config.Version}", null, Token);
		abandoned.StatusCode.ShouldBe(HttpStatusCode.Created);

		config.Backends.Add(new HaproxyBackendResource { Name = "after_crash", Mode = "http" });
		(await Save(stack.B, config)).StatusCode.ShouldBe(HttpStatusCode.OK);
	}

	private static object Exposure(string host) => new
	{
		frontendName = "fe_main", backendName = "be_main", matcher = new { type = ExposureMatcherType.Host, value = host },
	};

	private static async Task<HaproxyResourceSnapshot> GetConfig(HttpClient client) =>
		(await client.GetFromJsonAsync<HaproxyResourceSnapshot>("/config", Token)).ShouldNotBeNull();

	/// <summary>The runtime servers of a new backend are unknown (502) until HAProxy has reloaded.</summary>
	private static async Task<DashboardSnapshot> GetDashboard(HttpClient client)
	{
		for (var attempt = 0; ; attempt++)
		{
			using var response = await client.GetAsync("/dashboard", Token);
			if (response.StatusCode == HttpStatusCode.BadGateway && attempt < 40)
			{
				await Task.Delay(TimeSpan.FromMilliseconds(250), Token);
				continue;
			}

			response.StatusCode.ShouldBe(HttpStatusCode.OK);
			return (await response.Content.ReadFromJsonAsync<DashboardSnapshot>(Token)).ShouldNotBeNull();
		}
	}

	private static Task<HttpResponseMessage> Save(HttpClient client, HaproxyResourceSnapshot config) => client.PutAsJsonAsync("/config", config, Token);

	private static async Task<JsonElement> CallTool(HttpClient client, string name, object arguments)
	{
		var (_, message) = await Mcp(client, "tools/call", new { name, arguments });
		var text = message.GetProperty("result").GetProperty("content")[0].GetProperty("text").GetString().ShouldNotBeNull();
		return JsonDocument.Parse(text).RootElement;
	}

	private static async Task<(HttpResponseMessage Response, JsonElement Message)> Mcp(HttpClient client, string method, object parameters)
	{
		using var request = new HttpRequestMessage(HttpMethod.Post, "/mcp");
		request.Headers.Accept.ParseAdd("application/json");
		request.Headers.Accept.ParseAdd("text/event-stream");
		request.Content = JsonContent.Create(new Dictionary<string, object> { ["jsonrpc"] = "2.0", ["id"] = 1, ["method"] = method, ["params"] = parameters });
		var response = await client.SendAsync(request, Token);
		var body = await response.Content.ReadAsStringAsync(Token);
		response.StatusCode.ShouldBe(HttpStatusCode.OK, body);
		var json = body.Split('\n').FirstOrDefault(line => line.StartsWith("data:", StringComparison.Ordinal))?["data:".Length..] ?? body;
		return (response, JsonDocument.Parse(json).RootElement);
	}

	public sealed class Stack : IAsyncLifetime
	{
		private const string Username = "admin";
		private const string Password = "test-only";

		private const string HaproxyConfiguration = $"""
			global
			  daemon
			  stats socket /var/run/haproxy.sock mode 660 level admin

			defaults
			  mode http
			  timeout connect 5000
			  timeout client 50000
			  timeout server 50000

			userlist dataplaneapi
			  user {Username} insecure-password {Password}

			frontend fe_main
			  bind *:8081

			backend be_main
			  server app_1 127.0.0.1:9

			""";

		private const string DataPlaneConfiguration = $"""
			config_version: 2
			name: haproxy-editor-tests
			dataplaneapi:
			  host: 0.0.0.0
			  port: 5555
			  scheme:
			  - http
			  userlist:
			    userlist: dataplaneapi
			  user:
			  - name: {Username}
			    insecure: true
			    password: {Password}
			haproxy:
			  config_file: /usr/local/etc/haproxy/haproxy.cfg
			  haproxy_bin: /usr/local/sbin/haproxy
			  reload:
			    reload_delay: 1
			    reload_strategy: s6

			""";

		private readonly IContainer _haproxy = new ContainerBuilder("haproxytech/haproxy-alpine:s6-latest")
			.WithPortBinding(5555, true)
			.WithResourceMapping(Encoding.UTF8.GetBytes(HaproxyConfiguration.ReplaceLineEndings("\n")), "/usr/local/etc/haproxy/haproxy.cfg")
			.WithResourceMapping(Encoding.UTF8.GetBytes(DataPlaneConfiguration.ReplaceLineEndings("\n")), "/usr/local/etc/haproxy/dataplaneapi.yml")
			.WithWaitStrategy(Wait.ForUnixContainer().UntilHttpRequestIsSucceeded(request =>
				request.ForPort(5555).ForPath("/v3/info").ForStatusCode(HttpStatusCode.Unauthorized)))
			.Build();

		private readonly IContainer _mongo = new ContainerBuilder("mongo:8.0.4")
			.WithPortBinding(27017, true)
			.WithWaitStrategy(Wait.ForUnixContainer().UntilInternalTcpPortIsAvailable(27017))
			.Build();

		private readonly List<Instance> _instances = [];

		public HttpClient A { get; private set; } = null!;
		public HttpClient B { get; private set; } = null!;
		public HttpClient DataPlane { get; private set; } = null!;

		public async ValueTask InitializeAsync()
		{
			if (!DockerFactAttribute.IsDockerAvailable) return;
			await Task.WhenAll(_haproxy.StartAsync(), _mongo.StartAsync());

			var dataPlaneUrl = $"http://localhost:{_haproxy.GetMappedPublicPort(5555)}/v3/";
			DataPlane = new HttpClient { BaseAddress = new Uri(dataPlaneUrl) };
			DataPlane.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
				"Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes($"{Username}:{Password}")));

			A = Start(dataPlaneUrl);
			B = Start(dataPlaneUrl);
		}

		public async ValueTask DisposeAsync()
		{
			foreach (var instance in _instances) await instance.DisposeAsync();
			DataPlane?.Dispose();
			await _haproxy.DisposeAsync();
			await _mongo.DisposeAsync();
		}

		private HttpClient Start(string dataPlaneUrl)
		{
			var instance = new Instance(new Dictionary<string, string>
			{
				["App:DataPlaneApi:BaseUrl"] = dataPlaneUrl,
				["App:DataPlaneApi:Username"] = Username,
				["App:DataPlaneApi:Password"] = Password,
				["ConnectionStrings:MongoDB"] = $"mongodb://localhost:{_mongo.GetMappedPublicPort(27017)}/two-instances",
			});
			_instances.Add(instance);
			return instance.CreateAuthenticatedClient();
		}
	}

	private sealed class Instance(IReadOnlyDictionary<string, string> settings) : WebApplicationFactory<Program>
	{
		private const string Issuer = "https://issuer.example.test";
		private const string Client = "test-mcp";
		private const string Grant = "haproxy:quickmap:manage";
		private const string UserAudience = "haproxy-editor";
		private const string McpAudience = "https://api.example.test/mcp";
		private static readonly SymmetricSecurityKey Key = new(Encoding.UTF8.GetBytes("two-instance-tests-signing-key-0123456789"));

		public HttpClient CreateAuthenticatedClient()
		{
			var token = new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
			{
				Issuer = Issuer,
				Expires = DateTime.UtcNow.AddHours(1),
				SigningCredentials = new SigningCredentials(Key, SecurityAlgorithms.HmacSha256),
				Claims = new Dictionary<string, object>
				{
					["aud"] = new[] { UserAudience, McpAudience },
					["azp"] = Client,
					["sub"] = "test-user",
					["scope"] = Grant,
					["resource_access"] = new Dictionary<string, object> { [Client] = new Dictionary<string, object> { ["roles"] = new[] { Grant } } },
				},
			});
			var client = CreateClient();
			client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
			return client;
		}

		protected override void ConfigureWebHost(IWebHostBuilder builder)
		{
			foreach (var (key, value) in settings) builder.UseSetting(key, value);
			builder.UseSetting("Oidc:Issuer", Issuer);
			builder.UseSetting("Oidc:Audience", UserAudience);
			builder.UseSetting("McpOAuth:Issuer", Issuer);
			builder.UseSetting("McpOAuth:Resource", McpAudience);
			builder.UseSetting("McpOAuth:ClientId", Client);
			builder.UseSetting("Serilog:MinimumLevel:Default", "Warning");
			builder.UseSetting("Serilog:MinimumLevel:Override:Microsoft.AspNetCore", "Warning");

			// Signed by a local key instead of the identity provider; every other check of Program.cs still applies.
			builder.ConfigureTestServices(services =>
			{
				foreach (var scheme in new[] { "Bearer", "McpBearer" })
				{
					services.Configure<JwtBearerOptions>(scheme, options =>
					{
						options.Configuration = new OpenIdConnectConfiguration { Issuer = Issuer };
						options.TokenValidationParameters.IssuerSigningKey = Key;
					});
				}
			});
		}
	}
}
