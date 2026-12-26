using Elyspio.Utils.Telemetry;
using Haproxy.Editor.Abstractions.Data;
using Haproxy.Editor.Abstractions.Exceptions;
using Haproxy.Editor.Abstractions.Interfaces.Services;
using Microsoft.Extensions.Logging;
using System.Runtime.ExceptionServices;

namespace Haproxy.Editor.Core.Services;

public sealed class ExposureService(
	IHaproxyService haproxyService,
	IExposureRepository repository,
	IExposureMutationLock mutationLock,
	IClusterContext clusters,
	ILogger<ExposureService> logger) : IExposureService
{
	public async Task<ExposureResource> Create(string ownerClientId, string? subjectId, ExposureUpsertRequest request, CancellationToken cancellationToken = default)
	{
		using var trace = logger.Trace($"{Log.F(ownerClientId)} {Log.F(request.FrontendName)} {Log.F(request.BackendName)}");

		await using var lease = await mutationLock.Acquire(cancellationToken);
		using var operationCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, lease.LeaseLost);
		var operationToken = operationCancellation.Token;
		var snapshot = await haproxyService.GetConfig(operationToken);
		var id = Guid.NewGuid();
		var managed = BuildManaged(id, ownerClientId, subjectId, request, DateTimeOffset.UtcNow, clusters.Current.Id);
		EnsureNoDuplicateRule(snapshot, managed);
		Apply(snapshot, managed, replacementPosition: null);
		operationToken.ThrowIfCancellationRequested();
		var savedSnapshot = await haproxyService.SaveConfig(snapshot, operationToken);
		try
		{
			operationToken.ThrowIfCancellationRequested();
			await repository.Create(managed, operationToken);
		}
		catch (Exception exception)
		{
			await CompensateAndRethrow(async cleanupToken =>
			{
				Remove(savedSnapshot, managed);
				await haproxyService.SaveConfig(savedSnapshot, cleanupToken);
			}, exception, "creating an exposure");
		}
		return ToResource(managed);
	}

	public async Task<IReadOnlyCollection<ExposureResource>> List(CancellationToken cancellationToken = default)
	{
		using var trace = logger.Trace();
		var current = clusters.Current.Id;
		return (await repository.ListAll(cancellationToken)).Where(e => ClusterOf(e) == current).Select(ToResource).ToArray();
	}

	public async Task<ExposureResource?> Get(Guid id, CancellationToken cancellationToken = default)
	{
		using var trace = logger.Trace($"{Log.F(id)}");

		var exposure = await repository.Get(id, cancellationToken);
		return exposure is null ? null : ToResource(exposure);
	}

	public async Task<ExposureDiscoveryResource> Discover(CancellationToken cancellationToken = default)
	{
		using var trace = logger.Trace();

		var snapshot = await haproxyService.GetConfig(cancellationToken);
		return new ExposureDiscoveryResource
		{
			Frontends = snapshot.Frontends.Select(frontend => new ExposureFrontendDiscoveryResource
			{
				Name = frontend.Name,
				AclNames = frontend.Acls.Select(acl => acl.Name).OrderBy(name => name, StringComparer.Ordinal).ToList(),
			}).OrderBy(frontend => frontend.Name, StringComparer.Ordinal).ToList(),
			Backends = snapshot.Backends.Select(backend => backend.Name).OrderBy(name => name, StringComparer.Ordinal).ToList(),
		};
	}

	public async Task<ExposureResource?> Replace(string ownerClientId, string? subjectId, Guid id, ExposureUpsertRequest request, CancellationToken cancellationToken = default)
	{
		using var trace = logger.Trace($"{Log.F(ownerClientId)} {Log.F(id)} {Log.F(request.FrontendName)} {Log.F(request.BackendName)}");

		await using var lease = await mutationLock.Acquire(cancellationToken);
		using var operationCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, lease.LeaseLost);
		var operationToken = operationCancellation.Token;
		var current = await repository.Get(ownerClientId, id, operationToken);
		if (current is null) return null;
		// An exposure lives on the cluster it was created on, whatever the caller selected.
		using var cluster = clusters.Use(ClusterOf(current));
		var snapshot = await haproxyService.GetConfig(operationToken);
		var next = BuildManaged(id, ownerClientId, subjectId, request, current.CreatedAt, ClusterOf(current));
		if (next.ManagedAclName is not null && IsDrifted(snapshot, current) && IsApplied(snapshot, next))
		{
			// The instance that served this request before died between its HAProxy commit and its MongoDB write. The
			// managed ACL carries this id; without one, the rule could belong to another record.
			await repository.Replace(next, operationToken);
			return ToResource(next);
		}

		EnsureNotDrifted(snapshot, current);
		var previousPosition = FindRulePosition(snapshot.Frontends.Single(x => x.Name == current.FrontendName), current);
		Remove(snapshot, current);
		EnsureNoDuplicateRule(snapshot, next);
		Apply(snapshot, next, previousPosition);
		operationToken.ThrowIfCancellationRequested();
		if (current.DeletionStarted)
		{
			// An earlier deletion failed. Its intent must not outlive this replace if the instance dies halfway.
			current = current with { DeletionStarted = false };
			await repository.Replace(current, operationToken);
		}

		var savedSnapshot = await haproxyService.SaveConfig(snapshot, operationToken);
		try
		{
			operationToken.ThrowIfCancellationRequested();
			await repository.Replace(next, operationToken);
		}
		catch (Exception exception)
		{
			await CompensateAndRethrow(async cleanupToken =>
			{
				Remove(savedSnapshot, next);
				Apply(savedSnapshot, current, previousPosition);
				await haproxyService.SaveConfig(savedSnapshot, cleanupToken);
			}, exception, "replacing an exposure");
		}
		return ToResource(next);
	}

	public async Task<bool> Delete(string ownerClientId, Guid id, CancellationToken cancellationToken = default)
	{
		using var trace = logger.Trace($"{Log.F(ownerClientId)} {Log.F(id)}");

		await using var lease = await mutationLock.Acquire(cancellationToken);
		using var operationCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, lease.LeaseLost);
		var operationToken = operationCancellation.Token;
		var current = await repository.Get(ownerClientId, id, operationToken);
		if (current is null) return false;
		using var cluster = clusters.Use(ClusterOf(current));
		var snapshot = await haproxyService.GetConfig(operationToken);
		if (current.DeletionStarted && IsAbsent(snapshot, current))
		{
			// The instance that served this request before died between its HAProxy commit and its MongoDB write.
			await repository.Delete(id, operationToken);
			return true;
		}

		EnsureNotDrifted(snapshot, current);
		var previousPosition = FindRulePosition(snapshot.Frontends.Single(x => x.Name == current.FrontendName), current);
		Remove(snapshot, current);
		operationToken.ThrowIfCancellationRequested();
		if (!current.DeletionStarted) await repository.Replace(current with { DeletionStarted = true }, operationToken);
		var savedSnapshot = await haproxyService.SaveConfig(snapshot, operationToken);
		try
		{
			operationToken.ThrowIfCancellationRequested();
			await repository.Delete(id, operationToken);
		}
		catch (Exception exception)
		{
			await CompensateAndRethrow(async cleanupToken =>
			{
				Apply(savedSnapshot, current, previousPosition);
				await haproxyService.SaveConfig(savedSnapshot, cleanupToken);
			}, exception, "deleting an exposure");
		}
		return true;
	}

	/// <summary>
	///     Exposures stored before clusters existed carry no cluster: they belong to the default one.
	/// </summary>
	private string ClusterOf(ExposureResource exposure) => exposure.ClusterId ?? clusters.Default.Id;

	private static ManagedExposure BuildManaged(Guid id, string owner, string? subject, ExposureUpsertRequest request, DateTimeOffset createdAt, string clusterId)
	{
		ValidateRequest(request);
		var aclName = request.Matcher is null ? null : $"api_exposure_{id:N}";
		var aclReferences = request.AclReferences.Select(reference => reference.Trim()).Distinct(StringComparer.Ordinal).ToList();
		var names = (aclName is null ? [] : new[] { aclName }).Concat(aclReferences).ToArray();
		var separator = request.Operator == ExposureOperator.And ? " " : " || ";
		return new ManagedExposure
		{
			Id = id, ClusterId = clusterId, OwnerClientId = owner, SubjectId = subject, FrontendName = request.FrontendName.Trim(), BackendName = request.BackendName.Trim(),
			Matcher = request.Matcher, AclReferences = aclReferences,
			Operator = request.Operator, Condition = request.Condition, ManagedAclName = aclName,
			RuleCondition = names.Length == 1 ? names[0] : $"({string.Join(separator, names)})",
			CreatedAt = createdAt, UpdatedAt = DateTimeOffset.UtcNow,
		};
	}

	private static void ValidateRequest(ExposureUpsertRequest request)
	{
		if (string.IsNullOrWhiteSpace(request.FrontendName) || string.IsNullOrWhiteSpace(request.BackendName)) throw new RequestValidationException("FrontendName and BackendName are required.");
		if (request.Matcher is null && request.AclReferences.Count == 0) throw new RequestValidationException("A matcher or an ACL reference is required.");
		if (request.AclReferences.Any(string.IsNullOrWhiteSpace)) throw new RequestValidationException("ACL references cannot be empty.");
		if (request.Matcher is { } matcher && (string.IsNullOrWhiteSpace(matcher.Value) ||
		                                       (matcher.Type is ExposureMatcherType.Header or ExposureMatcherType.HeaderRegex && string.IsNullOrWhiteSpace(matcher.HeaderName))))
			throw new RequestValidationException("The matcher is incomplete.");
	}

	private static void Apply(HaproxyResourceSnapshot snapshot, ManagedExposure exposure, int? replacementPosition)
	{
		var frontend = snapshot.Frontends.SingleOrDefault(x => x.Name == exposure.FrontendName) ?? throw new ResourceNotFoundException("The requested frontend does not exist.");
		if (!snapshot.Backends.Any(x => x.Name == exposure.BackendName)) throw new ResourceNotFoundException("The requested backend does not exist.");
		if (exposure.AclReferences.Any(reference => !frontend.Acls.Any(acl => acl.Name == reference))) throw new ResourceNotFoundException("An ACL reference does not exist on the requested frontend.");
		if (exposure.ManagedAclName is not null) frontend.Acls.Add(ToAcl(exposure.ManagedAclName, exposure.Matcher!));
		var rule = new HaproxyBackendSwitchingRuleResource
			{ BackendName = exposure.BackendName, Cond = exposure.Condition == ExposureCondition.If ? "if" : "unless", CondTest = exposure.RuleCondition };
		if (replacementPosition is null) frontend.BackendSwitchingRules.Add(rule);
		else frontend.BackendSwitchingRules.Insert(Math.Min(frontend.BackendSwitchingRules.Count, replacementPosition.Value), rule);
	}

	private static void EnsureNoDuplicateRule(HaproxyResourceSnapshot snapshot, ManagedExposure exposure)
	{
		var frontend = snapshot.Frontends.SingleOrDefault(x => x.Name == exposure.FrontendName) ?? throw new ResourceNotFoundException("The requested frontend does not exist.");
		var condition = exposure.Condition == ExposureCondition.If ? "if" : "unless";
		if (frontend.BackendSwitchingRules.Any(rule => rule.Cond == condition && rule.CondTest == exposure.RuleCondition))
		{
			throw new ResourceConflictException("An identical backend-switching condition already exists on the requested frontend.");
		}
	}

	private static void Remove(HaproxyResourceSnapshot snapshot, ManagedExposure exposure)
	{
		var frontend = snapshot.Frontends.SingleOrDefault(x => x.Name == exposure.FrontendName) ?? throw new ResourceConflictException("Exposure drift detected: frontend is missing.");
		frontend.BackendSwitchingRules.RemoveAll(x => IsManagedRule(x, exposure));
		if (exposure.ManagedAclName is not null) frontend.Acls.RemoveAll(x => x.Name == exposure.ManagedAclName);
	}

	private static void EnsureNotDrifted(HaproxyResourceSnapshot snapshot, ManagedExposure exposure)
	{
		if (IsDrifted(snapshot, exposure)) throw new ResourceConflictException("Exposure drift detected.");
	}

	private static bool IsDrifted(HaproxyResourceSnapshot snapshot, ManagedExposure exposure)
	{
		var frontend = snapshot.Frontends.SingleOrDefault(x => x.Name == exposure.FrontendName);
		return frontend is null || !frontend.BackendSwitchingRules.Any(x => IsManagedRule(x, exposure)) ||
		       (exposure.ManagedAclName is not null && !frontend.Acls.Any(x => x.Name == exposure.ManagedAclName));
	}

	/// <summary>Not drifted, and the managed ACL carries the matcher of this very exposure.</summary>
	private static bool IsApplied(HaproxyResourceSnapshot snapshot, ManagedExposure exposure)
	{
		if (IsDrifted(snapshot, exposure)) return false;
		var expected = ToAcl(exposure.ManagedAclName!, exposure.Matcher!);
		return snapshot.Frontends.Single(x => x.Name == exposure.FrontendName).Acls
			.Any(acl => acl.Name == expected.Name && acl.Criterion == expected.Criterion && acl.Value == expected.Value);
	}

	/// <summary>Nothing is left of it. A rule that points to another backend, or an ACL on another frontend, is a drift.</summary>
	private static bool IsAbsent(HaproxyResourceSnapshot snapshot, ManagedExposure exposure)
	{
		return !snapshot.Frontends.Any(frontend => frontend.Acls.Any(acl => acl.Name == exposure.ManagedAclName) ||
		                                           (frontend.Name == exposure.FrontendName && frontend.BackendSwitchingRules.Any(rule => rule.CondTest == exposure.RuleCondition)));
	}

	private static int FindRulePosition(HaproxyFrontendResource frontend, ManagedExposure exposure) => frontend.BackendSwitchingRules.FindIndex(x => IsManagedRule(x, exposure));

	private static async Task CompensateAndRethrow(Func<CancellationToken, Task> compensate, Exception originalException, string operation)
	{
		try
		{
			await compensate(CancellationToken.None);
		}
		catch (Exception compensationException)
		{
			throw new AggregateException($"HAProxy compensation failed while {operation}.", originalException, compensationException);
		}

		ExceptionDispatchInfo.Capture(originalException).Throw();
	}

	private static bool IsManagedRule(HaproxyBackendSwitchingRuleResource rule, ManagedExposure exposure) => rule.BackendName == exposure.BackendName &&
	                                                                                                         rule.Cond == (exposure.Condition == ExposureCondition.If ? "if" : "unless") &&
	                                                                                                         rule.CondTest == exposure.RuleCondition;

	private static HaproxyAclResource ToAcl(string name, ExposureMatcher matcher) => new()
	{
		Name = name,
		Criterion = matcher.Type switch
		{
			ExposureMatcherType.PathPrefix => "path_beg", ExposureMatcherType.PathExact => "path", ExposureMatcherType.PathRegex => "path_reg", ExposureMatcherType.Host => "hdr(host)",
			ExposureMatcherType.HostPrefix => "hdr_beg(host)", ExposureMatcherType.HostRegex => "hdr_reg(host)", ExposureMatcherType.Source => "src", ExposureMatcherType.Method => "method",
			ExposureMatcherType.Header => $"hdr({matcher.HeaderName})", ExposureMatcherType.HeaderRegex => $"hdr_reg({matcher.HeaderName})", _ => throw new ArgumentOutOfRangeException()
		},
		Value = matcher.Type is ExposureMatcherType.Host or ExposureMatcherType.HostPrefix or ExposureMatcherType.Method or ExposureMatcherType.Header
			? $"-i {matcher.Value.Trim()}"
			: matcher.Value.Trim()
	};

	private ExposureResource ToResource(ManagedExposure value) => new()
	{
		Id = value.Id, ClusterId = ClusterOf(value), FrontendName = value.FrontendName, BackendName = value.BackendName, Matcher = value.Matcher, AclReferences = value.AclReferences, Operator = value.Operator,
		Condition = value.Condition, CreatedAt = value.CreatedAt, UpdatedAt = value.UpdatedAt
	};
}
