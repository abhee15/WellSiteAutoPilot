using System.Globalization;
using System.Text;

namespace WellSiteAutoPilot.Failures;

/// <summary>
/// A provider-reported message: the status text a provider itself returns for a refused read, in a field it means for
/// people (ForeSite's <c>ErrorMessage</c>, for example). It is shown beside the stable code so an author can tell a down
/// controller from a stale feed. It is never upstream body text, an exception message or connection settings; an adapter
/// opts in per field. See ADR-014.
/// </summary>
public static class ProviderMessages
{
    /// <summary>Longest message kept, in UTF-16 characters, including the trailing ellipsis of a shortened one.</summary>
    public const int MaximumLength = 500;

    private const char Ellipsis = '\u2026';

    /// <summary>
    /// The message as plain one-line text: control and invisible formatting characters (bidirectional overrides,
    /// zero-width characters) removed, whitespace runs folded to one space, trimmed, and shortened to
    /// <see cref="MaximumLength"/> with an ellipsis that shows it was shortened. Null when nothing readable is left.
    /// </summary>
    public static string? Normalize(string? text)
    {
        if (string.IsNullOrEmpty(text)) return null;
        var builder = new StringBuilder(Math.Min(text.Length, MaximumLength + 2));
        var lastWhole = 0; // length of the text up to the last character that fits with room left for the ellipsis
        var pendingSpace = false;
        foreach (var rune in text.EnumerateRunes())
        {
            if (Rune.IsWhiteSpace(rune) || Rune.IsControl(rune))
            {
                pendingSpace = builder.Length > 0;
                continue;
            }
            var category = Rune.GetUnicodeCategory(rune);
            if (category is UnicodeCategory.Format or UnicodeCategory.Surrogate or UnicodeCategory.PrivateUse or
                UnicodeCategory.OtherNotAssigned || rune == Rune.ReplacementChar)
                continue;
            if (pendingSpace) builder.Append(' ');
            pendingSpace = false;
            builder.Append(rune.ToString());
            if (builder.Length > MaximumLength)
            {
                // Too long: cut after the last whole character that leaves room for the ellipsis (never inside a pair).
                builder.Length = lastWhole;
                return builder.ToString().TrimEnd() + Ellipsis;
            }
            if (builder.Length <= MaximumLength - 1) lastWhole = builder.Length;
        }
        return builder.Length == 0 ? null : builder.ToString();
    }

    /// <summary>True for null or for text that <see cref="Normalize"/> leaves unchanged; a receiver checks this at its boundary.</summary>
    public static bool IsNormalized(string? text) =>
        text is null || string.Equals(Normalize(text), text, StringComparison.Ordinal);
}
