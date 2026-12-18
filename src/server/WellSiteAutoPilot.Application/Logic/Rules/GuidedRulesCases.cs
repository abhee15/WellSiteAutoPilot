using System.Text.Json;
using System.Text.Json.Serialization;
using WellSiteAutoPilot.Failures;
using WellSiteAutoPilot.ModuleSdk.Rules;

namespace WellSiteAutoPilot.Application.Logic.Rules;

/// <summary>
/// A scenario the author runs before submitting: input values, optional setting values, and what should happen. Enum inputs
/// and enum settings are given in the text dictionaries; an optional input left out has no value in that scenario.
/// PreviousState is what the last completed run left, by state name, for previous() and hasPrevious(). A scenario may also
/// assert the action group (ExpectedGroupStatus is proposed, held or NONE; ExpectedGroup the changed setpoints and their values)
/// and the state the run leaves (ExpectedState, by name). It may also assert calculated values (ExpectedCalculations, by
/// calculation id), the yes or no calculations (ExpectedConditions, by calculation id), the reason code (ExpectedReasonCode,
/// NONE for none) and the alarms the run asks for (ExpectedAlarms, by alarm id: set, clear, or none for no intent at all). In a module that makes several decisions, ExpectedDecisions says what
/// each decision should do (by decision id); there the expected outcome is the run's own (DECISIONS_EVALUATED, or the audit
/// or history code that stopped it), ExpectedGroup is every setpoint the decisions change together, and the group status is
/// asserted per decision. An expectation left out is not checked.
/// </summary>
public sealed record RulesCase(
    string Name,
    IReadOnlyDictionary<string, decimal> Values,
    IReadOnlyDictionary<string, decimal> Settings,
    string? ExpectedOutcome,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyDictionary<string, string>? TextValues = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyDictionary<string, string>? TextSettings = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyDictionary<string, string>? PreviousState = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? ExpectedGroupStatus = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyDictionary<string, decimal>? ExpectedGroup = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyDictionary<string, string>? ExpectedState = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyDictionary<string, decimal>? ExpectedCalculations = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? ExpectedReasonCode = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyDictionary<string, string>? ExpectedAlarms = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyDictionary<string, RulesDecisionExpectation>? ExpectedDecisions = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyDictionary<string, bool>? ExpectedConditions = null);

/// <summary>
/// What a scenario expects of one decision of a module that makes several: its outcome (NONE when none of its rules
/// decided), its reason code (NONE for none) and its action group status (proposed, held or NONE). A part left out is not checked.
/// </summary>
public sealed record RulesDecisionExpectation(
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Outcome = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? ReasonCode = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? GroupStatus = null);

/// <summary>What one decision did in a scenario's run, kept as review evidence.</summary>
public sealed record RulesCaseDecision(string DecisionId, string OutcomeCode, string? RuleId,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? ReasonCode = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? GroupStatus = null);

/// <summary>
/// What one scenario did when it ran, kept as review evidence: its expectations beside the outcome, reason code, calculated
/// values, yes or no calculations, alarm intents and, in a module that makes several decisions, what each decision did.
/// </summary>
public sealed record RulesCaseEvidence(
    string Name,
    IReadOnlyDictionary<string, decimal> Values,
    IReadOnlyDictionary<string, decimal> Settings,
    string? ExpectedOutcome,
    string OutcomeCode,
    string? RuleId,
    RulesProposal? Proposal,
    IReadOnlyDictionary<string, decimal> Calculations,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyDictionary<string, string>? TextValues = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyDictionary<string, string>? TextSettings = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyDictionary<string, string>? PreviousState = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? ExpectedGroupStatus = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyDictionary<string, decimal>? ExpectedGroup = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyDictionary<string, string>? ExpectedState = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyDictionary<string, decimal>? ExpectedCalculations = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? ExpectedReasonCode = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyDictionary<string, string>? ExpectedAlarms = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? ReasonCode = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<RulesCaseAlarm>? Alarms = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyDictionary<string, RulesDecisionExpectation>? ExpectedDecisions = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<RulesCaseDecision>? Decisions = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyDictionary<string, bool>? ExpectedConditions = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyDictionary<string, bool>? Conditions = null);

/// <summary>An alarm intent a scenario's run produced: the alarm id and set or clear.</summary>
public sealed record RulesCaseAlarm(string Id, string Action);

/// <summary>
/// One scenario checked without submitting: the run when it could be made, and the first expectation that failed. A scenario
/// whose values cannot be run has no run and fails with the reason.
/// </summary>
public sealed record RulesCaseCheck(RulesCase Case, RulesRunResult? Run, string? FailureCode, string? Failure)
{
    public bool Passed => FailureCode is null;
}

public static class GuidedRulesCases
{
    public const int Maximum = 50;
    public const string NoOutcome = "NONE";
    public const string ValuesInvalid = "GUIDED_RULES_VALUES_INVALID";
    public const string CasesInvalid = "GUIDED_RULES_CASES_INVALID";
    public const string ExpectationFailed = "GUIDED_RULES_EXPECTATION_FAILED";
    /// <summary>An expected alarm the run must not ask for at all, neither set nor clear.</summary>
    public const string NoAlarm = "none";
    public const int MaximumReasonCodeLength = 64;

    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);

    /// <summary>Scenarios and previews run as the first run of a day for the asset: a fixed time and no state left by an earlier run.</summary>
    public static RulesRunContext ScenarioContext { get; } = new(new DateTimeOffset(2000, 1, 1, 0, 0, 0, TimeSpan.Zero));
    /// <summary>
    /// The typed input values of one scenario. Each required input needs a value, an optional one may be left out, and
    /// nothing else may be given; an enum input is one of its values.
    /// </summary>
    public static Dictionary<string, RuleValue> InputValues(IReadOnlyCollection<RulesInput> inputs,
        IReadOnlyDictionary<string, decimal> numbers, IReadOnlyDictionary<string, string>? text)
    {
        var values = new Dictionary<string, RuleValue>(StringComparer.Ordinal);
        foreach (var input in inputs)
        {
            var isEnum = input.Kind == RulesInput.EnumKind;
            string? chosen = null;
            var given = isEnum ? text?.TryGetValue(input.Name, out chosen) == true : numbers.ContainsKey(input.Name);
            if (!given)
            {
                if (input.Required) throw new RuleExpressionException(ValuesInvalid, $"'{input.Name}' needs a value.");
                continue;
            }

            if (isEnum && !(input.Values ?? []).Contains(chosen!, StringComparer.Ordinal))
                throw new RuleExpressionException(ValuesInvalid, $"'{chosen}' is not one of the values of '{input.Name}'.");
            values[input.Name] = isEnum ? RuleValue.OfText(chosen!) : RuleValue.OfNumber(numbers[input.Name]);
        }

        var known = inputs.Select(input => input.Name).ToHashSet(StringComparer.Ordinal);
        if (numbers.Keys.Concat(text?.Keys ?? []).Any(name => !known.Contains(name)) ||
            inputs.Any(input => input.Kind == RulesInput.EnumKind ? numbers.ContainsKey(input.Name) : text?.ContainsKey(input.Name) == true))
            throw new RuleExpressionException(ValuesInvalid, "Give a value for each input of the module, and no others.");
        return values;
    }

    /// <summary>The typed settings of one scenario: numbers, bools as 0 or 1, and enum text.</summary>
    public static Dictionary<string, RuleValue> SettingValues(IReadOnlyDictionary<string, decimal> numbers,
        IReadOnlyDictionary<string, string>? text)
    {
        var values = numbers.ToDictionary(item => item.Key, item => RuleValue.OfNumber(item.Value), StringComparer.Ordinal);
        foreach (var item in text ?? new Dictionary<string, string>()) values[item.Key] = RuleValue.OfText(item.Value);
        return values;
    }

    /// <summary>
    /// Runs every scenario. An expectation the author wrote must hold: a submission whose own checks fail is never sent
    /// for review. Returns the evidence a reviewer reads.
    /// </summary>
    public static IReadOnlyList<RulesCaseEvidence> Run(RulesDefinition definition, IReadOnlyCollection<string> inputNames,
        IReadOnlyList<RulesCase> cases) =>
        Run(definition, inputNames.Select(name => new RulesInput(name, null)).ToArray(), cases);

    public static IReadOnlyList<RulesCaseEvidence> Run(RulesDefinition definition, IReadOnlyCollection<RulesInput> inputs,
        IReadOnlyList<RulesCase> cases)
    {
        var checks = Check(definition, inputs, cases);
        if (checks.FirstOrDefault(check => !check.Passed) is { } failed)
            throw Invalid(failed.FailureCode!, failed.Failure!);
        return checks.Select(check => Evidence(check.Case, check.Run!)).ToArray();
    }

    /// <summary>
    /// Runs every scenario and reports each one, passed or not, without stopping at the first failure: what the author's
    /// Run all shows. A list that is not a set of named scenarios is refused as a whole.
    /// </summary>
    public static IReadOnlyList<RulesCaseCheck> Check(RulesDefinition definition, IReadOnlyCollection<RulesInput> inputs,
        IReadOnlyList<RulesCase> cases)
    {
        ArgumentNullException.ThrowIfNull(definition);
        ArgumentNullException.ThrowIfNull(inputs);
        ArgumentNullException.ThrowIfNull(cases);
        if (cases.Count is < 1 or > Maximum)
            throw Invalid(CasesInvalid, "Provide between one and fifty scenarios.");
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (cases.Any(item => item is null || string.IsNullOrWhiteSpace(item.Name) || item.Name.Trim().Length > 60 || !names.Add(item.Name.Trim())))
            throw Invalid(CasesInvalid, "Each scenario needs its own name of up to 60 characters.");
        return cases.Select(item => CheckOne(definition, inputs, item)).ToArray();
    }

    private static RulesCaseCheck CheckOne(RulesDefinition definition, IReadOnlyCollection<RulesInput> inputs, RulesCase item)
    {
        var name = item.Name.Trim();
        if (ExpectationProblem(definition, item) is { } problem)
            return new(item, null, CasesInvalid, "Scenario '" + name + "': " + problem);
        RulesRunResult run;
        try
        {
            run = RulesEngine.Run(definition, InputValues(inputs, item.Values, item.TextValues),
                SettingValues(item.Settings, item.TextSettings), ContextOf(definition, item));
        }
        catch (RuleExpressionException ex)
        {
            return new(item, null, ex.Code == ValuesInvalid ? CasesInvalid : ex.Code, "Scenario '" + name + "': " + ex.Message);
        }

        var expected = item.ExpectedOutcome;
        var actual = run.OutcomeCode == RulesDefinition.NoMatchOutcome ? NoOutcome : run.OutcomeCode;
        if (!string.IsNullOrWhiteSpace(expected) && !string.Equals(expected, actual, StringComparison.Ordinal))
            return new(item, run, ExpectationFailed, "Scenario '" + name + "' expected " + expected + " but produced " + actual + ".");
        var mismatch = DecisionMismatch(item, run) ?? GroupMismatch(item, run) ?? StateMismatch(item, run) ??
            ReasonCodeMismatch(item, run) ?? CalculationMismatch(item, run) ?? ConditionMismatch(item, run) ?? AlarmMismatch(item, run);
        return mismatch is null ? new(item, run, null, null) : new(item, run, ExpectationFailed, "Scenario '" + name + "' " + mismatch);
    }

    private static RulesCaseEvidence Evidence(RulesCase item, RulesRunResult run) =>
        new(item.Name.Trim(), item.Values, item.Settings, string.IsNullOrWhiteSpace(item.ExpectedOutcome) ? null : item.ExpectedOutcome,
            run.OutcomeCode, run.RuleId, run.Proposal, run.Calculations, item.TextValues, item.TextSettings,
            item.PreviousState, item.ExpectedGroupStatus, item.ExpectedGroup, item.ExpectedState,
            item.ExpectedCalculations, item.ExpectedReasonCode, item.ExpectedAlarms, run.ReasonCode,
            (run.AlarmIntents ?? []).Count == 0 ? null : run.AlarmIntents!.Select(alarm => new RulesCaseAlarm(alarm.Id, alarm.Action)).ToArray(),
            item.ExpectedDecisions,
            run.Decisions?.Select(decision => new RulesCaseDecision(decision.DecisionId, decision.OutcomeCode, decision.RuleId,
                decision.ReasonCode, decision.Group?.Status)).ToArray(),
            item.ExpectedConditions, run.Conditions is { Count: > 0 } conditions ? conditions : null);

    /// <summary>
    /// An expectation that can never be checked is the author's mistake, not a failing run: a calculation, or an alarm, the
    /// module does not have, a number expected of a yes or no calculation or the other way round, an alarm action other than set, clear or none, or a reason code that is not a code. In a module
    /// that makes several decisions, a decision it does not have, or one group status for the whole run, is the same mistake.
    /// </summary>
    private static string? ExpectationProblem(RulesDefinition definition, RulesCase item)
    {
        if (DecisionExpectationProblem(definition, item) is { } decisionProblem) return decisionProblem;
        var calculations = definition.Calculations.Where(calculation => !calculation.IsCondition)
            .Select(calculation => calculation.Id).ToHashSet(StringComparer.Ordinal);
        var conditions = definition.Calculations.Where(calculation => calculation.IsCondition)
            .Select(calculation => calculation.Id).ToHashSet(StringComparer.Ordinal);
        if (item.ExpectedCalculations?.Keys.FirstOrDefault(id => !calculations.Contains(id)) is { } unknownCalculation)
            return conditions.Contains(unknownCalculation)
                ? "'" + unknownCalculation + "' is a yes or no calculation; expect it to be true or false."
                : "'" + unknownCalculation + "' is not a calculation of this module.";
        if (item.ExpectedConditions?.Keys.FirstOrDefault(id => !conditions.Contains(id)) is { } unknownCondition)
            return calculations.Contains(unknownCondition)
                ? "'" + unknownCondition + "' is a number calculation; expect its value."
                : "'" + unknownCondition + "' is not a yes or no calculation of this module.";
        if (item.ExpectedReasonCode is { } code && !IsCode(code))
            return "the expected reason code must be a code of up to " + MaximumReasonCodeLength + " characters, or NONE.";
        if (item.ExpectedAlarms is not { } alarms) return null;
        var known = AlarmIds(definition);
        if (alarms.Keys.FirstOrDefault(id => !known.Contains(id)) is { } unknownAlarm)
            return "'" + unknownAlarm + "' is not an alarm this module raises or clears.";
        return alarms.FirstOrDefault(pair => pair.Value is not (RulesAlarm.SetAction or RulesAlarm.ClearAction or NoAlarm)) is { Key: { } badAlarm }
            ? "expect alarm '" + badAlarm + "' to be set, clear or none."
            : null;
    }

    private static string? DecisionExpectationProblem(RulesDefinition definition, RulesCase item)
    {
        if (!definition.HasDecisions)
            return item.ExpectedDecisions is null ? null : "this module makes one decision; expect its outcome instead.";
        if (item.ExpectedGroupStatus is not null)
            return "this module makes several decisions; expect the group status of each decision instead.";
        if (item.ExpectedDecisions is not { } expected) return null;
        var decisions = definition.Decisions!.Select(decision => decision.Id).ToHashSet(StringComparer.Ordinal);
        if (expected.Keys.FirstOrDefault(id => !decisions.Contains(id)) is { } unknown)
            return "'" + unknown + "' is not a decision of this module.";
        foreach (var (id, wanted) in expected)
        {
            if (wanted is null) return "say what decision '" + id + "' should do.";
            if (wanted.Outcome is { } outcome && !IsCode(outcome))
                return "the expected outcome of decision '" + id + "' must be a code of up to " + MaximumReasonCodeLength + " characters, or NONE.";
            if (wanted.ReasonCode is { } code && !IsCode(code))
                return "the expected reason code of decision '" + id + "' must be a code of up to " + MaximumReasonCodeLength + " characters, or NONE.";
            if (wanted.GroupStatus is { } status && status is not (RulesGroupResult.ProposedStatus or RulesGroupResult.HeldStatus or NoOutcome))
                return "expect the group of decision '" + id + "' to be proposed, held or NONE.";
        }

        return null;
    }

    private static bool IsCode(string code) => code.Length is > 0 and <= MaximumReasonCodeLength && code.Trim() == code;

    /// <summary>Every alarm id the module can ask for: from its rules, its audits and the alarms every run clears.</summary>
    public static IReadOnlySet<string> AlarmIds(RulesDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        return definition.Rules.Select(rule => rule.Alarm?.Id)
            .Concat((definition.Audits ?? []).Select(audit => audit.OnFail.Alarm?.Id))
            .Concat(definition.ClearAlarms ?? [])
            .OfType<string>().ToHashSet(StringComparer.Ordinal);
    }

    /// <summary>The context a scenario runs in: the first run of a day, or the run after the one that left PreviousState.</summary>
    public static RulesRunContext ContextOf(RulesDefinition definition, RulesCase scenario) =>
        ContextOf(definition, scenario.PreviousState);

    /// <summary>
    /// The context a saved scenario or a rules preview runs in, so both read a previous run the same way. Each name must be
    /// a declared state item or a once-per guard of the module, and each value present; the run itself checks its kind.
    /// </summary>
    public static RulesRunContext ContextOf(RulesDefinition definition, IReadOnlyDictionary<string, string>? previousState)
    {
        ArgumentNullException.ThrowIfNull(definition);
        if (previousState is not { } previous) return ScenarioContext;
        var known = (definition.State ?? []).Select(item => item.Name)
            .Concat(definition.Rules.Where(rule => rule.OncePer is not null).Select(rule => RulesEngine.OncePerPrefix + rule.Id))
            .ToHashSet(StringComparer.Ordinal);
        if (previous.Keys.FirstOrDefault(name => !known.Contains(name)) is { } unknown)
            throw new RuleExpressionException(ValuesInvalid, $"'{unknown}' is not a state item of this module.");
        if (previous.FirstOrDefault(pair => pair.Value is null) is { Key: { } missing })
            throw new RuleExpressionException(ValuesInvalid, $"Give a value for the state item '{missing}'.");
        return ScenarioContext with { PreviousState = previous };
    }

    private static string? GroupMismatch(RulesCase item, RulesRunResult run)
    {
        var status = run.Group?.Status ?? NoOutcome;
        if (item.ExpectedGroupStatus is { } wanted && !string.Equals(wanted, status, StringComparison.Ordinal))
            return "expected group " + wanted + " but produced " + status + ".";
        if (item.ExpectedGroup is not { } group) return null;
        // Decisions own different setpoints, so the groups they propose together change each setpoint at most once.
        var changed = (run.Decisions is { } decisions ? decisions.Select(decision => decision.Group) : [run.Group])
            .OfType<RulesGroupResult>().Where(proposed => proposed.Status == RulesGroupResult.ProposedStatus)
            .SelectMany(proposed => proposed.Members.Where(member => member.Changed))
            .ToDictionary(member => member.Setpoint, member => member.SuggestedValue);
        return changed.Count == group.Count && group.All(pair => changed.TryGetValue(pair.Key, out var value) && value == pair.Value)
            ? null
            : "expected the group to change " + Describe(group) + " but it changed " + Describe(changed) + ".";
    }

    /// <summary>
    /// Each expected decision must have been made (an audit hold or an empty history window stops the run before any is),
    /// then its outcome, reason code and group status must be the ones expected.
    /// </summary>
    private static string? DecisionMismatch(RulesCase item, RulesRunResult run)
    {
        foreach (var (id, wanted) in item.ExpectedDecisions ?? new Dictionary<string, RulesDecisionExpectation>())
        {
            if (run.Decisions?.FirstOrDefault(decision => decision.DecisionId == id) is not { } decided)
                return "expected decision " + id + " to be made but the run stopped with " + run.OutcomeCode + ".";
            var outcome = decided.OutcomeCode == RulesDefinition.NoMatchOutcome ? NoOutcome : decided.OutcomeCode;
            if (wanted.Outcome is { } expected && expected != outcome)
                return "expected decision " + id + " to produce " + expected + " but it produced " + outcome + ".";
            var reason = decided.ReasonCode ?? NoOutcome;
            if (wanted.ReasonCode is { } code && code != reason)
                return "expected decision " + id + " to give reason code " + code + " but it gave " + reason + ".";
            var status = decided.Group?.Status ?? NoOutcome;
            if (wanted.GroupStatus is { } group && group != status)
                return "expected the group of decision " + id + " to be " + group + " but it was " + status + ".";
        }

        return null;
    }

    private static string? StateMismatch(RulesCase item, RulesRunResult run)
    {
        if (item.ExpectedState is not { } wanted) return null;
        var state = run.State ?? new Dictionary<string, string>();
        foreach (var (name, value) in wanted)
            if (!state.TryGetValue(name, out var actual) || actual != value)
                return "expected state " + name + " to be " + value + " but it was " + (actual ?? "not set") + ".";
        return null;
    }

    private static string? ReasonCodeMismatch(RulesCase item, RulesRunResult run)
    {
        if (item.ExpectedReasonCode is not { } wanted) return null;
        var actual = run.ReasonCode ?? NoOutcome;
        return string.Equals(wanted, actual, StringComparison.Ordinal) ? null : "expected reason code " + wanted + " but produced " + actual + ".";
    }

    /// <summary>
    /// A calculated value matches when it agrees to twelve significant digits: an expectation saved from the page passes
    /// through a JavaScript number, which keeps about sixteen, so exact decimal equality would fail values like 2/3.
    /// </summary>
    private static string? CalculationMismatch(RulesCase item, RulesRunResult run)
    {
        foreach (var (id, wanted) in item.ExpectedCalculations ?? new Dictionary<string, decimal>())
        {
            if (!run.Calculations.TryGetValue(id, out var actual))
                return "expected " + id + " to be " + wanted + " but it was not calculated.";
            if (!SameValue(wanted, actual))
                return "expected " + id + " to be " + wanted + " but it was " + actual + ".";
        }

        return null;
    }

    private static string? ConditionMismatch(RulesCase item, RulesRunResult run)
    {
        foreach (var (id, wanted) in item.ExpectedConditions ?? new Dictionary<string, bool>())
        {
            if (run.Conditions is null || !run.Conditions.TryGetValue(id, out var actual))
                return "expected " + id + " to be " + Word(wanted) + " but it was not worked out.";
            if (actual != wanted)
                return "expected " + id + " to be " + Word(wanted) + " but it was " + Word(actual) + ".";
        }

        return null;

        static string Word(bool value) => value ? "true" : "false";
    }

    internal static bool SameValue(decimal wanted, decimal actual) =>
        Math.Abs(wanted - actual) <= 0.000_000_000_001m * Math.Max(1m, Math.Max(Math.Abs(wanted), Math.Abs(actual)));

    private static string? AlarmMismatch(RulesCase item, RulesRunResult run)
    {
        var intents = run.AlarmIntents ?? [];
        foreach (var (id, wanted) in item.ExpectedAlarms ?? new Dictionary<string, string>())
        {
            var actions = intents.Where(intent => intent.Id == id).Select(intent => intent.Action).Distinct(StringComparer.Ordinal).ToArray();
            var actual = actions.Length == 0 ? NoAlarm : string.Join(" and ", actions);
            if (actions.Length > 1 || !string.Equals(wanted, actual, StringComparison.Ordinal))
                return "expected alarm " + id + " to be " + wanted + " but it was " + actual + ".";
        }

        return null;
    }

    private static string Describe(IReadOnlyDictionary<string, decimal> values) =>
        values.Count == 0 ? "nothing" : string.Join(", ", values.Select(pair => pair.Key + " " + pair.Value));

    public static string ToJson(IReadOnlyList<RulesCaseEvidence> evidence) => JsonSerializer.Serialize(evidence, Options);

    private static WellSiteAutoPilotException Invalid(string code, string message) =>
        new(code, FailureKind.Validation, message);
}
