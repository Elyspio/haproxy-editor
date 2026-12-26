namespace Haproxy.Editor.Abstractions.Data;

public enum ExposureMatcherType
{
	PathPrefix,
	PathExact,
	PathRegex,
	Host,
	HostPrefix,
	HostRegex,
	Source,
	Method,
	Header,
	HeaderRegex
}

public enum ExposureOperator
{
	And,
	Or
}

public enum ExposureCondition
{
	If,
	Unless
}

public sealed record ExposureMatcher
{
	public required ExposureMatcherType Type { get; init; }
	public required string Value { get; init; }
	public string? HeaderName { get; init; }
}

public record ExposureUpsertRequest
{
	public required string FrontendName { get; init; }
	public required string BackendName { get; init; }
	public ExposureMatcher? Matcher { get; init; }
	public List<string> AclReferences { get; init; } = [];
	public ExposureOperator Operator { get; init; } = ExposureOperator.And;
	public ExposureCondition Condition { get; init; } = ExposureCondition.If;
}

public record ExposureResource : ExposureUpsertRequest
{
	public required Guid Id { get; init; }

	/// <summary>
	///     The HAProxy cluster the exposure is written to. Null only on documents stored before clusters existed.
	/// </summary>
	public string? ClusterId { get; init; }
	public required DateTimeOffset CreatedAt { get; init; }
	public required DateTimeOffset UpdatedAt { get; init; }
}

public sealed record ManagedExposure : ExposureResource
{
	public required string OwnerClientId { get; init; }
	public string? SubjectId { get; init; }
	public string? ManagedAclName { get; init; }
	public required string RuleCondition { get; init; }

	/// <summary>
	///     Set before a deletion changes HAProxy. If the instance dies before it removes the record, a retry can tell this
	///     deletion from an interrupted replace, whose rule may still be somewhere in HAProxy.
	/// </summary>
	public bool DeletionStarted { get; init; }
}

public sealed record ExposureDiscoveryResource
{
	public List<ExposureFrontendDiscoveryResource> Frontends { get; init; } = [];
	public List<string> Backends { get; init; } = [];
}

public sealed record ExposureFrontendDiscoveryResource
{
	public required string Name { get; init; }
	public List<string> AclNames { get; init; } = [];
}