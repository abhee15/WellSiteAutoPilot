using System.Text.Json;
using System.Text.Json.Serialization;
using WellSiteAutoPilot.Failures;

namespace WellSiteAutoPilot.Application.Logic.Rules;

/// <summary>
/// A scenario the author runs before submitting: input values, optional setting values, and what should happen. Enum inputs
/// and enum settings are given in the text dictionaries; an optional input left out has no value in that scenario.
/// PreviousState is what the last completed run left, by state name, for previous() and hasPrevious(). A scenario may also
/// assert the action group (ExpectedGroupStatus is proposed, held or NONE; ExpectedGroup the changed setpoints and their values)
/// and the state the run leaves (ExpectedState, by name).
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
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyDictionary<string, string>? ExpectedState = null);

/// <summary>What one scenario did when it ran, kept as review evidence.</summary>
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
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyDictionary<string, string>? ExpectedState = null);

public static class GuidedRulesCases
{
    public const int Maximum = 50;
    public const string NoOutcome = "NONE";
    public const string ValuesInvalid = "GUIDED_RULES_VALUES_INVALID";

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
        ArgumentNullException.ThrowIfNull(definition);
        ArgumentNullException.ThrowIfNull(cases);
        if (cases.Count is < 1 or > Maximum)
            throw Invalid("GUIDED_RULES_CASES_INVALID", "Provide between one and fifty scenarios.");
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var evidence = new List<RulesCaseEvidence>(cases.Count);
        foreach (var item in cases)
        {
            if (item is null || string.IsNullOrWhiteSpace(item.Name) || item.Name.Trim().Length > 60 || !names.Add(item.Name.Trim()))
                throw Invalid("GUIDED_RULES_CASES_INVALID", "Each scenario needs its own name of up to 60 characters.");
            RulesRunResult run;
            try
            {
                run = RulesEngine.Run(definition, InputValues(inputs, item.Values, item.TextValues),
                    SettingValues(item.Settings, item.TextSettings), ContextOf(definition, item));
            }
            catch (RuleExpressionException ex) when (ex.Code == ValuesInvalid)
            {
                throw Invalid("GUIDED_RULES_CASES_INVALID", "Scenario '" + item.Name.Trim() + "': " + ex.Message);
            }
            catch (RuleExpressionException ex)
            {
                throw Invalid(ex.Code, "Scenario '" + item.Name.Trim() + "': " + ex.Message);
            }

            var expected = item.ExpectedOutcome;
            var actual = run.OutcomeCode == RulesDefinition.NoMatchOutcome ? NoOutcome : run.OutcomeCode;
            if (!string.IsNullOrWhiteSpace(expected) && !string.Equals(expected, actual, StringComparison.Ordinal))
                throw Invalid("GUIDED_RULES_EXPECTATION_FAILED",
                    "Scenario '" + item.Name.Trim() + "' expected " + expected + " but produced " + actual + ".");
            var mismatch = GroupMismatch(item, run) ?? StateMismatch(item, run);
            if (mismatch is not null)
                throw Invalid("GUIDED_RULES_EXPECTATION_FAILED", "Scenario '" + item.Name.Trim() + "' " + mismatch);
            evidence.Add(new(item.Name.Trim(), item.Values, item.Settings, string.IsNullOrWhiteSpace(expected) ? null : expected,
                run.OutcomeCode, run.RuleId, run.Proposal, run.Calculations, item.TextValues, item.TextSettings,
                item.PreviousState, item.ExpectedGroupStatus, item.ExpectedGroup, item.ExpectedState));
        }

        return evidence;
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
        var changed = run.Group is { Status: RulesGroupResult.ProposedStatus } proposed
            ? proposed.Members.Where(member => member.Changed).ToDictionary(member => member.Setpoint, member => member.SuggestedValue)
            : [];
        return changed.Count == group.Count && group.All(pair => changed.TryGetValue(pair.Key, out var value) && value == pair.Value)
            ? null
            : "expected the group to change " + Describe(group) + " but it changed " + Describe(changed) + ".";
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

    private static string Describe(IReadOnlyDictionary<string, decimal> values) =>
        values.Count == 0 ? "nothing" : string.Join(", ", values.Select(pair => pair.Key + " " + pair.Value));

    public static string ToJson(IReadOnlyList<RulesCaseEvidence> evidence) => JsonSerializer.Serialize(evidence, Options);

    private static WellSiteAutoPilotException Invalid(string code, string message) =>
        new(code, FailureKind.Validation, message);
}
