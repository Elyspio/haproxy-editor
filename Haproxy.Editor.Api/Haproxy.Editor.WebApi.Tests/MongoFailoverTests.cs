using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;
using Haproxy.Editor.Abstractions.Data;
using Haproxy.Editor.Abstractions.Exceptions;
using Haproxy.Editor.Abstractions.Interfaces.Services;
using Haproxy.Editor.Adapters.MongoDB;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Bson;
using MongoDB.Driver;
using Shouldly;
using Xunit;

namespace Haproxy.Editor.WebApi.Tests;

/// <summary>
///     A replica set whose primary goes silent: its connections stay open and nothing answers, as after a power cut.
/// </summary>
public sealed class MongoFailoverTests
{
	private static CancellationToken Token => TestContext.Current.CancellationToken;

	[Fact]
	public void Socket_timeout_is_bounded_unless_the_connection_string_sets_it()
	{
		using var byDefault = Services("mongodb://localhost:1/db");
		using var chosen = Services("mongodb://localhost:1/db?socketTimeoutMS=25000");

		byDefault.GetRequiredService<IMongoClient>().Settings.SocketTimeout.ShouldBe(TimeSpan.FromSeconds(10));
		chosen.GetRequiredService<IMongoClient>().Settings.SocketTimeout.ShouldBe(TimeSpan.FromSeconds(25));
	}

	[DockerFact]
	public async Task Requests_and_lock_claims_recover_when_the_primary_vanishes_without_closing_its_connections()
	{
		await using var replicaSet = await ReplicaSet.Start();
		await using var services = Services(replicaSet.ConnectionString());
		var repository = services.GetRequiredService<IExposureRepository>();
		var mutationLock = services.GetRequiredService<IExposureMutationLock>();
		var existing = Exposure();
		await repository.Create(existing, Token);
		await (await mutationLock.Acquire(Token)).DisposeAsync();

		await replicaSet.SilencePrimary();
		var elapsed = Stopwatch.StartNew();
		var added = Exposure();
		var claim = AcquireWithRetry(mutationLock);
		await Task.WhenAll(
				repository.ListAll(Token),
				repository.Create(added, Token),
				repository.Replace(existing with { BackendName = "be_new" }, Token),
				claim)
			.WaitAsync(TimeSpan.FromSeconds(60), Token);
		TestContext.Current.TestOutputHelper?.WriteLine($"Recovered after {elapsed.Elapsed.TotalSeconds:F1} s");

		await Should.ThrowAsync<ResourceConflictException>(() => mutationLock.Acquire(Token));
		await (await claim).DisposeAsync();
		await (await mutationLock.Acquire(Token)).DisposeAsync();
		var stored = await repository.ListAll(Token);
		stored.Select(exposure => exposure.Id).ShouldBe([existing.Id, added.Id], ignoreOrder: true);
		stored.Single(exposure => exposure.Id == existing.Id).BackendName.ShouldBe("be_new");
	}

	[DockerFact]
	public async Task A_write_cut_by_the_timeout_and_retried_is_applied_once()
	{
		await using var replicaSet = await ReplicaSet.Start();
		await using var services = Services(replicaSet.ConnectionString() + "&socketTimeoutMS=1000");
		var repository = services.GetRequiredService<IExposureRepository>();
		var mutationLock = services.GetRequiredService<IExposureMutationLock>();
		await repository.ListAll(Token);

		// The server runs the first attempt after the client gave up and retried.
		await replicaSet.DelayNext("insert", TimeSpan.FromSeconds(2));
		var exposure = Exposure();
		await repository.Create(exposure, Token);
		await replicaSet.DelayNext("update", TimeSpan.FromSeconds(2));
		var lease = await mutationLock.Acquire(Token);
		await Should.ThrowAsync<ResourceConflictException>(() => mutationLock.Acquire(Token));
		await lease.DisposeAsync();
		await Task.Delay(TimeSpan.FromSeconds(3), Token);

		(await repository.ListAll(Token)).Single().Id.ShouldBe(exposure.Id);
		await (await mutationLock.Acquire(Token)).DisposeAsync();
	}

	/// <summary>A claim gives up after 30 s; the user then tries again.</summary>
	private static async Task<IExposureMutationLease> AcquireWithRetry(IExposureMutationLock mutationLock)
	{
		while (true)
		{
			try
			{
				return await mutationLock.Acquire(Token);
			}
			catch (TimeoutException exception)
			{
				TestContext.Current.TestOutputHelper?.WriteLine($"Claim retried: {exception.Message}");
			}
		}
	}

	private static ServiceProvider Services(string connectionString)
	{
		var services = new ServiceCollection().AddLogging();
		new MongoAdapterModule().Load(services, new ConfigurationBuilder()
			.AddInMemoryCollection(new Dictionary<string, string?> { ["ConnectionStrings:MongoDB"] = connectionString })
			.Build());
		return services.BuildServiceProvider();
	}

	private static ManagedExposure Exposure() => new()
	{
		Id = Guid.NewGuid(), OwnerClientId = "owner", FrontendName = "fe_main", BackendName = "be_main", RuleCondition = "host_acl",
		CreatedAt = DateTimeOffset.UtcNow, UpdatedAt = DateTimeOffset.UtcNow,
	};

	/// <summary>Three members in one container, on the same ports inside and outside, so that their names work from both sides.</summary>
	private sealed class ReplicaSet(IContainer container, int[] ports) : IAsyncDisposable
	{
		private readonly MongoClient _admin = new(Url(ports, ""));

		public static async Task<ReplicaSet> Start()
		{
			var ports = FreePorts(3);
			var members = string.Join(",", ports.Select((port, index) => $"{{_id:{index},host:'localhost:{port}'}}"));
			var script = string.Join("\n", ports.Select(port =>
				             $"mkdir -p /data/{port} && mongod --replSet rs --bind_ip_all --port {port} --dbpath /data/{port} --pidfilepath /tmp/{port}.pid "
				             + $"--wiredTigerCacheSizeGB 0.25 --setParameter enableTestCommands=1 --fork --logpath /tmp/{port}.log || exit 1"))
			             + $"\nmongosh --quiet --port {ports[0]} --eval \"rs.initiate({{_id:'rs',members:[{members}]}});"
			             + "while(!db.hello().primary) sleep(100)\" && echo REPLICA SET READY\nsleep infinity\n";
			var builder = new ContainerBuilder("mongo:8.0.4").WithEntrypoint("bash", "-c").WithCommand(script)
				.WithWaitStrategy(Wait.ForUnixContainer().UntilMessageIsLogged("REPLICA SET READY"));
			var container = ports.Aggregate(builder, (current, port) => current.WithPortBinding(port, port)).Build();
			await container.StartAsync(Token);
			return new ReplicaSet(container, ports);
		}

		public string ConnectionString() => Url(ports, "failover");

		public async Task SilencePrimary()
		{
			var hello = await _admin.GetDatabase("admin").RunCommandAsync<BsonDocument>(new BsonDocument("hello", 1), cancellationToken: Token);
			var port = hello["primary"].AsString.Split(':')[1];
			var result = await container.ExecAsync(["bash", "-c", $"kill -STOP $(cat /tmp/{port}.pid)"], Token);
			result.ExitCode.ShouldBe(0, result.Stderr);
		}

		public Task DelayNext(string command, TimeSpan delay) => _admin.GetDatabase("admin").RunCommandAsync<BsonDocument>(new BsonDocument
		{
			{ "configureFailPoint", "failCommand" },
			{ "mode", new BsonDocument("times", 1) },
			{ "data", new BsonDocument { { "failCommands", new BsonArray { command } }, { "blockConnection", true }, { "blockTimeMS", (int)delay.TotalMilliseconds } } },
		}, cancellationToken: Token);

		public async ValueTask DisposeAsync()
		{
			_admin.Dispose();
			await container.DisposeAsync();
		}

		private static string Url(int[] ports, string database) =>
			$"mongodb://{string.Join(",", ports.Select(port => $"localhost:{port}"))}/{database}?replicaSet=rs";

		private static int[] FreePorts(int count)
		{
			var listeners = Enumerable.Range(0, count).Select(_ => new TcpListener(IPAddress.Loopback, 0)).ToArray();
			foreach (var listener in listeners) listener.Start();
			var ports = listeners.Select(listener => ((IPEndPoint)listener.LocalEndpoint).Port).ToArray();
			foreach (var listener in listeners) listener.Stop();
			return ports;
		}
	}
}
