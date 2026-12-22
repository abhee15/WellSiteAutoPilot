using System.Globalization;

namespace WellSiteAutoPilot.Integration.Contracts.Providers;

/// <summary>
/// A module author's typed declaration of one controller setpoint: the data group, an optional ordinal distinguishing
/// repeated groups of the same type (for example a second VSD speed configuration), and the element within the group.
/// There is no fixed catalogue: the group and element exist, or do not, on the real controller, and existence, writability
/// and range are found when the asset-compatibility check or live preview reads the group on the real asset, not here.
/// The wire form is "Group:Element" or, with an ordinal, "Group#Ordinal:Element" (for example "VSD_SPEED_CFG_2#1:Sec4ScaSpd").
/// </summary>
public sealed record SetpointQuantity(string Group, int? Ordinal, string ElementId)
{
    public override string ToString() => Ordinal is { } ordinal
        ? $"{Group}#{ordinal.ToString(CultureInfo.InvariantCulture)}:{ElementId}"
        : $"{Group}:{ElementId}";

    public static bool IsValid(string? quantity) => TryParse(quantity, out _);

    /// <summary>
    /// Builds a declaration from the parts an author types. It is built, written and read back, so a part that carries a
    /// separator of its own ("Set#1" as a group, "A:B" as an element) is refused instead of read as some other declaration.
    /// The web app's setpointQuantity follows the same rules; tests/fixtures/setpoint-quantities.json holds both to them.
    /// </summary>
    public static bool TryFrom(string? group, int? ordinal, string? elementId, out SetpointQuantity? result)
    {
        var candidate = new SetpointQuantity(group ?? string.Empty, ordinal, elementId ?? string.Empty);
        result = TryParse(candidate.ToString(), out var parsed) && parsed == candidate ? parsed : null;
        return result is not null;
    }

    public static bool TryParse(string? quantity, out SetpointQuantity? result)
    {
        result = null;
        if (string.IsNullOrEmpty(quantity)) return false;

        var colon = quantity.IndexOf(':');
        if (colon < 0 || quantity.IndexOf(':', colon + 1) >= 0) return false;

        var groupPart = quantity[..colon];
        var elementId = quantity[(colon + 1)..];
        if (!IsIdentifier(elementId)) return false;

        var hash = groupPart.IndexOf('#');
        string group;
        int? ordinal = null;
        if (hash < 0)
        {
            group = groupPart;
        }
        else
        {
            group = groupPart[..hash];
            var ordinalText = groupPart[(hash + 1)..];
            if (!int.TryParse(ordinalText, NumberStyles.None, CultureInfo.InvariantCulture, out var parsedOrdinal) || parsedOrdinal < 0 ||
                ordinalText.Length == 0 || (ordinalText.Length > 1 && ordinalText[0] == '0'))
                return false;
            ordinal = parsedOrdinal;
        }

        if (!IsIdentifier(group)) return false;

        result = new SetpointQuantity(group, ordinal, elementId);
        return true;
    }

    // Letters, digits, underscores; starting with a letter. Group and element names seen in ForeSite are shaped this way.
    private static bool IsIdentifier(string value) =>
        value is { Length: > 0 and <= 64 } && char.IsAsciiLetter(value[0]) &&
        value.All(character => char.IsAsciiLetterOrDigit(character) || character == '_');
}
