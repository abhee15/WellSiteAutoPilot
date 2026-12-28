using System.Globalization;
using System.Text;

namespace WellSiteAutoPilot.ModuleSdk.Rules;

/// <summary>
/// One placeholder of a reason: {Name} writes an input, setting or calculation of the run, and {previous(Name)} writes the
/// value a state item had after the last completed run, as previous(Name) reads it in a formula.
/// </summary>
public readonly record struct RuleTemplatePlaceholder(string Name, bool Previous)
{
    /// <summary>The key the run's values keep this placeholder's value under.</summary>
    public string Key => Previous ? RuleValues.PreviousKey(Name) : Name;
}

/// <summary>
/// The text of a rule reason with placeholders: {Name} for an input, setting or calculation, and {previous(Name)} for the
/// value a state item had after the last completed run. "{{" and "}}" write a brace. Numbers are written rounded to two
/// decimals without trailing zeros.
/// </summary>
public static class RuleTemplate
{
    public const string InvalidCode = "RULES_REASON_TEMPLATE_INVALID";
    private const string PreviousFunction = "previous";

    /// <summary>The placeholders the template writes, in order, or a coded failure when a brace is not part of a placeholder.</summary>
    public static IReadOnlyList<RuleTemplatePlaceholder> Placeholders(string template)
    {
        var placeholders = new List<RuleTemplatePlaceholder>();
        Walk(template, _ => { }, placeholders.Add);
        return placeholders;
    }

    public static string Render(string template, IReadOnlyDictionary<string, RuleValue> values, int maximumLength)
    {
        var text = new StringBuilder();
        Walk(template, literal => text.Append(literal), placeholder =>
        {
            if (values.TryGetValue(placeholder.Key, out var value)) text.Append(Format(value));
            else if (placeholder.Previous)
                throw new RuleExpressionException(RuleValues.NoPreviousCode,
                    $"'{placeholder.Name}' has no value from a previous run, so the reason cannot be written. " +
                    $"Name previous({placeholder.Name}) in a reason only where hasPrevious({placeholder.Name}) is true.");
            else
                throw new RuleExpressionException("RULES_VALUE_MISSING", $"'{placeholder.Name}' has no value in this run, so the reason cannot be written.");
        });
        return text.Length <= maximumLength ? text.ToString() : text.ToString(0, maximumLength);
    }

    private static string Format(RuleValue value) => value.Kind switch
    {
        RuleValueKind.Number => Math.Round(value.Number, 2, MidpointRounding.AwayFromZero).ToString("0.##", CultureInfo.InvariantCulture),
        RuleValueKind.Boolean => value.Boolean ? "true" : "false",
        _ => value.Text ?? string.Empty
    };

    private static RuleExpressionException Invalid() =>
        new(InvalidCode, "A reason uses {Name} for a value and {previous(Name)} for a remembered one; write {{ or }} for a brace.");

    private static void Walk(string template, Action<char> literal, Action<RuleTemplatePlaceholder> placeholder)
    {
        for (var i = 0; i < template.Length; i++)
        {
            var c = template[i];
            if (c == '{' && i + 1 < template.Length && template[i + 1] == '{') { literal('{'); i++; }
            else if (c == '}' && i + 1 < template.Length && template[i + 1] == '}') { literal('}'); i++; }
            else if (c == '{')
            {
                var end = template.IndexOf('}', i + 1);
                placeholder(Read(end < 0 ? string.Empty : template[(i + 1)..end]));
                i = end;
            }
            else if (c == '}')
                throw Invalid();
            else literal(c);
        }
    }

    // A placeholder is a name, or previous(Name) with nothing else inside the brackets; "previous" is written in any case of
    // its ASCII letters, as a formula's function names are.
    private static RuleTemplatePlaceholder Read(string text)
    {
        if (IsName(text)) return new(text, false);
        var open = text.IndexOf('(', StringComparison.Ordinal);
        var function = open > 0 ? text[..open] : string.Empty;
        if (IsName(function) && string.Equals(function, PreviousFunction, StringComparison.OrdinalIgnoreCase) && text[^1] == ')' &&
            text[(open + 1)..^1] is var name && IsName(name))
            return new(name, true);
        throw Invalid();
    }

    private static bool IsName(string text) =>
        text.Length > 0 && char.IsAsciiLetter(text[0]) && text.All(ch => char.IsAsciiLetterOrDigit(ch) || ch == '_');
}
