using System.Globalization;
using WellSiteAutoPilot.Domain.Logic;

namespace WellSiteAutoPilot.Application.Logic.Rules;

/// <summary>One thing wrong with a definition: where (a path, and the character range inside an expression when known) and why.</summary>
public sealed record RulesIssue(string Code, string Path, string Message, int Start = -1, int End = -1);

/// <summary>A step recorded while a definition ran, so a result can be explained.</summary>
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
/// What one decision of a module with several reached: its outcome (<see cref="RulesDefinition.NoMatchOutcome"/> when none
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

/// <summary>Checks a definition against the module's inputs, and runs it. Pure: no I/O, no clock, no randomness.</summary>
public static class RulesEngine
{
    public const int MaximumReasonLength = 500;
    public const int MaximumStateValueLength = 256;
    public const string AuditElementMissing = "AUDIT_ELEMENT_MISSING";
    public const string HistoryWindowEmpty = "HISTORY_WINDOW_EMPTY";
    public const string OncePerPrefix = "oncePer:";

    public static IReadOnlyList<RulesIssue> Validate(RulesDefinition definition, IReadOnlyCollection<string> inputNames) =>
        Validate(definition, inputNames.Select(name => new RulesInput(name, null)).ToArray());

    public static IReadOnlyList<RulesIssue> Validate(RulesDefinition definition, IReadOnlyCollection<RulesInput> inputs)
    {
        var issues = new List<RulesIssue>();
        var kindMap = new Dictionary<string, RuleValueKind>(StringComparer.Ordinal);
        var optional = new HashSet<string>(StringComparer.Ordinal);
        var enums = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
        var settingKinds = new Dictionary<string, RuleValueKind>(StringComparer.Ordinal);
        var optionalSettings = new HashSet<string>(StringComparer.Ordinal);
        foreach (var input in inputs)
        {
            var isEnum = input.Kind == RulesInput.EnumKind;
            kindMap[input.Name] = isEnum ? RuleValueKind.Text : RuleValueKind.Number;
            if (!input.Required) optional.Add(input.Name);
            if (isEnum) enums[input.Name] = input.Values ?? [];
        }
        var stateKinds = new Dictionary<string, RuleValueKind>(StringComparer.Ordinal);
        ValidateState(definition, stateKinds, issues);
        var scope = new RuleScope(kindMap, optional, enums, stateKinds);
        var kinds = kindMap;

        if (definition.Parameters.Count > RulesDefinition.MaximumItems ||
            definition.Calculations.Count > RulesDefinition.MaximumItems ||
            definition.Rules.Count > (definition.HasDecisions ? RulesDefinition.MaximumDecisionRules : RulesDefinition.MaximumItems) ||
            definition.Constraints?.Count > RulesDefinition.MaximumItems ||
            definition.Audits?.Count > RulesDefinition.MaximumItems ||
            definition.State?.Count > RulesDefinition.MaximumItems ||
            definition.ClearAlarms?.Count > RulesDefinition.MaximumItems)
            issues.Add(new("RULES_TOO_MANY_ITEMS", "", "A module may have at most 32 settings, calculations, rules, constraints, audits, state items and cleared alarms."));
        ValidateDecisions(definition, issues);
        ValidateNotes(definition, inputs, issues);

        for (var i = 0; i < definition.Parameters.Count; i++)
        {
            var p = definition.Parameters[i];
            var path = $"parameters[{i}]";
            var kind = p.EffectiveKind switch
            {
                RulesParameter.BoolKind => RuleValueKind.Boolean,
                RulesParameter.EnumKind => RuleValueKind.Text,
                _ => RuleValueKind.Number
            };
            if (p.EffectiveKind is not (RulesParameter.NumberKind or RulesParameter.BoolKind or RulesParameter.EnumKind))
                issues.Add(new("RULES_PARAMETER_KIND_INVALID", path + ".kind", "A setting is a number, a bool or an enum."));
            if (!Declare(kinds, p.Id, path, issues, kind)) continue;
            settingKinds[p.Id] = kind;
            if (p.Optional)
            {
                optionalSettings.Add(p.Id);
                optional.Add(p.Id);
                if (p.Default is not null || p.DefaultValue is not null)
                    issues.Add(new("RULES_OPTIONAL_DEFAULT", path, "An optional setting has no default."));
            }
            else if (kind != RuleValueKind.Text && p.Default is null)
                issues.Add(new("RULES_DEFAULT_REQUIRED", path, "A setting needs a default, or mark it optional."));

            if (kind == RuleValueKind.Boolean)
            {
                if (p.Default is not (null or 0m or 1m))
                    issues.Add(new("RULES_DEFAULT_OUT_OF_RANGE", path, "A bool setting defaults to 0 (false) or 1 (true)."));
                continue;
            }

            if (kind == RuleValueKind.Text)
            {
                ValidateEnumSetting(p, path, issues);
                if (p.Values is { Count: > 0 } allowed) enums[p.Id] = allowed;
                continue;
            }

            if (p.Minimum is { } min && p.Maximum is { } max && min > max)
                issues.Add(new("RULES_RANGE_INVALID", path, "The allowed minimum is above the allowed maximum."));
            if (p.Default is { } value && ((p.Minimum is { } lo && value < lo) || (p.Maximum is { } hi && value > hi)))
                issues.Add(new("RULES_DEFAULT_OUT_OF_RANGE", path, "The default is outside the allowed range."));
        }

        ValidateConstraints(definition, settingKinds, enums, optionalSettings, issues);
        ValidateAudits(definition, inputs, settingKinds, scope, issues);
        ValidateAlarmList(definition.ClearAlarms, "clearAlarms", issues);
        for (var i = 0; i < definition.Calculations.Count; i++)
        {
            var path = $"calculations[{i}]";
            var calculation = definition.Calculations[i];
            // A calculation reads only what is declared before it, so order is the order of working.
            var kind = Check(calculation.Expression, scope, path + ".expression", issues);
            if (calculation.EffectiveKind is not (RulesCalculation.NumberKind or RulesCalculation.BoolKind))
                issues.Add(new("RULES_CALCULATION_KIND_INVALID", path + ".kind", "A calculation is a number or a yes or no (bool)."));
            // A yes or no calculation names a condition once, so rules, invariants and state updates can read it by name.
            var declared = calculation.IsCondition ? RuleValueKind.Boolean : RuleValueKind.Number;
            if (kind is { } found && found != declared)
                issues.Add(new("RULE_EXPRESSION_TYPE", path + ".expression", calculation.IsCondition
                    ? "A yes or no calculation must be true or false, such as Fillage < 40."
                    : "A calculation must produce a number.", 0, calculation.Expression.Length));
            if (calculation.IsCondition && !string.IsNullOrWhiteSpace(calculation.Unit))
                issues.Add(new("RULES_CALCULATION_UNIT", path + ".unit", "A yes or no calculation has no unit."));
            Declare(kinds, calculation.Id, path, issues, declared);
        }

        var ruleIds = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < definition.Rules.Count; i++)
        {
            var rule = definition.Rules[i];
            var path = $"rules[{i}]";
            if (!IsIdentifier(rule.Id) || !ruleIds.Add(rule.Id))
                issues.Add(new("RULES_ID_INVALID", path, "A rule needs a unique name of letters, digits and underscores."));
            var when = Check(rule.When, scope, path + ".when", issues);
            if (when is { } w && w != RuleValueKind.Boolean)
                issues.Add(new("RULE_EXPRESSION_TYPE", path + ".when", "A condition must be true or false.", 0, rule.When.Length));
            if (string.IsNullOrWhiteSpace(rule.Reason) || rule.Reason.Length > MaximumReasonLength)
                issues.Add(new("RULES_REASON_REQUIRED", path + ".reason", "Every rule needs a reason of up to 500 characters."));
            else
                ValidateTemplate(rule.Reason, kinds, path + ".reason", issues);
            if (rule.ReasonCode is not null && !IsOutcomeCode(rule.ReasonCode))
                issues.Add(new("RULES_REASON_CODE_INVALID", path + ".reasonCode", "The reason code is upper case letters, digits and underscores."));
            if (!IsOutcomeCode(rule.OutcomeCode))
                issues.Add(new("RULES_OUTCOME_INVALID", path + ".outcomeCode", "The outcome code is upper case letters, digits and underscores."));
            if (rule.Title is { Length: > RulesSyntax.MaximumTitleLength })
                issues.Add(new("RULES_TITLE_TOO_LONG", path + ".title", "The title is too long."));
            if (rule.Recommend is { } recommend) ValidateRecommendation(recommend, scope, path + ".recommend", issues);
            if (rule.Group is { } group)
            {
                if (rule.Recommend is not null)
                    issues.Add(new("RULES_GROUP_RECOMMEND_CONFLICT", path + ".group", "A rule recommends one setpoint or a group of setpoints, not both."));
                ValidateGroup(group, scope, path + ".group", issues);
            }
            if (rule.Alarm is { } alarm) ValidateAlarm(alarm, path + ".alarm", issues);
            if (rule.OncePer is not (null or RulesDefinition.DayGuard))
                issues.Add(new("RULES_ONCE_PER_INVALID", path + ".oncePer", "A rule can run once per \"day\" (UTC), the only guard today."));
            ValidateSet(rule.Set, scope, path + ".set", issues);
        }

        return issues;
    }

    /// <summary>
    /// The decisions of a module that makes several: between one and eight, each with its own name, its own rules (at least
    /// one and at most 32), and every rule naming one of them. A setpoint, a state item or an alarm is changed by the rules of
    /// one decision only, so two decisions of the same run can never ask for different values of the same thing.
    /// A module without decisions has rules that name none.
    /// </summary>
    private static void ValidateDecisions(RulesDefinition definition, List<RulesIssue> issues)
    {
        if (definition.Decisions is not { } decisions)
        {
            for (var i = 0; i < definition.Rules.Count; i++)
                if (definition.Rules[i].Decision is not null)
                    issues.Add(new("RULES_DECISION_UNKNOWN", $"rules[{i}].decision", "This module makes one decision, so its rules name none."));
            return;
        }

        if (decisions.Count is < 1 or > RulesDefinition.MaximumDecisions)
            issues.Add(new("RULES_DECISIONS_COUNT", "decisions", "A module makes between one and eight decisions."));
        var ids = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < decisions.Count; i++)
        {
            var decision = decisions[i];
            var path = $"decisions[{i}]";
            if (!IsIdentifier(decision.Id) || !ids.Add(decision.Id))
            {
                issues.Add(new("RULES_DECISION_ID_INVALID", path + ".id", "A decision needs a unique name of letters, digits and underscores."));
                continue;
            }
            if (decision.Title is { Length: > RulesSyntax.MaximumTitleLength })
                issues.Add(new("RULES_TITLE_TOO_LONG", path + ".title", "The title is too long."));
            var count = definition.RulesOf(decision.Id).Count();
            if (count == 0)
                issues.Add(new("RULES_DECISION_EMPTY", path, $"Decision '{decision.Id}' needs at least one rule."));
            else if (count > RulesDefinition.MaximumItems)
                issues.Add(new("RULES_TOO_MANY_ITEMS", path, $"Decision '{decision.Id}' may have at most 32 rules."));
        }

        var owners = new Dictionary<(string Kind, string Name), string>();
        for (var i = 0; i < definition.Rules.Count; i++)
        {
            var rule = definition.Rules[i];
            var path = $"rules[{i}]";
            if (rule.Decision is not { } owner || !ids.Contains(owner))
            {
                issues.Add(new("RULES_DECISION_UNKNOWN", path + ".decision", "Every rule names one of the module's decisions."));
                continue;
            }

            var changes = new List<(string Kind, string Name)>();
            changes.AddRange(rule.Recommendations.Select(item => ("setpoint", item.Setpoint.Trim())));
            changes.AddRange((rule.Set?.Keys ?? []).Select(name => ("state item", name)));
            if (rule.Alarm is { } alarm) changes.Add(("alarm", alarm.Id));
            foreach (var change in changes)
            {
                if (!owners.TryAdd(change, owner) && owners[change] != owner)
                    issues.Add(new("RULES_DECISION_OWNERSHIP", path,
                        $"The {change.Kind} '{change.Name}' is already changed by decision '{owners[change]}'. Each setpoint, state item and alarm belongs to one decision."));
            }
        }
    }

    /// <summary>
    /// The notes of a definition: each is plain text of up to <see cref="RulesSyntax.MaximumNoteLength"/> characters that
    /// is not blank, and an input's note names one of the module's inputs. A run never reads a note, so nothing else is checked.
    /// </summary>
    private static void ValidateNotes(RulesDefinition definition, IReadOnlyCollection<RulesInput> inputs, List<RulesIssue> issues)
    {
        void Check(string? note, string path)
        {
            if (note is not null && (string.IsNullOrWhiteSpace(note) || note.Length > RulesSyntax.MaximumNoteLength))
                issues.Add(new("RULES_NOTE_INVALID", path, $"A note has between 1 and {RulesSyntax.MaximumNoteLength} characters."));
        }

        void CheckAll<T>(IReadOnlyList<T>? items, string list, Func<T, string?> note)
        {
            for (var i = 0; i < (items?.Count ?? 0); i++)
                Check(note(items![i]), $"{list}[{i}].note");
        }

        CheckAll(definition.Parameters, "parameters", item => item.Note);
        CheckAll(definition.Calculations, "calculations", item => item.Note);
        CheckAll(definition.Rules, "rules", item => item.Note);
        CheckAll(definition.Audits, "audits", item => item.Note);
        CheckAll(definition.State, "state", item => item.Note);
        CheckAll(definition.Decisions, "decisions", item => item.Note);
        if (definition.InputNotes is not { } notes) return;
        var names = inputs.Select(input => input.Name).ToHashSet(StringComparer.Ordinal);
        foreach (var (name, note) in notes)
        {
            if (names.Contains(name))
                Check(note, "inputNotes." + name);
            else
                issues.Add(new("RULES_NOTE_INPUT_UNKNOWN", "inputNotes." + name, $"The note is for '{name}', which is not an input of the module."));
        }
    }

    private static void ValidateState(RulesDefinition definition, Dictionary<string, RuleValueKind> stateKinds, List<RulesIssue> issues)
    {
        for (var i = 0; i < (definition.State?.Count ?? 0); i++)
        {
            var item = definition.State![i];
            var path = $"state[{i}]";
            if (!IsIdentifier(item.Name) || stateKinds.ContainsKey(item.Name) ||
                RuleEvaluator.FunctionNames.Contains(item.Name, StringComparer.OrdinalIgnoreCase))
            {
                issues.Add(new("RULES_STATE_NAME_INVALID", path + ".name", "A state name is letters, digits and underscores, starts with a letter, and is used once."));
                continue;
            }

            switch (item.Kind)
            {
                case RulesStateItem.NumberKind: stateKinds[item.Name] = RuleValueKind.Number; break;
                case RulesStateItem.BoolKind: stateKinds[item.Name] = RuleValueKind.Boolean; break;
                case RulesStateItem.TextKind: stateKinds[item.Name] = RuleValueKind.Text; break;
                default:
                    issues.Add(new("RULES_STATE_KIND_INVALID", path + ".kind", "A state item is a number, a bool or text."));
                    break;
            }
        }
    }

    private static void ValidateSet(IReadOnlyDictionary<string, string>? set, RuleScope scope, string path, List<RulesIssue> issues)
    {
        if (set is not { Count: > 0 }) return;
        if (set.Count > RulesDefinition.MaximumItems)
            issues.Add(new("RULES_TOO_MANY_ITEMS", path, "A rule may set at most 32 state items."));
        foreach (var (name, expression) in set)
        {
            var itemPath = path + "." + name;
            if (!scope.State.TryGetValue(name, out var stateKind))
            {
                issues.Add(new("RULES_STATE_UNKNOWN", itemPath, $"'{name}' is not a state item of this module."));
                continue;
            }

            var kind = Check(expression, scope, itemPath, issues);
            if (kind is { } found && found != stateKind)
                issues.Add(new("RULES_STATE_SET_TYPE", itemPath, $"'{name}' keeps {stateKind.ToString().ToLowerInvariant()} values, but this expression produces {found.ToString().ToLowerInvariant()}.", 0, expression.Length));
        }
    }

    private static void ValidateAlarm(RulesAlarm alarm, string path, List<RulesIssue> issues)
    {
        if (!IsAlarmId(alarm.Id))
            issues.Add(new("RULES_ALARM_ID_INVALID", path + ".id", "An alarm id is letters, digits, underscores and hyphens, up to 64 characters."));
        if (alarm.Action is not (RulesAlarm.SetAction or RulesAlarm.ClearAction))
            issues.Add(new("RULES_ALARM_ACTION_INVALID", path + ".action", "An alarm action is \"set\" or \"clear\"."));
    }

    private static void ValidateAlarmList(IReadOnlyList<string>? ids, string path, List<RulesIssue> issues)
    {
        if (ids is null) return;
        for (var i = 0; i < ids.Count; i++)
        {
            if (!IsAlarmId(ids[i]) || ids.Take(i).Contains(ids[i], StringComparer.Ordinal))
                issues.Add(new("RULES_ALARM_ID_INVALID", $"{path}[{i}]", "An alarm id is letters, digits, underscores and hyphens, up to 64 characters, and is listed once."));
        }
    }

    private static readonly string[] AuditTemplateNames = ["Audit", "Elements", "Failed", "Expected"];
    private static readonly string[] FormulaAuditTemplateNames = ["Audit", "Check"];

    // Checks run before the calculations, so the scope here knows the inputs, the settings and the run state, and a
    // calculation is not declared yet: a formula that reads one is refused as reading an unknown name.
    private static void ValidateAudits(RulesDefinition definition, IReadOnlyCollection<RulesInput> inputs,
        Dictionary<string, RuleValueKind> settingKinds, RuleScope scope, List<RulesIssue> issues)
    {
        if (definition.AuditMode is not (null or RulesDefinition.FirstFailMode or RulesDefinition.ReportAllMode))
            issues.Add(new("RULES_AUDIT_MODE_INVALID", "auditMode", "The audit mode is \"first\" (stop at the first failed audit) or \"all\" (report every failed audit)."));
        if (definition.Audits is not { Count: > 0 } audits) return;
        var byName = new Dictionary<string, RulesInput>(StringComparer.Ordinal);
        foreach (var input in inputs) byName.TryAdd(input.Name, input);
        var valueNames = byName.Values.Where(input => input.Required).Select(input => input.Name).Concat(settingKinds.Keys).ToArray();
        var listedTemplateNames = valueNames.Concat(AuditTemplateNames).ToHashSet(StringComparer.Ordinal);
        var formulaTemplateNames = valueNames.Concat(FormulaAuditTemplateNames).ToHashSet(StringComparer.Ordinal);
        var calculations = definition.Calculations.Select(item => item.Id).ToHashSet(StringComparer.Ordinal);
        var ids = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < audits.Count; i++)
        {
            var audit = audits[i];
            var path = $"audits[{i}]";
            if (!IsIdentifier(audit.Id) || !ids.Add(audit.Id))
                issues.Add(new("RULES_AUDIT_ID_INVALID", path + ".id", "An audit needs a unique name of letters, digits and underscores."));
            if (audit.IsFormula)
                ValidateFormulaAudit(audit, path, scope, calculations, issues);
            else
                ValidateListedAudit(audit, path, byName, issues);

            var failure = audit.OnFail;
            var failPath = path + ".onFail";
            if (!IsOutcomeCode(failure.OutcomeCode))
                issues.Add(new("RULES_OUTCOME_INVALID", failPath + ".outcomeCode", "The outcome code is upper case letters, digits and underscores."));
            if (failure.ReasonCode is not null && (!IsOutcomeCode(failure.ReasonCode) || failure.ReasonCode == AuditElementMissing))
                issues.Add(new("RULES_REASON_CODE_INVALID", failPath + ".reasonCode", "The reason code is upper case letters, digits and underscores, and " + AuditElementMissing + " is kept for an input with no value."));
            if (failure.Reason is { } reason)
            {
                if (reason.Length is 0 or > MaximumReasonLength)
                    issues.Add(new("RULES_REASON_REQUIRED", failPath + ".reason", "An audit reason is up to 500 characters."));
                else
                    ValidateTemplate(reason, audit.IsFormula ? formulaTemplateNames : listedTemplateNames, failPath + ".reason", issues);
            }

            if (failure.Alarm is { } alarm) ValidateAlarm(alarm, failPath + ".alarm", issues);
        }
    }

    // A check that lists inputs: 1 to 32 different inputs of one kind, all of which must equal the expected value.
    private static void ValidateListedAudit(RulesAudit audit, string path, Dictionary<string, RulesInput> byName, List<RulesIssue> issues)
    {
        if (audit.Mode is not (null or RulesAudit.AllMode))
            issues.Add(new("RULES_AUDIT_MODE_INVALID", path + ".mode", "The audit mode is \"all\": every element must equal the expected value."));
        var elements = audit.Elements ?? [];
        var resolved = new List<RulesInput>();
        if (elements.Count is < 1 or > RulesDefinition.MaximumItems ||
            elements.Distinct(StringComparer.Ordinal).Count() != elements.Count)
            issues.Add(new("RULES_AUDIT_ELEMENTS_INVALID", path + ".elements", "An audit lists 1 to 32 different inputs, or is written as one formula."));
        for (var j = 0; j < elements.Count; j++)
        {
            if (byName.TryGetValue(elements[j], out var element)) resolved.Add(element);
            else
                issues.Add(new("RULES_AUDIT_ELEMENT_UNKNOWN", $"{path}.elements[{j}]", $"'{elements[j]}' is not an input of this module."));
        }

        if (audit.Expected is not { } expected)
            issues.Add(new("RULES_AUDIT_EXPECTED_INVALID", path + ".expected", "An audit that lists inputs needs the value they must equal."));
        else if (resolved.Select(element => element.Kind).Distinct().Count() > 1)
            issues.Add(new("RULES_AUDIT_ELEMENTS_MIXED", path + ".elements", "An audit compares inputs of one kind: all numbers or all enums."));
        else if (resolved.Count > 0 && !ExpectedFits(resolved, expected))
            issues.Add(new("RULES_AUDIT_EXPECTED_INVALID", path + ".expected",
                resolved[0].Kind == RulesInput.EnumKind
                    ? "The expected value must be one of the values of every enum input the audit lists."
                    : "The expected value must be a number."));
    }

    // A check written as one formula: true or false, over the inputs, settings and previous run state, with nothing listed.
    private static void ValidateFormulaAudit(RulesAudit audit, string path, RuleScope scope, HashSet<string> calculations,
        List<RulesIssue> issues)
    {
        if (audit.Elements is not null || audit.Expected is not null || audit.Mode is not null)
            issues.Add(new("RULES_AUDIT_FORM_INVALID", path, "An audit either lists inputs and the value they must equal, or is one formula, not both."));
        var check = audit.Check!;
        if (string.IsNullOrWhiteSpace(check))
        {
            issues.Add(new("RULE_EXPRESSION_SYNTAX", path + ".check", "Write the formula that must be true, such as Fill <= 100."));
            return;
        }

        var before = issues.Count;
        var kind = Check(check, scope, path + ".check", issues);
        for (var at = before; at < issues.Count; at++)
        {
            var issue = issues[at];
            if (issue is { Code: "RULE_EXPRESSION_UNKNOWN_NAME", Start: >= 0 and var start, End: var end } &&
                end > start && end <= check.Length && calculations.Contains(check[start..end]))
                issues[at] = issue with
                {
                    Message = $"Checks run before the calculations, so '{check[start..end]}' has no value yet. Read inputs, settings and previous values."
                };
        }

        if (kind is { } found && found != RuleValueKind.Boolean)
            issues.Add(new("RULE_EXPRESSION_TYPE", path + ".check", "A check must be true or false, such as Fill <= 100.", 0, check.Length));
    }

    private static bool ExpectedFits(List<RulesInput> elements, string expected) =>
        elements[0].Kind == RulesInput.EnumKind
            ? elements.All(element => (element.Values ?? []).Contains(expected, StringComparer.Ordinal))
            : decimal.TryParse(expected, NumberStyles.Number, CultureInfo.InvariantCulture, out _);

    /// <summary>
    /// Checks what the inputs ask of the settings: a History window named by a setting must be a number setting whose
    /// whole range, default included, stays within the allowed window; a filter must be a true or false expression over its sample value.
    /// </summary>
    public static IReadOnlyList<RulesIssue> ValidateRequirements(RulesDefinition definition,
        IReadOnlyCollection<LogicDataRequirement> requirements)
    {
        var issues = new List<RulesIssue>();
        var index = 0;
        foreach (var requirement in requirements)
        {
            var path = $"inputs[{index++}]";
            if (requirement.WindowMinutesFrom is { } from)
            {
                var parameter = definition.Parameters.FirstOrDefault(p => p.Id == from);
                if (parameter is null || parameter.EffectiveKind != RulesParameter.NumberKind || parameter.Default is not { } initial)
                    issues.Add(new("RULES_WINDOW_SETTING_INVALID", path + ".windowMinutesFrom",
                        $"'{from}' is not a number setting with a default in this module."));
                else if (parameter.Minimum is not { } low || parameter.Maximum is not { } high ||
                    low < HistoryAggregation.MinimumWindowMinutes || high > HistoryAggregation.MaximumWindowMinutes ||
                    initial < low || initial > high)
                    issues.Add(new("RULES_WINDOW_SETTING_RANGE", path + ".windowMinutesFrom",
                        $"'{from}' needs a minimum and maximum within {HistoryAggregation.MinimumWindowMinutes} to {HistoryAggregation.MaximumWindowMinutes} minutes."));
            }

            if (requirement.Where is { } where)
            {
                var kind = Check(where, new RuleScope(HistoryAggregation.FilterKinds), path + ".where", issues);
                if (kind is { } found && found != RuleValueKind.Boolean)
                    issues.Add(new("RULE_EXPRESSION_TYPE", path + ".where", "A filter must be true or false.", 0, where.Length));
            }
        }
        return issues;
    }

    private static void ValidateEnumSetting(RulesParameter p, string path, List<RulesIssue> issues)
    {
        if (p.Values is not { Count: > 0 and <= RulesSyntax.MaximumEnumValues } values ||
            values.Any(value => string.IsNullOrWhiteSpace(value) || value.Length > RulesSyntax.MaximumEnumValueLength) ||
            values.Distinct(StringComparer.Ordinal).Count() != values.Count)
        {
            issues.Add(new("RULES_ENUM_VALUES_INVALID", path + ".values", "An enum setting lists 1 to 32 different values of up to 64 characters."));
            return;
        }

        if (p.DefaultValue is { } text && !values.Contains(text, StringComparer.Ordinal))
            issues.Add(new("RULES_DEFAULT_OUT_OF_RANGE", path + ".defaultValue", "The default is not one of the values."));
    }

    private static void ValidateConstraints(RulesDefinition definition, Dictionary<string, RuleValueKind> settingKinds,
        Dictionary<string, IReadOnlyList<string>> enums, HashSet<string> optionalSettings, List<RulesIssue> issues)
    {
        if (definition.Constraints is not { Count: > 0 } constraints) return;
        var scope = new RuleScope(settingKinds, optionalSettings, enums);
        Dictionary<string, RuleValue>? defaults;
        try
        {
            defaults = SettingValues(definition, new Dictionary<string, RuleValue>(), null);
        }
        catch (RuleExpressionException)
        {
            defaults = null;
        }

        for (var i = 0; i < constraints.Count; i++)
        {
            var path = $"constraints[{i}]";
            var kind = Check(constraints[i], scope, path, issues);
            if (kind is not { } found) continue;
            if (found != RuleValueKind.Boolean)
            {
                issues.Add(new("RULE_EXPRESSION_TYPE", path, "A constraint must be true or false.", 0, constraints[i].Length));
                continue;
            }

            if (defaults is null) continue;
            try
            {
                if (!RuleEvaluator.Evaluate(RuleExpressionParser.Parse(constraints[i]), defaults).Boolean)
                    issues.Add(new("RULES_CONSTRAINT_VIOLATED", path, "The default settings do not satisfy this constraint."));
            }
            catch (RuleExpressionException ex)
            {
                issues.Add(new(ex.Code, path, ex.Message));
            }
        }
    }

    private static void ValidateTemplate(string reason, Dictionary<string, RuleValueKind> kinds, string path, List<RulesIssue> issues) =>
        ValidateTemplate(reason, kinds.ContainsKey, path, issues);

    private static void ValidateTemplate(string reason, ISet<string> names, string path, List<RulesIssue> issues) =>
        ValidateTemplate(reason, names.Contains, path, issues);

    private static void ValidateTemplate(string reason, Func<string, bool> isKnown, string path, List<RulesIssue> issues)
    {
        try
        {
            foreach (var name in RuleTemplate.Names(reason))
                if (!isKnown(name))
                    issues.Add(new("RULES_REASON_UNKNOWN_NAME", path, $"'{{{name}}}' is not an input, setting or calculation of this module."));
        }
        catch (RuleExpressionException ex)
        {
            issues.Add(new(ex.Code, path, ex.Message));
        }
    }

    private static void ValidateGroup(RulesActionGroup group, RuleScope scope, string path, List<RulesIssue> issues)
    {
        if (group.Members is not { Count: >= RulesActionGroup.MinimumMembers and <= RulesActionGroup.MaximumMembers } members)
        {
            issues.Add(new("RULES_GROUP_SIZE", path + ".members",
                $"A group changes {RulesActionGroup.MinimumMembers} to {RulesActionGroup.MaximumMembers} setpoints together."));
            members = group.Members ?? [];
        }

        var names = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < members.Count; i++)
        {
            var member = members[i];
            var memberPath = $"{path}.members[{i}]";
            ValidateRecommendation(member, scope, memberPath, issues);
            var setpoint = member.Setpoint?.Trim() ?? string.Empty;
            if (setpoint.Length > 0)
            {
                if (!IsIdentifier(setpoint))
                    issues.Add(new("RULES_GROUP_SETPOINT_INVALID", memberPath + ".setpoint",
                        "A grouped setpoint is letters, digits and underscores, and starts with a letter, so an invariant can name it."));
                else if (!names.Add(setpoint))
                    issues.Add(new("RULES_GROUP_SETPOINT_DUPLICATE", memberPath + ".setpoint", "A setpoint can be in a group once."));
                else if (scope.Kinds.ContainsKey(setpoint) || RuleEvaluator.FunctionNames.Contains(setpoint, StringComparer.OrdinalIgnoreCase))
                    issues.Add(new("RULES_GROUP_SETPOINT_INVALID", memberPath + ".setpoint",
                        $"'{setpoint}' is also the name of an input, setting or calculation. Give the input another name so an invariant can tell them apart."));
            }

            if (string.IsNullOrWhiteSpace(member.CurrentValue) &&
                !issues.Any(issue => issue.Path == memberPath + ".currentValue" && issue.Code == "RULES_CURRENT_VALUE_REQUIRED"))
                issues.Add(new("RULES_CURRENT_VALUE_REQUIRED", memberPath + ".currentValue",
                    "A grouped setpoint needs the current value, which its rollback restores."));
        }

        if (members.Count(member => !string.IsNullOrWhiteSpace(member.Command)) is > 0 and var commands && commands != members.Count)
            issues.Add(new("RULES_GROUP_COMMAND_MIXED", path + ".members", "Every setpoint of a group sends a command, or none does."));

        var invariants = group.Invariants ?? [];
        if (invariants.Count > RulesDefinition.MaximumItems)
            issues.Add(new("RULES_TOO_MANY_ITEMS", path + ".invariants", "A group may have at most 32 invariants."));
        var proposed = new Dictionary<string, RuleValueKind>(scope.Kinds, StringComparer.Ordinal);
        foreach (var name in names) proposed.TryAdd(name, RuleValueKind.Number);
        var invariantScope = new RuleScope(proposed, scope.Optional, scope.Enums, scope.State);
        var ids = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < invariants.Count; i++)
        {
            var invariant = invariants[i];
            var invariantPath = $"{path}.invariants[{i}]";
            if (!IsIdentifier(invariant.Id) || !ids.Add(invariant.Id))
                issues.Add(new("RULES_ID_INVALID", invariantPath, "An invariant needs a unique name of letters, digits and underscores."));
            var kind = Check(invariant.Expression, invariantScope, invariantPath + ".expression", issues);
            if (kind is { } found && found != RuleValueKind.Boolean)
                issues.Add(new("RULE_EXPRESSION_TYPE", invariantPath + ".expression", "A condition must be true or false.", 0, invariant.Expression.Length));
            if (string.IsNullOrWhiteSpace(invariant.Reason) || invariant.Reason.Length > MaximumReasonLength)
                issues.Add(new("RULES_REASON_REQUIRED", invariantPath + ".reason", "Every invariant needs a reason of up to 500 characters."));
            else
                ValidateTemplate(invariant.Reason, proposed, invariantPath + ".reason", issues);
            if (invariant.ReasonCode is not null && !IsOutcomeCode(invariant.ReasonCode))
                issues.Add(new("RULES_REASON_CODE_INVALID", invariantPath + ".reasonCode", "The reason code is upper case letters, digits and underscores."));
            if (!IsOutcomeCode(invariant.OutcomeCode))
                issues.Add(new("RULES_OUTCOME_INVALID", invariantPath + ".outcomeCode", "The outcome code is upper case letters, digits and underscores."));
        }
    }

    private static void ValidateRecommendation(RulesRecommendation recommend, RuleScope scope,
        string path, List<RulesIssue> issues)
    {
        var kinds = scope.Kinds;
        if (string.IsNullOrWhiteSpace(recommend.Setpoint) || recommend.Setpoint.Length > RulesSyntax.MaximumSetpointLength)
            issues.Add(new("RULES_SETPOINT_REQUIRED", path + ".setpoint", "Name the setpoint to change."));
        if (!string.IsNullOrWhiteSpace(recommend.Command))
        {
            if (!IsIdentifier(recommend.Command.Trim()) || recommend.Command.Trim().Length > RulesSyntax.MaximumIdentifierLength)
                issues.Add(new("RULES_COMMAND_INVALID", path + ".command", "A command is letters, digits and underscores, up to 64 characters."));
        }

        var kind = Check(recommend.ValueExpression, scope, path + ".valueExpression", issues);
        if (kind is { } found && found != RuleValueKind.Number)
            issues.Add(new("RULE_EXPRESSION_TYPE", path + ".valueExpression", "The suggested value must be a number.", 0, recommend.ValueExpression.Length));
        foreach (var (name, field) in new[] { (recommend.MinimumFrom, "minimumFrom"), (recommend.MaximumFrom, "maximumFrom"), (recommend.MaximumChangeFrom, "maximumChangeFrom") })
        {
            if (!string.IsNullOrWhiteSpace(name) && (!kinds.TryGetValue(name, out var limitKind) || limitKind != RuleValueKind.Number))
                issues.Add(new("RULE_EXPRESSION_UNKNOWN_NAME", path + "." + field, "A limit must name a number in this module, such as a setting."));
        }

        if (recommend.Minimum is { } min && recommend.Maximum is { } max && min > max && string.IsNullOrWhiteSpace(recommend.MinimumFrom) && string.IsNullOrWhiteSpace(recommend.MaximumFrom))
            issues.Add(new("RULES_LIMIT_INVALID", path, "The minimum limit is above the maximum limit."));
        if (recommend.Deadband is <= 0)
            issues.Add(new("RULES_LIMIT_INVALID", path + ".deadband", "The deadband must be above zero."));
        if (recommend.Increment is <= 0)
            issues.Add(new("RULES_LIMIT_INVALID", path + ".increment", "The increment must be above zero."));
        if (recommend.Deadband is not null && string.IsNullOrWhiteSpace(recommend.CurrentValue))
            issues.Add(new("RULES_CURRENT_VALUE_REQUIRED", path + ".currentValue", "A deadband needs the current value to measure from."));
        if (recommend.MaximumChange is { } change && change <= 0 && string.IsNullOrWhiteSpace(recommend.MaximumChangeFrom))
            issues.Add(new("RULES_LIMIT_INVALID", path + ".maximumChange", "The largest change must be above zero."));
        if ((recommend.MaximumChange is not null || !string.IsNullOrWhiteSpace(recommend.MaximumChangeFrom)) && string.IsNullOrWhiteSpace(recommend.CurrentValue))
            issues.Add(new("RULES_CURRENT_VALUE_REQUIRED", path + ".currentValue",
                "A largest change needs the current value to measure from."));
        if (!string.IsNullOrWhiteSpace(recommend.CurrentValue) &&
            (!kinds.TryGetValue(recommend.CurrentValue, out var currentKind) || currentKind != RuleValueKind.Number))
            issues.Add(new("RULE_EXPRESSION_UNKNOWN_NAME", path + ".currentValue", "The current value is not a number in this module."));
    }

    /// <summary>Runs the rules in order against the inputs and any setting values chosen; a setting not chosen keeps its default.</summary>
    public static RulesRunResult Run(RulesDefinition definition, IReadOnlyDictionary<string, decimal> inputs,
        IReadOnlyDictionary<string, decimal> settings) =>
        Run(definition, inputs.ToDictionary(item => item.Key, item => RuleValue.OfNumber(item.Value), StringComparer.Ordinal),
            settings.ToDictionary(item => item.Key, item => RuleValue.OfNumber(item.Value), StringComparer.Ordinal));

    /// <summary>
    /// Runs the rules with typed values. An optional input that has no value is left out of the inputs; a bool setting
    /// may be chosen as a boolean or as 0 or 1, and an enum setting as one of its values.
    /// </summary>
    public static RulesRunResult Run(RulesDefinition definition, IReadOnlyDictionary<string, RuleValue> inputs,
        IReadOnlyDictionary<string, RuleValue> settings, RulesRunContext? context = null)
    {
        var trace = new List<RulesTraceStep>();
        var calculated = new Dictionary<string, decimal>(StringComparer.Ordinal);
        var conditions = new Dictionary<string, bool>(StringComparer.Ordinal);

        var values = new Dictionary<string, RuleValue>(StringComparer.Ordinal);
        foreach (var input in inputs)
        {
            values[input.Key] = input.Value;
            trace.Add(new("input", input.Key, input.Value.ToString()));
        }

        var settingValues = SettingValues(definition, settings, trace);
        foreach (var setting in settingValues) values[setting.Key] = setting.Value;

        foreach (var constraint in definition.Constraints ?? [])
            if (!RuleEvaluator.Evaluate(RuleExpressionParser.Parse(constraint), settingValues).Boolean)
                throw new RuleExpressionException("RULES_CONSTRAINT_VIOLATED", $"The settings do not satisfy '{constraint}'.");

        var previous = context?.PreviousState ?? new Dictionary<string, string>();
        foreach (var item in definition.State ?? [])
        {
            if (!previous.TryGetValue(item.Name, out var stored)) continue;
            var value = ParseState(item, stored);
            values[RuleEvaluator.PreviousKey(item.Name)] = value;
            trace.Add(new("state", item.Name, "previous " + value));
        }

        if (context?.EmptyHistoryInputs is { Count: > 0 } empty)
        {
            foreach (var name in empty) trace.Add(new("history", name, "no samples in the window"));
            var names = string.Join(", ", empty);
            return new(HistoryWindowEmpty, null, null, null, calculated, trace,
                $"The history window of {names} had no samples, so no rule was evaluated and nothing is proposed.", null, null,
                Intents(definition, []), Carry(definition, previous, new Dictionary<string, string>()));
        }

        var audits = RunAudits(definition, values, trace, out var auditFailure);
        if (auditFailure is { } failed)
            return new(failed.OutcomeCode, failed.Id, null, null, calculated, trace, failed.Reason, failed.ReasonCode, audits,
                Intents(definition, failed.Alarms), Carry(definition, previous, new Dictionary<string, string>()));

        foreach (var calculation in definition.Calculations)
        {
            var result = RuleEvaluator.Evaluate(RuleExpressionParser.Parse(calculation.Expression), values);
            values[calculation.Id] = result;
            if (calculation.IsCondition) conditions[calculation.Id] = result.Boolean;
            else calculated[calculation.Id] = result.Number;
            trace.Add(new("calculation", calculation.Id, result.ToString()));
        }

        if (definition.Decisions is { } decisions)
        {
            // Each decision reaches its own outcome over the same values; what they change is merged, and the
            // validation guarantees no two decisions change the same setpoint, state item or alarm.
            var results = new List<RulesDecisionResult>(decisions.Count);
            var alarms = new List<RulesAlarmIntent>();
            var updates = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var item in decisions)
            {
                trace.Add(new("decision", item.Id, "evaluating"));
                var decided = Decide(definition.RulesOf(item.Id), values, context, previous, trace);
                results.Add(new(item.Id, decided.OutcomeCode, decided.Rule?.Id, decided.Rule?.Title ?? (decided.Rule is null ? null : item.Title),
                    decided.Proposal, decided.Reason, decided.ReasonCode, decided.Group));
                trace.Add(new("decision", item.Id, decided.OutcomeCode));
                alarms.AddRange(decided.Alarms);
                foreach (var update in decided.Updates) updates[update.Key] = update.Value;
            }

            return new(RulesDefinition.DecisionsOutcome, null, null, null, calculated, trace, null, null, audits,
                Intents(definition, alarms), Carry(definition, previous, updates), null, results, conditions);
        }

        var single = Decide(definition.Rules, values, context, previous, trace);
        return new(single.OutcomeCode, single.Rule?.Id, single.Rule?.Title, single.Proposal, calculated, trace, single.Reason,
            single.ReasonCode, audits, Intents(definition, single.Alarms), Carry(definition, previous, single.Updates), single.Group,
            Conditions: conditions);
    }

    /// <summary>What one ordered list of rules decided: the first rule that matched and was not already decided today, or none.</summary>
    private sealed record Decided(string OutcomeCode, RulesRule? Rule, RulesProposal? Proposal, string? Reason, string? ReasonCode,
        IReadOnlyList<RulesAlarmIntent> Alarms, IReadOnlyDictionary<string, string> Updates, RulesGroupResult? Group);

    /// <summary>
    /// First match wins. A rule guarded once per day is skipped when it already decided today. A rule whose group is held
    /// decides the outcome but changes nothing: no state, no alarms, and no once-per mark.
    /// </summary>
    private static Decided Decide(IEnumerable<RulesRule> rules, Dictionary<string, RuleValue> values, RulesRunContext? context,
        IReadOnlyDictionary<string, string> previous, List<RulesTraceStep> trace)
    {
        foreach (var rule in rules)
        {
            var matched = RuleEvaluator.Evaluate(RuleExpressionParser.Parse(rule.When), values).Boolean;
            trace.Add(new("rule", rule.Id, matched ? "matched" : "not matched"));
            if (!matched) continue;
            var updates = new Dictionary<string, string>(StringComparer.Ordinal);
            if (rule.OncePer is not null)
            {
                if (context is null)
                    throw new RuleExpressionException("RULES_STATE_CONTEXT_REQUIRED", $"Rule '{rule.Id}' runs once per day, so the run needs the time it is evaluated.");
                var today = context.EvaluationTimeUtc.UtcDateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                if (previous.TryGetValue(OncePerPrefix + rule.Id, out var last) && last == today)
                {
                    trace.Add(new("guard", rule.Id, "skipped, it already decided on " + today + " (UTC)"));
                    continue;
                }

                updates[OncePerPrefix + rule.Id] = today;
            }

            var reason = RuleTemplate.Render(rule.Reason, values, MaximumReasonLength);
            var proposal = rule.Recommend is { } recommend ? Propose(recommend, reason, rule.ReasonCode, values, trace) : null;
            var decision = rule.Group is { } actionGroup ? DecideGroup(rule, actionGroup, values, trace) : null;
            if (decision?.Failed is { } breach)
                return new(breach.OutcomeCode, rule, null, decision.HoldReason, breach.ReasonCode, [], new Dictionary<string, string>(), decision.Result);

            foreach (var (name, expression) in rule.Set ?? new Dictionary<string, string>())
            {
                var stored = FormatState(RuleEvaluator.Evaluate(RuleExpressionParser.Parse(expression), values));
                updates[name] = stored;
                trace.Add(new("state", name, "set " + stored));
            }

            var alarms = rule.Alarm is { } alarm ? new[] { new RulesAlarmIntent(alarm.Id, alarm.Action, "rule:" + rule.Id) } : [];
            return new(rule.OutcomeCode, rule, proposal, reason, rule.ReasonCode, alarms, updates, decision?.Result);
        }

        return new(RulesDefinition.NoMatchOutcome, null, null, null, null, [], new Dictionary<string, string>(), null);
    }

    private sealed record AuditFailureDetail(string Id, string OutcomeCode, string Reason, string? ReasonCode, IReadOnlyList<RulesAlarmIntent> Alarms);

    private static List<RulesAuditResult> RunAudits(RulesDefinition definition, Dictionary<string, RuleValue> values,
        List<RulesTraceStep> trace, out AuditFailureDetail? failure)
    {
        failure = null;
        var results = new List<RulesAuditResult>();
        var failures = new List<(RulesAudit Audit, RulesAuditResult Result)>();
        foreach (var audit in definition.Audits ?? [])
        {
            var result = audit.IsFormula ? RunFormulaAudit(audit, values) : RunListedAudit(audit, values);
            results.Add(result);
            trace.Add(new("audit", audit.Id, result.Passed ? "passed"
                : (result.Missing.Count > 0 ? "no value for " + string.Join(", ", result.Missing) + (result.Mismatched.Count > 0 ? "; " : "") : "") +
                  (result.Mismatched.Count > 0 ? string.Join(", ", result.Mismatched) + " not " + audit.Expected : "") +
                  (audit.IsFormula && result.Missing.Count == 0 ? "not true: " + audit.Check : "")));
            if (result.Passed) continue;
            failures.Add((audit, result));
            if (definition.AuditMode != RulesDefinition.ReportAllMode) break;
        }

        if (failures.Count == 0) return results;
        var reasons = failures.Select(item => AuditReason(item.Audit, item.Result, values)).ToList();
        var first = failures[0];
        var reason = string.Join(" ", reasons);
        failure = new(first.Audit.Id, first.Audit.OnFail.OutcomeCode,
            reason.Length <= MaximumReasonLength ? reason : reason[..MaximumReasonLength],
            first.Result.Missing.Count > 0 ? AuditElementMissing : first.Audit.OnFail.ReasonCode,
            failures.Where(item => item.Audit.OnFail.Alarm is not null)
                .Select(item => new RulesAlarmIntent(item.Audit.OnFail.Alarm!.Id, item.Audit.OnFail.Alarm.Action, "audit:" + item.Audit.Id)).ToList());
        return results;
    }

    private static RulesAuditResult RunListedAudit(RulesAudit audit, Dictionary<string, RuleValue> values)
    {
        var elements = audit.Elements ?? [];
        var expected = audit.Expected ?? string.Empty;
        var missing = elements.Where(name => !values.ContainsKey(name)).ToList();
        var mismatched = elements.Where(name => values.TryGetValue(name, out var value) && !MatchesExpected(value, expected)).ToList();
        return new(audit.Id, missing.Count == 0 && mismatched.Count == 0, missing, mismatched);
    }

    // A formula check passes when it is true. An optional input it reads without testing hasValue first, and that has no
    // value in this run, fails it as missing, the way a listed input with no value does; any other failure ends the run.
    private static RulesAuditResult RunFormulaAudit(RulesAudit audit, Dictionary<string, RuleValue> values)
    {
        var check = RuleExpressionParser.Parse(audit.Check!);
        try
        {
            return new(audit.Id, RuleEvaluator.Evaluate(check, values).Boolean, [], []);
        }
        catch (RuleExpressionException error) when (error.Code == "RULE_EXPRESSION_MISSING_VALUE" &&
                                                    ReferenceAt(check, error.Position) is { } name)
        {
            return new(audit.Id, false, [name], []);
        }
    }

    private static string? ReferenceAt(RuleNode node, int position) => node switch
    {
        RuleReference reference => reference.Position == position ? reference.Name : null,
        RuleUnary unary => ReferenceAt(unary.Operand, position),
        RuleBinary binary => ReferenceAt(binary.Left, position) ?? ReferenceAt(binary.Right, position),
        RuleCall call => call.Arguments.Select(argument => ReferenceAt(argument, position)).FirstOrDefault(name => name is not null),
        _ => null
    };

    private static bool MatchesExpected(RuleValue value, string expected) => value.Kind switch
    {
        RuleValueKind.Number => decimal.TryParse(expected, NumberStyles.Number, CultureInfo.InvariantCulture, out var number) && value.Number == number,
        RuleValueKind.Text => string.Equals(value.Text, expected, StringComparison.Ordinal),
        _ => false
    };

    private static string AuditReason(RulesAudit audit, RulesAuditResult result, Dictionary<string, RuleValue> values)
    {
        if (result.Missing.Count > 0)
            return $"Audit {audit.Id}: no value for {string.Join(", ", result.Missing)}.";
        var named = new Dictionary<string, RuleValue>(values, StringComparer.Ordinal) { ["Audit"] = RuleValue.OfText(audit.Id) };
        if (audit.IsFormula)
        {
            named["Check"] = RuleValue.OfText(audit.Check!);
            return RuleTemplate.Render(audit.OnFail.Reason ?? "Audit {Audit} failed: {Check} is not true.", named, MaximumReasonLength);
        }

        named["Elements"] = RuleValue.OfText(string.Join(", ", audit.Elements ?? []));
        named["Failed"] = RuleValue.OfText(string.Join(", ", result.Mismatched));
        named["Expected"] = RuleValue.OfText(audit.Expected ?? string.Empty);
        return RuleTemplate.Render(audit.OnFail.Reason ?? "Audit {Audit} failed: {Failed} must be {Expected}.", named, MaximumReasonLength);
    }

    /// <summary>The alarm intents of a run: those the deciding rule or failed audits asked for, and a clear for each listed alarm not being raised.</summary>
    private static List<RulesAlarmIntent> Intents(RulesDefinition definition, IReadOnlyCollection<RulesAlarmIntent> requested)
    {
        var intents = requested.DistinctBy(item => (item.Id, item.Action)).ToList();
        foreach (var id in definition.ClearAlarms ?? [])
            if (!intents.Any(item => item.Id == id))
                intents.Add(new(id, RulesAlarm.ClearAction, "clearAlarms"));
        return intents;
    }

    /// <summary>The state a run leaves: what was declared and kept from the last completed run, changed by what this run set, plus the day each guarded rule last decided.</summary>
    private static Dictionary<string, string> Carry(RulesDefinition definition, IReadOnlyDictionary<string, string> previous,
        IReadOnlyDictionary<string, string> updates)
    {
        var state = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var key in (definition.State ?? []).Select(item => item.Name)
                     .Concat(definition.Rules.Where(rule => rule.OncePer is not null).Select(rule => OncePerPrefix + rule.Id)))
            if (previous.TryGetValue(key, out var kept)) state[key] = kept;
        foreach (var update in updates) state[update.Key] = update.Value;
        return state;
    }

    private static RuleValue ParseState(RulesStateItem item, string stored) => item.Kind switch
    {
        RulesStateItem.NumberKind when decimal.TryParse(stored, NumberStyles.Number, CultureInfo.InvariantCulture, out var number) => RuleValue.OfNumber(number),
        RulesStateItem.BoolKind when stored is "true" or "false" => RuleValue.OfBoolean(stored == "true"),
        RulesStateItem.TextKind when stored.Length <= MaximumStateValueLength => RuleValue.OfText(stored),
        _ => throw new RuleExpressionException("RULES_STATE_INVALID", $"The stored value of '{item.Name}' is not a valid {item.Kind}, so the run cannot trust it.")
    };

    private static string FormatState(RuleValue value) => value.Kind == RuleValueKind.Text && value.Text.Length > MaximumStateValueLength
        ? throw new RuleExpressionException("RULES_STATE_INVALID", "A state value is at most 256 characters.")
        : value.ToString();

    private static Dictionary<string, RuleValue> SettingValues(RulesDefinition definition,
        IReadOnlyDictionary<string, RuleValue> settings, List<RulesTraceStep>? trace)
    {
        var values = new Dictionary<string, RuleValue>(StringComparer.Ordinal);
        foreach (var parameter in definition.Parameters)
        {
            if (parameter.Optional && !settings.ContainsKey(parameter.Id)) continue;
            var value = parameter.EffectiveKind switch
            {
                RulesParameter.BoolKind => BoolSetting(parameter, settings),
                RulesParameter.EnumKind => EnumSetting(parameter, settings),
                _ => NumberSetting(parameter, settings)
            };
            values[parameter.Id] = value;
            trace?.Add(new("setting", parameter.Id, value.ToString()));
        }
        return values;
    }

    private static RuleValue NumberSetting(RulesParameter parameter, IReadOnlyDictionary<string, RuleValue> settings)
    {
        var value = parameter.Default ?? 0m;
        if (settings.TryGetValue(parameter.Id, out var chosen))
            value = chosen.Kind == RuleValueKind.Number ? chosen.Number : throw OutOfRange(parameter);
        if ((parameter.Minimum is { } min && value < min) || (parameter.Maximum is { } max && value > max))
            throw OutOfRange(parameter);
        return RuleValue.OfNumber(value);
    }

    private static RuleValue BoolSetting(RulesParameter parameter, IReadOnlyDictionary<string, RuleValue> settings)
    {
        if (!settings.TryGetValue(parameter.Id, out var chosen)) return RuleValue.OfBoolean(parameter.Default is not (null or 0m));
        return chosen.Kind switch
        {
            RuleValueKind.Boolean => chosen,
            RuleValueKind.Number when chosen.Number is 0m or 1m => RuleValue.OfBoolean(chosen.Number == 1m),
            _ => throw OutOfRange(parameter)
        };
    }

    private static RuleValue EnumSetting(RulesParameter parameter, IReadOnlyDictionary<string, RuleValue> settings)
    {
        var values = parameter.Values ?? [];
        var text = settings.TryGetValue(parameter.Id, out var chosen)
            ? chosen.Kind == RuleValueKind.Text ? chosen.Text : null
            : parameter.DefaultValue ?? (values.Count > 0 ? values[0] : null);
        return text is not null && values.Contains(text, StringComparer.Ordinal) ? RuleValue.OfText(text) : throw OutOfRange(parameter);
    }

    private static RuleExpressionException OutOfRange(RulesParameter parameter) =>
        new("RULES_SETTING_OUT_OF_RANGE", $"'{parameter.Id}' is outside its allowed range.");

    /// <summary>The proposal, or nothing when the setpoint already holds the value the rule would suggest.</summary>
    private static RulesProposal? Propose(RulesRecommendation recommend, string reason, string? reasonCode,
        Dictionary<string, RuleValue> values, List<RulesTraceStep> trace)
    {
        var resolved = Resolve(recommend, values, trace);
        return resolved.Changed
            ? new(recommend.Setpoint, resolved.Requested, resolved.Value, recommend.Unit, resolved.Limited, reason,
                string.IsNullOrWhiteSpace(recommend.Command) ? null : recommend.Command.Trim(), reasonCode)
            : null;
    }

    private sealed record ResolvedValue(decimal Requested, decimal Value, bool Limited, bool Changed);

    private sealed record GroupDecision(RulesGroupResult? Result, RulesInvariant? Failed, string? HoldReason);

    /// <summary>
    /// Works out every member of a group and checks the invariants on the values that would result, so the group is proposed
    /// whole or held whole. A member that stays as it is keeps its current value in those checks. When no member changes
    /// there is nothing to propose and no invariant is checked. Any failure while working a member fails the run, never a partial group.
    /// </summary>
    private static GroupDecision DecideGroup(RulesRule rule, RulesActionGroup group, Dictionary<string, RuleValue> values,
        List<RulesTraceStep> trace)
    {
        var members = new List<RulesGroupMember>(group.Members.Count);
        var proposed = new Dictionary<string, RuleValue>(values, StringComparer.Ordinal);
        foreach (var member in group.Members)
        {
            var setpoint = member.Setpoint.Trim();
            var previous = Named(values, member.CurrentValue!);
            var resolved = Resolve(member, values, trace);
            var value = resolved.Changed ? resolved.Value : previous;
            proposed[setpoint] = RuleValue.OfNumber(value);
            members.Add(new(setpoint, resolved.Requested, value, previous, member.Unit, resolved.Limited, resolved.Changed,
                string.IsNullOrWhiteSpace(member.Command) ? null : member.Command.Trim()));
        }

        if (!members.Any(member => member.Changed))
        {
            trace.Add(new("group", rule.Id, "every setpoint already holds its value, so no change is proposed"));
            return new(null, null, null);
        }

        RulesInvariant? failed = null;
        foreach (var invariant in group.Invariants ?? [])
        {
            var holds = RuleEvaluator.Evaluate(RuleExpressionParser.Parse(invariant.Expression), proposed).Boolean;
            trace.Add(new("invariant", invariant.Id, holds ? "holds" : "violated"));
            if (!holds) failed ??= invariant;
        }

        if (failed is not null)
        {
            trace.Add(new("group", rule.Id, "held, " + failed.Id + " is not met"));
            return new(new(rule.Id, RulesGroupResult.HeldStatus, members, [], failed.Id), failed,
                RuleTemplate.Render(failed.Reason, proposed, MaximumReasonLength));
        }

        trace.Add(new("group", rule.Id, "proposed " + members.Count(member => member.Changed) + " of " + members.Count + " setpoints together"));
        var rollback = members.Where(member => member.Changed).Reverse()
            .Select(member => new RulesRollbackStep(member.Setpoint, member.PreviousValue, member.Unit)).ToArray();
        return new(new(rule.Id, RulesGroupResult.ProposedStatus, members, rollback, null), null, null);
    }

    private static ResolvedValue Resolve(RulesRecommendation recommend, Dictionary<string, RuleValue> values, List<RulesTraceStep> trace)
    {
        try
        {
            return ResolveWithinLimits(recommend, values, trace);
        }
        catch (OverflowException)
        {
            // Limit and increment arithmetic on author values can leave the decimal range, like any expression.
            throw RuleEvaluator.Overflow();
        }
    }

    private static ResolvedValue ResolveWithinLimits(RulesRecommendation recommend, Dictionary<string, RuleValue> values, List<RulesTraceStep> trace)
    {
        var requested = RuleEvaluator.Evaluate(RuleExpressionParser.Parse(recommend.ValueExpression), values).Number;
        var value = requested;
        var maximumChange = Limit(recommend.MaximumChangeFrom, recommend.MaximumChange, values);
        if (!string.IsNullOrWhiteSpace(recommend.CurrentValue) && maximumChange is { } change)
        {
            if (change <= 0)
                throw new RuleExpressionException("RULES_LIMIT_INVALID", "The largest change must be above zero.");
            var current = Named(values, recommend.CurrentValue);
            value = Math.Min(Math.Max(value, current - change), current + change);
        }

        var minimum = Limit(recommend.MinimumFrom, recommend.Minimum, values);
        var maximum = Limit(recommend.MaximumFrom, recommend.Maximum, values);
        if (minimum is { } min && maximum is { } top && min > top)
            throw new RuleExpressionException("RULES_LIMIT_INVALID", "The minimum limit is above the maximum limit.");
        if (minimum is { } low) value = Math.Max(value, low);
        if (maximum is { } max) value = Math.Min(value, max);
        if (recommend.Increment is { } increment)
        {
            value = Math.Round(value / increment, MidpointRounding.AwayFromZero) * increment;
            // Rounding must not carry the value back outside the limits.
            if (minimum is { } floor && value < floor) value = Math.Ceiling(floor / increment) * increment;
            if (maximum is { } ceiling && value > ceiling) value = Math.Floor(ceiling / increment) * increment;
        }

        // The largest change is a safety limit: a minimum or maximum that sits outside it must not push the value past it.
        if (!string.IsNullOrWhiteSpace(recommend.CurrentValue) && maximumChange is { } step &&
            Math.Abs(value - Named(values, recommend.CurrentValue)) > step)
        {
            trace.Add(new("setpoint", recommend.Setpoint, "the limits and the largest change cannot both hold, so no change is proposed"));
            return new(requested, value, value != requested, false);
        }
        var limited = value != requested;
        trace.Add(new("limit", recommend.Setpoint, limited ? "held to the limits" : "within the limits"));
        if (recommend.Deadband is { } deadband && Math.Abs(value - Named(values, recommend.CurrentValue!)) < deadband)
        {
            trace.Add(new("setpoint", recommend.Setpoint, "within the deadband of " + deadband.ToString(CultureInfo.InvariantCulture) + ", no change proposed"));
            return new(requested, value, limited, false);
        }

        if (!string.IsNullOrWhiteSpace(recommend.CurrentValue) && Named(values, recommend.CurrentValue) == value)
        {
            trace.Add(new("setpoint", recommend.Setpoint, "already at " + value.ToString(CultureInfo.InvariantCulture) + ", no change proposed"));
            return new(requested, value, limited, false);
        }

        return new(requested, value, limited, true);
    }

    private static decimal? Limit(string? name, decimal? fixedValue, Dictionary<string, RuleValue> values) =>
        string.IsNullOrWhiteSpace(name) ? fixedValue : Named(values, name);

    // A name the module declares but the run did not supply is a coded failure, not an unhandled KeyNotFoundException.
    private static decimal Named(Dictionary<string, RuleValue> values, string name) =>
        values.TryGetValue(name, out var value)
            ? value.Number
            : throw new RuleExpressionException("RULES_VALUE_MISSING", $"'{name}' has no value in this run.");

    private static RuleValueKind? Check(string expression, RuleScope scope, string path,
        List<RulesIssue> issues)
    {
        try
        {
            return RuleEvaluator.Check(RuleExpressionParser.Parse(expression), scope);
        }
        catch (RuleExpressionException ex)
        {
            issues.Add(ex.Position < 0
                ? new(ex.Code, path, ex.Message)
                : new(ex.Code, path, ex.Message, ex.Position, RuleExpressionParser.TokenEnd(expression, ex.Position)));
            return null;
        }
    }

    private static bool Declare(Dictionary<string, RuleValueKind> kinds, string id, string path, List<RulesIssue> issues,
        RuleValueKind kind = RuleValueKind.Number)
    {
        if (!IsIdentifier(id) || kinds.ContainsKey(id) ||
            RuleEvaluator.FunctionNames.Contains(id, StringComparer.OrdinalIgnoreCase) ||
            RulesSyntax.IsKeyword(id))
        {
            issues.Add(new("RULES_ID_INVALID", path,
                "A name is letters, digits and underscores, starts with a letter, and is used once."));
            return false;
        }

        kinds[id] = kind;
        return true;
    }

    private static bool IsIdentifier(string? value) => RulesSyntax.IsIdentifier(value);

    private static bool IsAlarmId(string? value) => RulesSyntax.IsAlarmId(value);

    private static bool IsOutcomeCode(string? value) => RulesSyntax.IsOutcomeCode(value);
}
