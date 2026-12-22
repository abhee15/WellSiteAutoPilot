namespace WellSiteAutoPilot.ModuleSdk.Rules;

/// <summary>A step recorded while a rules module ran, so a result can be explained.</summary>
public sealed record RulesTraceStep(string Kind, string Id, string Detail);

/// <summary>What a run proposes: a setpoint, the value after limits, and why.</summary>
public sealed record RulesProposal(
    string Setpoint,
    decimal RequestedValue,
    decimal SuggestedValue,
    string? Unit,
    bool Limited,
    string Reason,
    string? Command = null,
    string? ReasonCode = null);

public sealed record RulesAuditResult(string Id, bool Passed, IReadOnlyList<string> Missing, IReadOnlyList<string> Mismatched);

/// <summary>An alarm the run asks to raise or clear. Evidence only: nothing is written to an alarm system.</summary>
public sealed record RulesAlarmIntent(string Id, string Action, string Source);

/// <summary>One setpoint of an action group: what the rule asked for, the value after its limits, and the value it had before, which a rollback restores.</summary>
public sealed record RulesGroupMember(
    string Setpoint,
    decimal RequestedValue,
    decimal SuggestedValue,
    decimal PreviousValue,
    string? Unit,
    bool Limited,
    bool Changed,
    string? Command);

/// <summary>A step of a rollback plan: the value a setpoint had before the group changed it.</summary>
public sealed record RulesRollbackStep(string Setpoint, decimal Value, string? Unit);

/// <summary>
/// The setpoints a rule changes together. Status is "proposed", with a rollback plan that restores the changed members in
/// reverse order, or "held", when the invariant FailedInvariant was not met and nothing is proposed. Evidence only: no
/// rollback is ever run by the engine.
/// </summary>
public sealed record RulesGroupResult(
    string RuleId,
    string Status,
    IReadOnlyList<RulesGroupMember> Members,
    IReadOnlyList<RulesRollbackStep> Rollback,
    string? FailedInvariant)
{
    public const string ProposedStatus = "proposed";
    public const string HeldStatus = "held";
}

/// <summary>
/// What a run may know beyond its inputs: when it evaluates, the state the last completed run left for this logic and asset,
/// and the History inputs whose window had no samples, which hold the run instead of failing it.
/// </summary>
public sealed record RulesRunContext(DateTimeOffset EvaluationTimeUtc, IReadOnlyDictionary<string, string>? PreviousState = null,
    IReadOnlyCollection<string>? EmptyHistoryInputs = null);

/// <summary>
/// What one run did. Calculations are the number calculations by id; Conditions are the yes or no calculations by id, empty
/// (or null) when the run stopped before working them out.
/// </summary>
public sealed record RulesRunResult(
    string OutcomeCode,
    string? RuleId,
    string? Title,
    RulesProposal? Proposal,
    IReadOnlyDictionary<string, decimal> Calculations,
    IReadOnlyList<RulesTraceStep> Trace,
    string? Reason = null,
    string? ReasonCode = null,
    IReadOnlyList<RulesAuditResult>? Audits = null,
    IReadOnlyList<RulesAlarmIntent>? AlarmIntents = null,
    IReadOnlyDictionary<string, string>? State = null,
    RulesGroupResult? Group = null,
    IReadOnlyList<RulesDecisionResult>? Decisions = null,
    IReadOnlyDictionary<string, bool>? Conditions = null);

/// <summary>
/// What one decision of a module with several reached: its outcome (<see cref="RulesRuntime.NoMatchOutcome"/> when none
/// of its rules matched), the rule that decided, its proposal or group, and its reason. A held group holds only its own decision.
/// </summary>
public sealed record RulesDecisionResult(
    string DecisionId,
    string OutcomeCode,
    string? RuleId,
    string? Title,
    RulesProposal? Proposal,
    string? Reason = null,
    string? ReasonCode = null,
    RulesGroupResult? Group = null);
