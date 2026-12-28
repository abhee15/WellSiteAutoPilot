namespace WellSiteAutoPilot.Application.Logic.Rules;

/// <summary>
/// The names, codes, keywords and limits of the rules language, in one place. <see cref="RulesEngine"/> checks a
/// definition against these, and <see cref="RulesContract"/> publishes them, with the definition's shape, as the
/// checked-in contract that the web editor and offline authoring tools read instead of keeping copies of their own.
/// The patterns are written for both .NET and ECMAScript, so the web can use them as they are.
/// </summary>
public static class RulesSyntax
{
    public const int MaximumIdentifierLength = 64;
    public const int MaximumCodeLength = 128;
    public const int MaximumAlarmIdLength = 64;
    public const int MaximumTitleLength = 160;
    /// <summary>The longest note a step may carry: a sentence or two on why it is there.</summary>
    public const int MaximumNoteLength = 280;
    public const int MaximumSetpointLength = 128;
    public const int MaximumEnumValues = 32;
    public const int MaximumEnumValueLength = 64;

    /// <summary>A name: letters, digits and underscores, starting with a letter.</summary>
    public const string IdentifierPattern = "^[A-Za-z][A-Za-z0-9_]{0,63}$";

    /// <summary>An outcome or reason code: upper case letters, digits and underscores, starting with a letter.</summary>
    public const string CodePattern = "^[A-Z][A-Z0-9_]{0,127}$";

    /// <summary>An alarm id: letters, digits, underscores and hyphens.</summary>
    public const string AlarmIdPattern = "^[A-Za-z0-9_-]{1,64}$";

    /// <summary>Words an expression reads as itself, so a value it reads can't be named after one (any letter case).</summary>
    public static IReadOnlyList<string> Keywords { get; } = ["true", "false", "and", "or", "not"];

    /// <summary>Outcome codes the engine gives itself, which a rule may not use.</summary>
    public static IReadOnlyList<string> ReservedOutcomeCodes { get; } = [RulesDefinition.NoMatchOutcome, RulesDefinition.DecisionsOutcome];

    public static IReadOnlyList<string> ParameterKinds { get; } =
        [RulesParameter.NumberKind, RulesParameter.BoolKind, RulesParameter.EnumKind];

    public static IReadOnlyList<string> CalculationKinds { get; } = [RulesCalculation.NumberKind, RulesCalculation.BoolKind];

    public static IReadOnlyList<string> StateKinds { get; } =
        [RulesStateItem.NumberKind, RulesStateItem.BoolKind, RulesStateItem.TextKind];

    public static IReadOnlyList<string> AlarmActions { get; } = [RulesAlarm.SetAction, RulesAlarm.ClearAction];

    public static IReadOnlyList<string> AuditModes { get; } = [RulesDefinition.FirstFailMode, RulesDefinition.ReportAllMode];

    /// <summary>The modes a single audit may name; "all", the only one today.</summary>
    public static IReadOnlyList<string> AuditElementModes { get; } = [RulesAudit.AllMode];

    public static IReadOnlyList<string> OncePerGuards { get; } = [RulesDefinition.DayGuard];

    /// <summary>How a lookup table finds the row for a key.</summary>
    public static IReadOnlyList<string> TableMatches { get; } = [RulesTable.ExactMatch, RulesTable.BelowMatch, RulesTable.InterpolateMatch];

    /// <summary>What a lookup table's key column holds; its value columns hold numbers.</summary>
    public static IReadOnlyList<string> TableKeyKinds { get; } = [RulesTableColumn.NumberKind, RulesTableColumn.TextKind];

    public static bool IsIdentifier(string? value) =>
        value is { Length: > 0 and <= MaximumIdentifierLength } && char.IsAsciiLetter(value[0]) &&
        value.All(c => char.IsAsciiLetterOrDigit(c) || c == '_');

    public static bool IsAlarmId(string? value) =>
        value is { Length: > 0 and <= MaximumAlarmIdLength } && value.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-');

    public static bool IsCode(string? value) =>
        value is { Length: > 0 and <= MaximumCodeLength } && char.IsAsciiLetterUpper(value[0]) &&
        value.All(c => char.IsAsciiLetterUpper(c) || char.IsAsciiDigit(c) || c == '_');

    public static bool IsOutcomeCode(string? value) =>
        IsCode(value) && !ReservedOutcomeCodes.Contains(value, StringComparer.Ordinal);

    public static bool IsKeyword(string value) => Keywords.Contains(value, StringComparer.OrdinalIgnoreCase);
}
