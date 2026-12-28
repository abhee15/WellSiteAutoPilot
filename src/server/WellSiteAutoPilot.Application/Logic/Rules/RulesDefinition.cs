using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using WellSiteAutoPilot.ModuleSdk.Rules;

namespace WellSiteAutoPilot.Application.Logic.Rules;

/// <summary>
/// A setting of the module: a number with a unit, a default, and the range an author or assigner may choose from.
/// Kind is number (the default), bool (default 0 or 1) or enum (Values lists the allowed text and DefaultValue is one of them).
/// An Optional setting has no default: a run that is not given a value leaves it out, and an expression tests it with hasValue.
/// </summary>
public sealed record RulesParameter(
    string Id,
    string? Unit,
    decimal? Default,
    decimal? Minimum,
    decimal? Maximum,
    bool Assignable,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Kind = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<string>? Values = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? DefaultValue = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool Optional = false,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Note = null)
{
    public const string NumberKind = RulesProgramSetting.NumberKind;
    public const string BoolKind = RulesProgramSetting.BoolKind;
    public const string EnumKind = RulesProgramSetting.EnumKind;

    [JsonIgnore] public string EffectiveKind => Kind ?? NumberKind;
}

/// <summary>
/// A value worked out from inputs, settings and earlier calculations. Kind is number (the default) or bool: a yes or no
/// calculation names a condition once, such as "the pump is pumped off", so several rules, invariants and state updates can
/// read it by name. A yes or no calculation has no unit.
/// </summary>
public sealed record RulesCalculation(string Id, string Expression, string? Unit,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Kind = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Note = null)
{
    public const string NumberKind = "number";
    public const string BoolKind = "bool";

    [JsonIgnore] public string EffectiveKind => Kind ?? NumberKind;

    [JsonIgnore] public bool IsCondition => EffectiveKind == BoolKind;
}

/// <summary>
/// A proposal to change a setpoint. A named Command makes it a control request the module declares and the gate can apply; without one it is advice only. The value is worked out by an expression and then held inside the limits:
/// never below Minimum, never above Maximum, and never further from the current value than MaximumChange. Each limit is either a fixed
/// number or the name of a number in the module, usually a setting, so it can be tuned per well; a named limit wins.
/// A Deadband suppresses a move smaller than it, and an Increment rounds the value to a multiple of it, so a setpoint does not chatter.
/// </summary>
public sealed record RulesRecommendation(
    string Setpoint,
    string ValueExpression,
    string? Unit,
    string? CurrentValue,
    decimal? Minimum,
    decimal? Maximum,
    decimal? MaximumChange,
    string? MinimumFrom = null,
    string? MaximumFrom = null,
    string? MaximumChangeFrom = null,
    string? Command = null,
    decimal? Deadband = null,
    decimal? Increment = null);

/// <summary>
/// One ordered rule. The first rule whose condition is true decides the outcome. The reason may name calculations,
/// inputs and settings in braces, such as {Fillage}, and the value a state item had after the last run as {previous(Name)};
/// ReasonCode is a stable code for the reason.
/// </summary>
public sealed record RulesRule(
    string Id,
    string When,
    string Reason,
    string OutcomeCode,
    string? Title,
    RulesRecommendation? Recommend = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? ReasonCode = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] RulesAlarm? Alarm = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyDictionary<string, string>? Set = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? OncePer = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] RulesActionGroup? Group = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Decision = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Note = null)
{
    /// <summary>The setpoint changes the rule proposes: the one Recommend, or every member of the Group.</summary>
    [JsonIgnore] public IReadOnlyList<RulesRecommendation> Recommendations => Group?.Members ?? (Recommend is null ? [] : [Recommend]);
}

/// <summary>
/// A condition every proposed set of values must meet: Expression is true or false over the inputs, settings, calculations and
/// the proposed value of each member, named by its setpoint. When it is false the whole group is held with the outcome, the
/// templated reason and the optional reason code of the invariant.
/// </summary>
public sealed record RulesInvariant(
    string Id,
    string Expression,
    string Reason,
    string OutcomeCode,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? ReasonCode = null);

/// <summary>
/// Setpoints a rule changes together, all or none. Each member is held inside its own limits and needs the current value,
/// which a rollback plan records. The Invariants are checked on the values that would result, including members that stay as they are.
/// </summary>
public sealed record RulesActionGroup(
    IReadOnlyList<RulesRecommendation> Members,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<RulesInvariant>? Invariants = null)
{
    public const int MinimumMembers = 2;
    public const int MaximumMembers = 8;
}

/// <summary>
/// One decision of a module that makes several (entry point <see cref="RulesDefinition.DecisionsEntryPoint"/>): a name its
/// rules point to and an optional title for people. Each decision has its own ordered rules, first match wins among them,
/// and its own outcome; inputs, settings, audits, calculations and state are shared by all of them.
/// </summary>
public sealed record RulesDecision(
    string Id,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Title = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Note = null);

/// <summary>
/// An alarm a rule or audit asks to raise or clear. It is only an intent shown with the run; nothing is written to the alarm system.
/// </summary>
public sealed record RulesAlarm(string Id, string Action)
{
    public const string SetAction = RulesProgramAlarm.SetAction;
    public const string ClearAction = RulesProgramAlarm.ClearAction;
}

/// <summary>A value the module keeps between runs of the same logic on the same asset. Kind is number, bool or text.</summary>
public sealed record RulesStateItem(string Name, string Kind,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Note = null)
{
    public const string NumberKind = RulesProgramState.NumberKind;
    public const string BoolKind = RulesProgramState.BoolKind;
    public const string TextKind = RulesProgramState.TextKind;
}

/// <summary>What happens when an audit fails: the outcome that holds the run, a stable reason code, an optional templated reason and an alarm to raise.</summary>
public sealed record RulesAuditFailure(
    string OutcomeCode,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? ReasonCode = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Reason = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] RulesAlarm? Alarm = null);

/// <summary>
/// A check that runs before the rules, written in one of two ways. Elements and Expected: every listed input must equal
/// Expected (a number, or one of the values of an enum input); Mode is "all", the only one today. Check: one yes or no
/// formula over the inputs, settings and previous run state that must be true, such as "Fill >= 0 and Fill <= 100",
/// "Casing > Tubing" or "hasValue(Pressure)". Checks run before the calculations, so a formula reads no calculation.
/// An input with no value fails the check with its own code: a listed input, or one the formula reads without testing
/// hasValue first. The JSON keeps the order id, elements, expected, onFail, mode, check.
/// </summary>
public sealed record RulesAudit(
    [property: JsonPropertyOrder(-2)] string Id,
    RulesAuditFailure OnFail,
    [property: JsonPropertyOrder(-1), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<string>? Elements = null,
    [property: JsonPropertyOrder(-1), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Expected = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Mode = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Check = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Note = null)
{
    public const string AllMode = "all";

    /// <summary>True when the check is a yes or no formula rather than a list of inputs that must equal a value.</summary>
    [JsonIgnore] public bool IsFormula => Check is not null;
}

/// <summary>
/// A column of a lookup table: a name, unique in its table and read only inside lookup, and an optional unit. The key column
/// is a number (the default) or text; the value columns are numbers.
/// </summary>
public sealed record RulesTableColumn(
    string Id,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Unit = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Kind = null)
{
    public const string NumberKind = "number";
    public const string TextKind = "text";

    [JsonIgnore] public string EffectiveKind => Kind ?? NumberKind;
}

/// <summary>
/// One row of a lookup table: its key, Key for a number key or KeyText for a text key, and one number for each value column,
/// in the columns' order.
/// </summary>
public sealed record RulesTableRow(
    IReadOnlyList<decimal> Values,
    [property: JsonPropertyOrder(-1), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] decimal? Key = null,
    [property: JsonPropertyOrder(-1), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? KeyText = null);

/// <summary>
/// A lookup table the formulas read with lookup(Table, Column, key) and inTable(Table, key): engineering data that belongs to
/// the logic, such as a pumping unit's speed table, the same for every asset the module runs on and reviewed with it.
/// Match says how a key finds a row: "exact" (the default) the row with that key, "below" the last row whose key is at or
/// below it, "interpolate" the straight line between the rows on either side. Number keys rise strictly from row to row,
/// text keys are unique, and "below" and "interpolate" need number keys. The JSON keeps the order id, keyColumn, columns,
/// match, rows, note.
/// </summary>
public sealed record RulesTable(
    string Id,
    RulesTableColumn KeyColumn,
    IReadOnlyList<RulesTableColumn> Columns,
    [property: JsonPropertyOrder(1)] IReadOnlyList<RulesTableRow> Rows,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Match = null,
    [property: JsonPropertyOrder(2), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Note = null)
{
    public const string ExactMatch = RulesProgramTable.ExactMatch;
    public const string BelowMatch = RulesProgramTable.BelowMatch;
    public const string InterpolateMatch = RulesProgramTable.InterpolateMatch;
    public const int MaximumColumns = 8;
    public const int MaximumRows = 128;

    [JsonIgnore] public string EffectiveMatch => Match ?? ExactMatch;

    [JsonIgnore] public bool HasTextKeys => KeyColumn.EffectiveKind == RulesTableColumn.TextKind;
}

/// <summary>
/// The whole logic of a rules module: settings, calculations and ordered rules. Inputs are not listed here; they
/// come from the module's declared data requirements. Constraints are true or false expressions over the settings
/// that every set of settings must satisfy. Audits run before the rules: AuditMode "first" (the default) stops at the
/// first failed audit and "all" checks every audit and reports each failure. State names the values kept between runs,
/// and ClearAlarms the alarms every run asks to clear. Decisions, when listed, split the rules into up to eight decisions
/// that each reach their own outcome in the same run; every rule then names its decision. Without them the module makes
/// one decision, exactly as before.
/// Every setting, calculation, rule, audit, state item and decision may carry a Note, and InputNotes holds one per input
/// by name: plain text that says why the step is there, for the people who write and review the module. A run never reads
/// a note, and the package a module runs from leaves them out (<see cref="WithoutNotes"/>). Tables holds the lookup tables the
/// formulas read.
/// </summary>
public sealed partial record RulesDefinition(
    IReadOnlyList<RulesParameter> Parameters,
    IReadOnlyList<RulesCalculation> Calculations,
    IReadOnlyList<RulesRule> Rules,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<string>? Constraints = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<RulesAudit>? Audits = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? AuditMode = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<RulesStateItem>? State = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<string>? ClearAlarms = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<RulesDecision>? Decisions = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyDictionary<string, string>? InputNotes = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<RulesTable>? Tables = null)
{
    public const string FirstFailMode = "first";
    public const string ReportAllMode = "all";
    public const string DayGuard = "day";
    public const string EntryPoint = "wsa.declarative.rules.v1";
    /// <summary>The entry point of a module that lists decisions; one without them keeps <see cref="EntryPoint"/>.</summary>
    public const string DecisionsEntryPoint = "wsa.declarative.rules.v2";
    public const string NoMatchOutcome = RulesRuntime.NoMatchOutcome;
    /// <summary>The outcome of a run that reached its decisions; each decision reports its own outcome beside it.</summary>
    public const string DecisionsOutcome = RulesRuntime.DecisionsOutcome;
    public const int MaximumDefinitionBytes = 32768;
    /// <summary>A definition with decisions may be larger: each decision brings its own rules.</summary>
    public const int MaximumDecisionsDefinitionBytes = 65536;
    public const int MaximumItems = 32;
    public const int MaximumDecisions = 8;
    public const int MaximumTables = 8;
    /// <summary>All the rules of a definition with decisions: up to <see cref="MaximumItems"/> in each decision.</summary>
    public const int MaximumDecisionRules = MaximumItems * MaximumDecisions;

    /// <summary>True when the module makes several decisions, so it runs and is packaged as <see cref="DecisionsEntryPoint"/>.</summary>
    [JsonIgnore] public bool HasDecisions => Decisions is not null;

    /// <summary>The entry point this definition runs under.</summary>
    [JsonIgnore] public string ModuleEntryPoint => HasDecisions ? DecisionsEntryPoint : EntryPoint;

    /// <summary>
    /// The oldest module SDK whose engine reads everything this definition uses: decisions, yes or no calculations and
    /// checks written as formulas came with SDK 1.3, a reason that writes a remembered value as {previous(Name)} with SDK
    /// 1.5 and lookup tables with SDK 1.6, so an older worker refuses the package instead of misreading it.
    /// </summary>
    [JsonIgnore] public string MinimumSdkVersion =>
        Tables is { Count: > 0 } ? TablesSdkVersion
        : WritesPreviousInReasons ? PreviousInReasonsSdkVersion
        : HasDecisions || Calculations.Any(item => item.IsCondition) || (Audits ?? []).Any(item => item.IsFormula) ? "1.3.0" : "1.1.0";

    /// <summary>The module SDK that first writes a remembered value into a reason, as {previous(Name)}.</summary>
    public const string PreviousInReasonsSdkVersion = "1.5.0";

    /// <summary>The module SDK that first reads lookup tables.</summary>
    public const string TablesSdkVersion = "1.6.0";

    /// <summary>Every reason the definition writes: of its rules, of their groups' invariants and of its failed audits.</summary>
    [JsonIgnore] public IEnumerable<string> Reasons =>
        Rules.SelectMany(rule => (rule.Group?.Invariants ?? []).Select(invariant => invariant.Reason).Prepend(rule.Reason))
            .Concat((Audits ?? []).Select(audit => audit.OnFail.Reason).OfType<string>());

    /// <summary>True when a reason writes the value a state item had after the last completed run, as {previous(Name)}.</summary>
    [JsonIgnore] public bool WritesPreviousInReasons => Reasons.Any(reason =>
    {
        try
        {
            return RuleTemplate.Placeholders(reason ?? string.Empty).Any(placeholder => placeholder.Previous);
        }
        catch (RuleExpressionException)
        {
            // A reason that is not a template is refused when the definition is checked; it needs no SDK of its own.
            return false;
        }
    });

    /// <summary>
    /// The definition as a run reads it: the same logic with every note left out. Notes are for the people who write and
    /// review the module, so the package a module runs from carries none, and a note never makes a module need a newer worker.
    /// </summary>
    public RulesDefinition WithoutNotes() => this with
    {
        Parameters = Parameters.Select(item => item with { Note = null }).ToArray(),
        Calculations = Calculations.Select(item => item with { Note = null }).ToArray(),
        Rules = Rules.Select(item => item with { Note = null }).ToArray(),
        Audits = Audits?.Select(item => item with { Note = null }).ToArray(),
        State = State?.Select(item => item with { Note = null }).ToArray(),
        Decisions = Decisions?.Select(item => item with { Note = null }).ToArray(),
        InputNotes = null,
        Tables = Tables?.Select(item => item with { Note = null }).ToArray()
    };

    /// <summary>The rules of one decision, in their order.</summary>
    public IEnumerable<RulesRule> RulesOf(string decision) =>
        Rules.Where(rule => string.Equals(rule.Decision, decision, StringComparison.Ordinal));

    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        NumberHandling = JsonNumberHandling.Strict,
        WriteIndented = false
    };

    /// <summary>How a definition is read and written; the published schema is exported from these.</summary>
    internal static JsonSerializerOptions SerializerOptions => Options;

    public static RulesDefinition Empty { get; } = new([], [], []);

    public static RulesDefinition Parse(string json)
    {
        var bytes = string.IsNullOrWhiteSpace(json) ? 0 : Encoding.UTF8.GetByteCount(json);
        if (bytes == 0 || bytes > MaximumDecisionsDefinitionBytes)
            throw new RuleExpressionException("RULES_DEFINITION_INVALID", "The definition is empty or too large.");
        RulesDefinition definition;
        try
        {
            definition = JsonSerializer.Deserialize<RulesDefinition>(json, Options)
                   ?? throw new RuleExpressionException("RULES_DEFINITION_INVALID", "The definition is empty.");
        }
        catch (JsonException ex)
        {
            throw new RuleExpressionException("RULES_DEFINITION_INVALID", Describe(ex));
        }

        // A module that makes one decision keeps the limit it always had; only decisions earn the larger one.
        if (!definition.HasDecisions && bytes > MaximumDefinitionBytes)
            throw new RuleExpressionException("RULES_DEFINITION_INVALID", "The definition is empty or too large.");
        return definition;
    }

    // The serializer names the place and the missing property; type names it also reports are internal and left out.
    private static string Describe(JsonException ex)
    {
        var place = ex.Path is { Length: > 1 } path ? path[(path.StartsWith("$.", StringComparison.Ordinal) ? 2 : 1)..] : null;
        var missing = MissingProperties().Match(ex.Message);
        var where = place is null ? string.Empty : " at " + place;
        return missing.Success
            ? $"The definition is not valid{where}: it needs {missing.Groups[1].Value}."
            : $"The definition is not valid{where}.";
    }

    [GeneratedRegex("missing required properties including: ('[^']+'(?:, '[^']+')*)")]
    private static partial Regex MissingProperties();

    public string ToJson() => JsonSerializer.Serialize(this, Options);
}
