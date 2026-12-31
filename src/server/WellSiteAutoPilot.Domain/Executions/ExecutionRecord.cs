namespace WellSiteAutoPilot.Domain.Executions;

public sealed record ExecutionRecord(
    Guid Id,
    Guid LogicInstanceId,
    string ModuleId,
    string ModuleVersion,
    Guid ConfigurationRevisionId,
    Guid? AssetId,
    string? AssetExternalId,
    string? Quantity,
    ExecutionMode Mode,
    ExecutionStatus Status,
    string CorrelationId,
    DateTimeOffset RequestedAtUtc,
    int RequestContractVersion = 1,
    ExecutionTriggerKind Trigger = ExecutionTriggerKind.Manual,
    DateTimeOffset? ScheduledForUtc = null,
    string? RequestPayloadJson = null,
    DateTimeOffset? StartedAtUtc = null,
    DateTimeOffset? CompletedAtUtc = null,
    string? ResultCode = null,
    string? FailureCode = null,
    string? OutputJson = null)
{
    /// <summary>
    /// The assets this run was made for, from its immutable request scope, in a stable order. One asset for a run of a
    /// single-asset role (a run per bound asset or per View member); several only for a run that combines several roles.
    /// Empty when the record was read without its scope.
    /// </summary>
    public IReadOnlyList<Guid> AssetIds { get; init; } = [];

    /// <summary>
    /// The one asset this run was made for, or null for a run that combines several assets. Runs stored before every
    /// single-asset run recorded <see cref="AssetId"/> still answer from their scope.
    /// </summary>
    public Guid? SingleAssetId => AssetId ?? (AssetIds.Count == 1 ? AssetIds[0] : null);
}
