using System.Globalization;

namespace WellSiteAutoPilot.ModuleSdk.Rules;

public enum RuleValueKind
{
    Number,
    Boolean,
    Text
}

/// <summary>A value a rules module works with: a decimal number, a true/false, or a piece of text.</summary>
public readonly record struct RuleValue
{
    private RuleValue(RuleValueKind kind, decimal number, bool boolean, string? text)
    {
        Kind = kind;
        Number = number;
        Boolean = boolean;
        Text = text ?? string.Empty;
    }

    public RuleValueKind Kind { get; }
    public decimal Number { get; }
    public bool Boolean { get; }
    public string Text { get; }

    public static RuleValue OfNumber(decimal value) => new(RuleValueKind.Number, value, false, null);
    public static RuleValue OfBoolean(bool value) => new(RuleValueKind.Boolean, 0m, value, null);
    public static RuleValue OfText(string value) => new(RuleValueKind.Text, 0m, false, value);

    public override string ToString() => Kind switch
    {
        RuleValueKind.Number => Number.ToString(CultureInfo.InvariantCulture),
        RuleValueKind.Boolean => Boolean ? "true" : "false",
        _ => Text
    };
}

/// <summary>
/// An authoring or evaluation failure with a stable code, and the position in the text when there is one. ValueName is the
/// value a run had no value for, when that is the failure.
/// </summary>
public sealed class RuleExpressionException(string code, string message, int position = -1) : Exception(message)
{
    public string Code { get; } = code;
    public int Position { get; } = position;
    public string? ValueName { get; init; }
}
