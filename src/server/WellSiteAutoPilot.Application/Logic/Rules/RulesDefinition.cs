using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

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
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool Optional = false)
{
    public const string NumberKind = "number";
    public const string BoolKind = "bool";
    public const string EnumKind = "enum";

    [JsonIgnore] public string EffectiveKind => Kind ?? NumberKind;
}

/// <summary>A value worked out from inputs, settings and earlier calculations.</summary>
public sealed record RulesCalculation(string Id, string Expression, string? Unit);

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
/// inputs and settings in braces, such as {Fillage}; ReasonCode is a stable code for the reason.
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
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] RulesActionGroup? Group = null)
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
/// An alarm a rule or audit asks to raise or clear. It is only an intent shown with the run; nothing is written to the alarm system.
/// </summary>
public sealed record RulesAlarm(string Id, string Action)
{
    public const string SetAction = "set";
    public const string ClearAction = "clear";
}

/// <summary>A value the module keeps between runs of the same logic on the same asset. Kind is number, bool or text.</summary>
public sealed record RulesStateItem(string Name, string Kind)
{
    public const string NumberKind = "number";
    public const string BoolKind = "bool";
    public const string TextKind = "text";
}

/// <summary>What happens when an audit fails: the outcome that holds the run, a stable reason code, an optional templated reason and an alarm to raise.</summary>
public sealed record RulesAuditFailure(
    string OutcomeCode,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? ReasonCode = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Reason = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] RulesAlarm? Alarm = null);

/// <summary>
/// A check that runs before the rules: every listed input must equal Expected (a number, or one of the values of an enum
/// input). Mode is "all", the only one today. An input with no value fails the audit with its own code.
/// </summary>
public sealed record RulesAudit(
    string Id,
    IReadOnlyList<string> Elements,
    string Expected,
    RulesAuditFailure OnFail,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Mode = null)
{
    public const string AllMode = "all";
}

/// <summary>
/// The whole logic of a rules module: settings, calculations and ordered rules. Inputs are not listed here; they
/// come from the module's declared data requirements. Constraints are true or false expressions over the settings
/// that every set of settings must satisfy. Audits run before the rules: AuditMode "first" (the default) stops at the
/// first failed audit and "all" checks every audit and reports each failure. State names the values kept between runs,
/// and ClearAlarms the alarms every run asks to clear.
/// </summary>
public sealed partial record RulesDefinition(
    IReadOnlyList<RulesParameter> Parameters,
    IReadOnlyList<RulesCalculation> Calculations,
    IReadOnlyList<RulesRule> Rules,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<string>? Constraints = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<RulesAudit>? Audits = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? AuditMode = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<RulesStateItem>? State = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<string>? ClearAlarms = null)
{
    public const string FirstFailMode = "first";
    public const string ReportAllMode = "all";
    public const string DayGuard = "day";
    public const string EntryPoint = "wsa.declarative.rules.v1";
    public const string NoMatchOutcome = "NO_RULE_MATCHED";
    public const int MaximumDefinitionBytes = 32768;
    public const int MaximumItems = 32;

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
        if (string.IsNullOrWhiteSpace(json) || Encoding.UTF8.GetByteCount(json) > MaximumDefinitionBytes)
            throw new RuleExpressionException("RULES_DEFINITION_INVALID", "The definition is empty or too large.");
        try
        {
            return JsonSerializer.Deserialize<RulesDefinition>(json, Options)
                   ?? throw new RuleExpressionException("RULES_DEFINITION_INVALID", "The definition is empty.");
        }
        catch (JsonException ex)
        {
            throw new RuleExpressionException("RULES_DEFINITION_INVALID", Describe(ex));
        }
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
