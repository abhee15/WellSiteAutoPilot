using System.Globalization;
using System.Text;

namespace WellSiteAutoPilot.Application.Logic.Rules;

/// <summary>
/// The text of a rule reason with {Name} placeholders. A placeholder names an input, setting or calculation; "{{" and "}}"
/// write a brace. Numbers are written rounded to two decimals without trailing zeros.
/// </summary>
public static class RuleTemplate
{
    /// <summary>The names the template reads, or a coded failure when a brace is not part of a placeholder.</summary>
    public static IReadOnlyList<string> Names(string template)
    {
        var names = new List<string>();
        Walk(template, _ => { }, names.Add);
        return names;
    }

    public static string Render(string template, IReadOnlyDictionary<string, RuleValue> values, int maximumLength)
    {
        var text = new StringBuilder();
        Walk(template, literal => text.Append(literal), name =>
        {
            if (!values.TryGetValue(name, out var value))
                throw new RuleExpressionException("RULES_VALUE_MISSING", $"'{name}' has no value in this run, so the reason cannot be written.");
            text.Append(Format(value));
        });
        return text.Length <= maximumLength ? text.ToString() : text.ToString(0, maximumLength);
    }

    private static string Format(RuleValue value) => value.Kind switch
    {
        RuleValueKind.Number => Math.Round(value.Number, 2, MidpointRounding.AwayFromZero).ToString("0.##", CultureInfo.InvariantCulture),
        RuleValueKind.Boolean => value.Boolean ? "true" : "false",
        _ => value.Text ?? string.Empty
    };

    private static void Walk(string template, Action<char> literal, Action<string> name)
    {
        for (var i = 0; i < template.Length; i++)
        {
            var c = template[i];
            if (c == '{' && i + 1 < template.Length && template[i + 1] == '{') { literal('{'); i++; }
            else if (c == '}' && i + 1 < template.Length && template[i + 1] == '}') { literal('}'); i++; }
            else if (c == '{')
            {
                var end = template.IndexOf('}', i + 1);
                var placeholder = end < 0 ? string.Empty : template[(i + 1)..end];
                if (placeholder.Length == 0 || !char.IsAsciiLetter(placeholder[0]) ||
                    !placeholder.All(ch => char.IsAsciiLetterOrDigit(ch) || ch == '_'))
                    throw new RuleExpressionException("RULES_REASON_TEMPLATE_INVALID",
                        "A reason uses {Name} for a value; write {{ or }} for a brace.");
                name(placeholder);
                i = end;
            }
            else if (c == '}')
                throw new RuleExpressionException("RULES_REASON_TEMPLATE_INVALID", "A reason uses {Name} for a value; write {{ or }} for a brace.");
            else literal(c);
        }
    }
}
