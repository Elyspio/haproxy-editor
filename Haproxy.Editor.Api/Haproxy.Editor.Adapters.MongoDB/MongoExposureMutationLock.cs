using Elyspio.Utils.Telemetry;
using Haproxy.Editor.Abstractions.Exceptions;
using Haproxy.Editor.Abstractions.Interfaces.Services;
using Microsoft.Extensions.Logging;
using MongoDB.Bson;
using MongoDB.Driver;

namespace Haproxy.Editor.Adapters.MongoDB;

/// <summary>
///     One lease for every API instance. Its expiry is set and compared with the MongoDB server clock (<c>$$NOW</c>), so
///     the clocks of the instances never need to agree. The lease of an instance that dies expires on its own.
/// </summary>
public sealed class MongoExposureMutationLock : IExposureMutationLock
{
	private const string LockId = "haproxy-config";
	private static readonly TimeSpan DefaultLeaseDuration = TimeSpan.FromSeconds(45);
	private static readonly TimeSpan DefaultRenewalInterval = TimeSpan.FromSeconds(15);
	private readonly IMongoCollection<BsonDocument> _locks;
	private readonly ILogger<MongoExposureMutationLock> _logger;
	private readonly TimeProvider _timeProvider;
	private readonly TimeSpan _leaseDuration;
	private readonly TimeSpan _renewalInterval;

	public MongoExposureMutationLock(IMongoDatabase database, ILogger<MongoExposureMutationLock> logger)
		: this(database, logger, TimeProvider.System, DefaultLeaseDuration, DefaultRenewalInterval)
	{
	}

	public MongoExposureMutationLock(
		IMongoDatabase database,
		ILogger<MongoExposureMutationLock> logger,
		TimeProvider timeProvider,
		TimeSpan leaseDuration,
		TimeSpan renewalInterval)
	{
		_logger = logger;
		if (leaseDuration <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(leaseDuration));
		if (renewalInterval <= TimeSpan.Zero || renewalInterval >= leaseDuration) throw new ArgumentOutOfRangeException(nameof(renewalInterval));

		_locks = database.GetCollection<BsonDocument>("exposureLocks");
		_timeProvider = timeProvider;
		_leaseDuration = leaseDuration;
		_renewalInterval = renewalInterval;
	}

	public async Task<IExposureMutationLease> Acquire(CancellationToken cancellationToken = default)
	{
		using var trace = _logger.Trace();
		var owner = Guid.NewGuid().ToString("N");
		var claimedAt = _timeProvider.GetTimestamp();

		// Bounded so that a granted lease still lasts until its first renewal. A claim cut here may reach MongoDB later:
		// nobody renews it, so it expires on its own.
		using var limit = new CancellationTokenSource(_leaseDuration - _renewalInterval, _timeProvider);
		using var claim = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, limit.Token);
		try
		{
			await Claim(owner, claim.Token);
		}
		catch (OperationCanceledException exception) when (limit.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
		{
			throw new TimeoutException("MongoDB did not answer the claim of the exposure mutation lock in time.", exception);
		}

		return new Lease(_locks, _logger, owner, _timeProvider, _leaseDuration, _renewalInterval, claimedAt);
	}

	private async Task Claim(string owner, CancellationToken cancellationToken)
	{
		var extend = Extend(owner, _leaseDuration);

		// MongoDB refuses $expr in an upsert filter, hence two steps: take over an expired document, else create it.
		// The creation filters on this fresh owner, so it collides on _id whenever a live lease exists.
		var expired = new BsonDocument
		{
			{ "_id", LockId },
			{ "$expr", new BsonDocument("$lte", new BsonArray { "$expiresAt", "$$NOW" }) },
		};
		if ((await _locks.UpdateOneAsync(expired, extend, cancellationToken: cancellationToken)).MatchedCount != 0) return;

		try
		{
			await _locks.UpdateOneAsync(Owned(owner), extend, new UpdateOptions { IsUpsert = true }, cancellationToken);
		}
		catch (MongoWriteException exception) when (exception.WriteError?.Category == ServerErrorCategory.DuplicateKey)
		{
			throw new ResourceConflictException("Another HAProxy exposure mutation is in progress.");
		}
	}

	private static BsonDocument Owned(string owner) => new() { { "_id", LockId }, { "owner", owner } };

	private static UpdateDefinition<BsonDocument> Extend(string owner, TimeSpan leaseDuration) => Builders<BsonDocument>.Update.Pipeline(
		new BsonDocument[]
		{
			new("$set", new BsonDocument
			{
				{ "owner", owner },
				{ "expiresAt", new BsonDocument("$add", new BsonArray { "$$NOW", (long)leaseDuration.TotalMilliseconds }) },
			}),
		});

	private sealed class Lease : IExposureMutationLease
	{
		private readonly IMongoCollection<BsonDocument> _locks;
		private readonly ILogger _logger;
		private readonly string _owner;
		private readonly TimeProvider _timeProvider;
		private readonly TimeSpan _leaseDuration;
		private readonly TimeSpan _renewalInterval;
		private readonly CancellationTokenSource _stopRenewal = new();
		private readonly CancellationTokenSource _leaseLost;
		private readonly Task _renewalTask;
		private int _disposed;

		/// <param name="claimedAt">Taken before the claim was sent, so the local deadline never falls after the server one.</param>
		public Lease(
			IMongoCollection<BsonDocument> locks,
			ILogger logger,
			string owner,
			TimeProvider timeProvider,
			TimeSpan leaseDuration,
			TimeSpan renewalInterval,
			long claimedAt)
		{
			_locks = locks;
			_logger = logger;
			_owner = owner;
			_timeProvider = timeProvider;
			_leaseDuration = leaseDuration;
			_renewalInterval = renewalInterval;
			_leaseLost = new CancellationTokenSource(Timeout.InfiniteTimeSpan, timeProvider);
			ExtendDeadline(claimedAt);
			_renewalTask = RenewUntilDisposed();
		}

		public CancellationToken LeaseLost => _leaseLost.Token;

		public async ValueTask DisposeAsync()
		{
			if (Interlocked.Exchange(ref _disposed, 1) != 0) return;

			await _stopRenewal.CancelAsync();
			await _renewalTask;
			try
			{
				if (!_leaseLost.IsCancellationRequested) await _locks.DeleteOneAsync(Owned(_owner), _leaseLost.Token);
			}
			catch (Exception exception)
			{
				// The mutation itself is over, and the lease expires on its own.
				_logger.LogWarning(exception, "Could not release the HAProxy exposure mutation lease");
			}

			// Not disposed: the holder may still read LeaseLost.
			_leaseLost.CancelAfter(Timeout.InfiniteTimeSpan);
			_stopRenewal.Dispose();
		}

		/// <summary>
		///     The lease is lost once it has not been renewed for its whole duration, by the local monotonic clock: a renewal
		///     that waits for a silent MongoDB cannot keep the holder believing it still owns the lease.
		/// </summary>
		private void ExtendDeadline(long sentAt)
		{
			var remaining = _leaseDuration - _timeProvider.GetElapsedTime(sentAt);
			if (remaining <= TimeSpan.Zero) _leaseLost.Cancel();
			else _leaseLost.CancelAfter(remaining);
		}

		private async Task RenewUntilDisposed()
		{
			using var stop = CancellationTokenSource.CreateLinkedTokenSource(_stopRenewal.Token, _leaseLost.Token);
			try
			{
				while (true)
				{
					await Task.Delay(_renewalInterval, _timeProvider, stop.Token);
					var sentAt = _timeProvider.GetTimestamp();
					var result = await _locks.UpdateOneAsync(
						Owned(_owner),
						Extend(_owner, _leaseDuration),
						cancellationToken: stop.Token);
					if (result.MatchedCount != 1)
					{
						await _leaseLost.CancelAsync();
						return;
					}

					ExtendDeadline(sentAt);
				}
			}
			catch (OperationCanceledException) when (stop.IsCancellationRequested)
			{
			}
			catch
			{
				await _leaseLost.CancelAsync();
			}
		}
	}
}
