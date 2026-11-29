namespace WellSiteAutoPilot.ModuleSdk;

public sealed record LogicModuleIdentity(
    string ModuleId,
    string Version);

public sealed record LogicAssetContext(
    string Role,
    Guid AssetId,
    string ParameterOverridesJson);

public sealed record LogicInputValue(
    string RequirementId,
    Guid AssetId,
    string Quantity,
    decimal Value,
    string Unit,
    DateTimeOffset TimestampUtc,
    string Quality,
    string Source,
    string? Text = null);

public sealed record LogicModuleExecutionContext(
    Guid ExecutionId,
    LogicModuleIdentity ModuleIdentity,
    string CorrelationId,
    DateTimeOffset EvaluationTimeUtc,
    string ParametersJson,
    IReadOnlyCollection<LogicAssetContext> Assets,
    IReadOnlyCollection<LogicInputValue> Inputs,
    IReadOnlyDictionary<string, string>? PreviousState = null);

/// <summary>An alarm a module asks to raise ("set") or clear. An intent only: nothing is sent to an alarm system.</summary>
public sealed record AlarmIntentDraft(string AlarmId, string Action, string Source);

public sealed record EngineeringResultValue(
    string Id,
    Guid? AssetId,
    string Quantity,
    decimal Value,
    string Unit);

public sealed record RecommendationIntentDraft(
    string Code,
    Guid AssetId,
    string Title,
    string Detail,
    string? Quantity = null,
    decimal? SuggestedValue = null,
    string? Unit = null);

public sealed record ControlIntentDraft(
    string Code,
    Guid AssetId,
    string Command,
    string? Quantity,
    decimal? RequestedValue,
    string? Unit,
    string ReasonCode);

public sealed record LogicModuleExecutionResult(
    string OutcomeCode,
    IReadOnlyCollection<EngineeringResultValue> EngineeringResults,
    IReadOnlyCollection<RecommendationIntentDraft> Recommendations,
    IReadOnlyCollection<ControlIntentDraft> ControlIntents,
    IReadOnlyDictionary<string, string> StateUpdates)
{
    /// <summary>
    /// Null means successful evaluation. A non-null code reports a failed
    /// evaluation; the host must discard outputs and record an execution failure.
    /// OutcomeCode remains an algorithm outcome, not a success/failure convention.
    /// Codes use 1-128 ASCII characters: uppercase letter first, then uppercase
    /// letters, digits or underscores. Existing modules may omit this property.
    /// </summary>
    public string? FailureCode { get; init; }

    /// <summary>Alarms the run asks to raise or clear. Evidence only until alarm writes are enabled.</summary>
    public IReadOnlyCollection<AlarmIntentDraft>? AlarmIntents { get; init; }
}

public interface ILogicModuleV1
{
    LogicModuleIdentity Identity { get; }

    ValueTask<LogicModuleExecutionResult> ExecuteAsync(
        LogicModuleExecutionContext context,
        CancellationToken cancellationToken = default);
}
