using Elyspio.Utils.Telemetry;
using Haproxy.Editor.Abstractions.Data;
using Haproxy.Editor.Abstractions.Interfaces.Services;
using Microsoft.Extensions.Logging;
using MongoDB.Bson;
using MongoDB.Bson.Serialization;
using MongoDB.Bson.Serialization.Serializers;
using MongoDB.Driver;

namespace Haproxy.Editor.Adapters.MongoDB;

public sealed class MongoExposureRepository : IExposureRepository
{
	private readonly IMongoCollection<ManagedExposure> _exposures;
	private readonly ILogger<MongoExposureRepository> _logger;

	// The driver refuses to read or write a Guid without an explicit representation.
	static MongoExposureRepository()
	{
		BsonClassMap.TryRegisterClassMap<ExposureResource>(map =>
		{
			map.AutoMap();
			map.GetMemberMap(exposure => exposure.Id).SetSerializer(new GuidSerializer(GuidRepresentation.Standard));
		});
	}

	public MongoExposureRepository(IMongoDatabase database, ILogger<MongoExposureRepository> logger)
	{
		_logger = logger;
		_exposures = database.GetCollection<ManagedExposure>("exposures");
		_exposures.Indexes.CreateOne(new CreateIndexModel<ManagedExposure>(Builders<ManagedExposure>.IndexKeys.Ascending(x => x.OwnerClientId).Descending(x => x.CreatedAt)));
	}

	public async Task Create(ManagedExposure exposure, CancellationToken cancellationToken = default)
	{
		using var trace = _logger.Trace($"{Log.F(exposure.Id)} {Log.F(exposure.OwnerClientId)}");
		await _exposures.InsertOneAsync(exposure, cancellationToken: cancellationToken);
	}

	public async Task<IReadOnlyCollection<ManagedExposure>> ListAll(CancellationToken cancellationToken = default)
	{
		using var trace = _logger.Trace();
		return await _exposures.Find(_ => true).SortByDescending(x => x.CreatedAt).ToListAsync(cancellationToken);
	}

	public async Task<IReadOnlyCollection<ManagedExposure>> List(string ownerClientId, CancellationToken cancellationToken = default)
	{
		using var trace = _logger.Trace($"{Log.F(ownerClientId)}");
		return await _exposures.Find(x => x.OwnerClientId == ownerClientId).SortByDescending(x => x.CreatedAt).ToListAsync(cancellationToken);
	}

	public async Task<ManagedExposure?> Get(Guid id, CancellationToken cancellationToken = default)
	{
		using var trace = _logger.Trace($"{Log.F(id)}");
		return await _exposures.Find(x => x.Id == id).FirstOrDefaultAsync(cancellationToken);
	}

	public async Task<ManagedExposure?> Get(string ownerClientId, Guid id, CancellationToken cancellationToken = default)
	{
		using var trace = _logger.Trace($"{Log.F(ownerClientId)} {Log.F(id)}");
		return await _exposures.Find(x => x.OwnerClientId == ownerClientId && x.Id == id).FirstOrDefaultAsync(cancellationToken);
	}

	public async Task Replace(ManagedExposure exposure, CancellationToken cancellationToken = default)
	{
		using var trace = _logger.Trace($"{Log.F(exposure.Id)} {Log.F(exposure.OwnerClientId)}");
		await _exposures.ReplaceOneAsync(x => x.Id == exposure.Id && x.OwnerClientId == exposure.OwnerClientId, exposure, cancellationToken: cancellationToken);
	}

	public async Task Delete(Guid id, CancellationToken cancellationToken = default)
	{
		using var trace = _logger.Trace($"{Log.F(id)}");
		await _exposures.DeleteOneAsync(x => x.Id == id, cancellationToken);
	}
}
