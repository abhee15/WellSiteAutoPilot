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

/// <summary>A setpoint of an action group: the value proposed and the value it had before, which a rollback restores. Changed is false when the setpoint already holds its value.</summary>
public sealed record ActionGroupMemberDraft(string Setpoint, decimal SuggestedValue, decimal PreviousValue, string? Unit, bool Changed);

/// <summary>A step of a rollback plan: the value to restore to a setpoint.</summary>
public sealed record RollbackStepDraft(string Setpoint, decimal Value, string? Unit);

/// <summary>
/// Setpoints a module proposes to change together, all or none. Status is "proposed" or "held"; a held group names the
/// invariant that was not met and carries no rollback. Evidence only: the rollback plan is never run by the host.
/// </summary>
public sealed record ActionGroupDraft(
    string GroupId,
    string Status,
    string? Reason,
    string? ReasonCode,
    IReadOnlyCollection<ActionGroupMemberDraft> Members,
    IReadOnlyCollection<RollbackStepDraft> Rollback,
    string? FailedInvariant);

/// <summary>
/// The outcome of one decision of a module that makes several in one run: the decision's name, its outcome code, the rule
/// that decided it (none when no rule matched), that rule's title as its author wrote it, and its reason. Evidence only; each
/// decision's recommendations and control requests are carried in the result's own lists, coded by this outcome.
/// </summary>
public sealed record DecisionOutcomeDraft(string DecisionId, string OutcomeCode, string? RuleId, string? Reason, string? ReasonCode,
    string? Title = null);

/// <summary>
/// The rule that decided a module that makes one decision: its id, its title as the author wrote it, and its reason, so run
/// details can name what happened in the author's words rather than the outcome code (gap 64). Evidence only.
/// </summary>
public sealed record RuleOutcomeDraft(string? RuleId, string? Title, string? Reason, string? ReasonCode);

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

    /// <summary>Setpoint groups the run proposes together or holds, with their rollback plans. Evidence only.</summary>
    public IReadOnlyCollection<ActionGroupDraft>? ActionGroups { get; init; }

    /// <summary>The outcome of each decision when the module makes several; null for a module that makes one. Evidence only.</summary>
    public IReadOnlyCollection<DecisionOutcomeDraft>? Decisions { get; init; }

    /// <summary>
    /// The rule that decided a module that makes one decision; null when it makes several (see <see cref="Decisions"/>) or does
    /// not say. Evidence only.
    /// </summary>
    public RuleOutcomeDraft? Rule { get; init; }
}

public interface ILogicModuleV1
{
    LogicModuleIdentity Identity { get; }

    ValueTask<LogicModuleExecutionResult> ExecuteAsync(
        LogicModuleExecutionContext context,
        CancellationToken cancellationToken = default);
}
