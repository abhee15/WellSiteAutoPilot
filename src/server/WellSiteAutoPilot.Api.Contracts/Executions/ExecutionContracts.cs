namespace WellSiteAutoPilot.Api.Contracts.Executions;

public sealed record ExecutionResponse(
    Guid ExecutionId,
    Guid LogicInstanceId,
    string ModuleId,
    string ModuleVersion,
    Guid ConfigurationRevisionId,
    // The one asset the run was made for; null for a run that combines several assets.
    Guid? AssetId,
    // Every asset the run was made for, from its immutable request scope: one for a run of a single-asset role (one run per
    // bound asset or View member), several only for a run that combines several roles. Never the configuration's current
    // bindings.
    IReadOnlyList<Guid> AssetIds,
    string? AssetExternalId,
    string? Quantity,
    int RequestContractVersion,
    ExecutionTriggerKind Trigger,
    DateTimeOffset? ScheduledForUtc,
    ExecutionMode Mode,
    ExecutionStatus Status,
    string CorrelationId,
    DateTimeOffset RequestedAtUtc,
    DateTimeOffset? StartedAtUtc,
    DateTimeOffset? CompletedAtUtc,
    string? ResultCode,
    string? FailureCode,
    string? OutputJson,
    ExecutionProvenanceResponse? Provenance = null);

public sealed record RequestConfiguredShadowRequest(Guid RequestId);

public sealed record ConfiguredShadowReceiptResponse(Guid ExecutionId, Guid LogicInstanceId,
    Guid ConfigurationRevisionId, int RequestContractVersion, ExecutionMode Mode, ExecutionTriggerKind Trigger);

/// <summary>
/// One manual "Run now" click's outcome. Usually one receipt; several when the revision is bound to a View
/// with multiple current members, one receipt per well that ran.
/// </summary>
public sealed record ConfiguredShadowRunResponse(IReadOnlyCollection<ConfiguredShadowReceiptResponse> Receipts);

public sealed record ExecutionProvenanceResponse(string PackageSha256,
    IReadOnlyCollection<ExecutionConnectionResponse> Connections, bool ConnectionsTruncated);
public sealed record ExecutionConnectionResponse(Guid ConnectionId, int Revision, int AssetCount);
