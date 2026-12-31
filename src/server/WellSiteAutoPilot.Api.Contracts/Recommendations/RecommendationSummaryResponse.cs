namespace WellSiteAutoPilot.Api.Contracts.Recommendations;

/// <summary>
/// Authorized operator-facing projection. Deliberately omits IntentJson,
/// raw provider mappings, and any control execution credentials.
/// </summary>
public sealed record RecommendationSummaryResponse(
    Guid Id,
    Guid ExecutionId,
    int IntentIndex,
    Guid ConfiguredLogicId,
    Guid ConfigurationRevisionId,
    string ModuleId,
    string ModuleVersion,
    Guid AssetId,
    string Code,
    string Command,
    string? Quantity,
    decimal? SuggestedValue,
    string? Unit,
    string ReasonCode,
    RecommendationStatus Status,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset? ExpiresAtUtc,
    string? DecisionBy,
    DateTimeOffset? DecisionAtUtc,
    string? DecisionReason,
    Guid? ControlActionId)
{
    public bool CanDecide { get; init; }

    /// <summary>
    /// Approved by a person and still waiting for someone to execute it through the control gate, while the gate would
    /// still accept its age. Whether this caller may execute it is a separate question (<c>control.manage</c>).
    /// </summary>
    public bool ReadyToExecute { get; init; }
}
