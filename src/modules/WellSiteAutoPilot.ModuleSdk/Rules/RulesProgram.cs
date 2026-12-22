namespace WellSiteAutoPilot.ModuleSdk.Rules;

/// <summary>
/// A formula of a rules module: its text, which messages and the trace quote, and how it is worked out from the run's named
/// values. The rules engine works the text out; a module written from rules works it out in code.
/// </summary>
public sealed class RuleFormula
{
    private readonly Func<RuleValues, RuleValue> evaluate;

    public RuleFormula(string text, Func<RuleValues, RuleValue> evaluate)
    {
        Text = text ?? throw new ArgumentNullException(nameof(text));
        this.evaluate = evaluate ?? throw new ArgumentNullException(nameof(evaluate));
    }

    public string Text { get; }

    /// <summary>A formula that works out a number.</summary>
    public static RuleFormula ForNumber(string text, Func<RuleValues, decimal> evaluate)
    {
        ArgumentNullException.ThrowIfNull(evaluate);
        return new(text, values => RuleValue.OfNumber(evaluate(values)));
    }

    /// <summary>A formula that is true or false.</summary>
    public static RuleFormula ForBool(string text, Func<RuleValues, bool> evaluate)
    {
        ArgumentNullException.ThrowIfNull(evaluate);
        return new(text, values => RuleValue.OfBoolean(evaluate(values)));
    }

    /// <summary>A formula that works out a piece of text, such as an enum value.</summary>
    public static RuleFormula ForText(string text, Func<RuleValues, string> evaluate)
    {
        ArgumentNullException.ThrowIfNull(evaluate);
        return new(text, values => RuleValue.OfText(evaluate(values)));
    }

    /// <summary>Works the formula out. A number outside the decimal range fails with the same code as the engine.</summary>
    public RuleValue Evaluate(RuleValues values)
    {
        ArgumentNullException.ThrowIfNull(values);
        try
        {
            return evaluate(values);
        }
        catch (OverflowException)
        {
            throw RuleMath.Overflow();
        }
    }
}

/// <summary>
/// A setting the module reads: a number held to its range, a yes or no, or one of a list of text values. An Optional setting
/// has no default: a run that is not given a value leaves it out.
/// </summary>
public sealed record RulesProgramSetting(
    string Id,
    string Kind = RulesProgramSetting.NumberKind,
    decimal? Default = null,
    decimal? Minimum = null,
    decimal? Maximum = null,
    IReadOnlyList<string>? Values = null,
    string? DefaultValue = null,
    bool Optional = false)
{
    public const string NumberKind = "number";
    public const string BoolKind = "bool";
    public const string EnumKind = "enum";
}

/// <summary>A value worked out from inputs, settings and earlier calculations; a condition is a yes or no one.</summary>
public sealed record RulesProgramCalculation(string Id, RuleFormula Formula, bool IsCondition = false);

/// <summary>An alarm a rule or audit asks to raise or clear.</summary>
public sealed record RulesProgramAlarm(string Id, string Action)
{
    public const string SetAction = "set";
    public const string ClearAction = "clear";
}

/// <summary>A value kept between runs of the same logic on the same asset.</summary>
public sealed record RulesProgramState(string Name, string Kind)
{
    public const string NumberKind = "number";
    public const string BoolKind = "bool";
    public const string TextKind = "text";
}

/// <summary>What happens when an audit fails: the outcome, a stable reason code, an optional templated reason and an alarm.</summary>
public sealed record RulesProgramAuditFailure(string OutcomeCode, string? ReasonCode = null, string? Reason = null,
    RulesProgramAlarm? Alarm = null);

/// <summary>
/// A check that runs before the calculations: every listed element must equal Expected, or Check must be true. A value the
/// check needs and the run does not have fails it as missing.
/// </summary>
public sealed record RulesProgramAudit(
    string Id,
    RulesProgramAuditFailure OnFail,
    IReadOnlyList<string>? Elements = null,
    string? Expected = null,
    RuleFormula? Check = null)
{
    public bool IsFormula => Check is not null;
}

/// <summary>
/// A proposal to change a setpoint: Value is worked out, then held inside the limits, each a fixed number or the name of a
/// number in the module (a named limit wins), never further from CurrentValue than MaximumChange, kept still within
/// Deadband and rounded to Increment.
/// </summary>
public sealed record RulesProgramRecommendation(
    string Setpoint,
    RuleFormula Value,
    string? Unit = null,
    string? CurrentValue = null,
    decimal? Minimum = null,
    decimal? Maximum = null,
    decimal? MaximumChange = null,
    string? MinimumFrom = null,
    string? MaximumFrom = null,
    string? MaximumChangeFrom = null,
    string? Command = null,
    decimal? Deadband = null,
    decimal? Increment = null);

/// <summary>A condition every proposed set of a group's values must meet, or the group is held with this outcome.</summary>
public sealed record RulesProgramInvariant(string Id, RuleFormula Condition, string Reason, string OutcomeCode, string? ReasonCode = null);

/// <summary>Setpoints a rule changes together, all or none.</summary>
public sealed record RulesProgramGroup(IReadOnlyList<RulesProgramRecommendation> Members,
    IReadOnlyList<RulesProgramInvariant>? Invariants = null);

/// <summary>A state item a rule sets when it decides, in the order written.</summary>
public sealed record RulesProgramStateUpdate(string Name, RuleFormula Value);

/// <summary>
/// One ordered rule: the first whose When is true decides. OncePer "day" skips a rule that already decided today.
/// Decision names the decision the rule belongs to in a module that makes several.
/// </summary>
public sealed record RulesProgramRule(
    string Id,
    RuleFormula When,
    string Reason,
    string OutcomeCode,
    string? Title = null,
    RulesProgramRecommendation? Recommend = null,
    string? ReasonCode = null,
    RulesProgramAlarm? Alarm = null,
    IReadOnlyList<RulesProgramStateUpdate>? Set = null,
    string? OncePer = null,
    RulesProgramGroup? Group = null,
    string? Decision = null);

/// <summary>One decision of a module that makes several, with an optional title for people.</summary>
public sealed record RulesProgramDecision(string Id, string? Title = null);

/// <summary>
/// The logic of a rules module, ready to run: settings, the constraints they must meet, the audits run first (all of them
/// when ReportAllAudits, otherwise up to the first that fails), the calculations, the rules, the state kept between runs,
/// the alarms every run asks to clear, the decisions when the module makes several, and the lookup tables its formulas read.
/// </summary>
public sealed record RulesProgram(
    IReadOnlyList<RulesProgramSetting> Settings,
    IReadOnlyList<RulesProgramCalculation> Calculations,
    IReadOnlyList<RulesProgramRule> Rules,
    IReadOnlyList<RuleFormula>? Constraints = null,
    IReadOnlyList<RulesProgramAudit>? Audits = null,
    bool ReportAllAudits = false,
    IReadOnlyList<RulesProgramState>? State = null,
    IReadOnlyList<string>? ClearAlarms = null,
    IReadOnlyList<RulesProgramDecision>? Decisions = null,
    IReadOnlyList<RulesProgramTable>? Tables = null)
{
    /// <summary>The lookup tables by id, as a run's formulas read them.</summary>
    public IReadOnlyDictionary<string, RulesProgramTable> TablesById() =>
        (Tables ?? []).ToDictionary(table => table.Id, StringComparer.Ordinal);

    /// <summary>The rules of one decision, in their order.</summary>
    public IEnumerable<RulesProgramRule> RulesOf(string decision) =>
        Rules.Where(rule => string.Equals(rule.Decision, decision, StringComparison.Ordinal));
}
