using WellSiteAutoPilot.Failures;

namespace WellSiteAutoPilot.Integration.CygNet.Adapter;

/// <summary>
/// Maps the free-text engineering unit of a CygNet point record (PNT <c>PrimaryUnits</c>) to the unit WSA reports. The unit
/// of a value comes from the source; a configured unit that disagrees with it is refused rather than relabelled.
/// </summary>
public static class CygNetUnits
{
    private static readonly Dictionary<string, string> Table = new(StringComparer.OrdinalIgnoreCase)
    {
        ["%"] = "%",
        ["percent"] = "%",
        ["psi"] = "psi",
        ["lb"] = "lb",
        ["lbf"] = "lbf",
        ["spm"] = "spm",
        ["s"] = "second",
        ["sec"] = "second",
        ["second"] = "second",
        ["a"] = "A",
        ["amp"] = "A",
        ["amps"] = "A"
    };

    /// <summary>The WSA unit for a source unit, or null when the table does not know it.</summary>
    public static string? Map(string? sourceUnit) =>
        sourceUnit is not null && Table.TryGetValue(sourceUnit.Trim(), out var unit) ? unit : null;

    /// <summary>The unit a point reports when no unit was configured for it: WSA's name for a known unit, else the source's own text, or empty when it reports none.</summary>
    public static string Source(string? sourceUnit) => Map(sourceUnit) ?? sourceUnit?.Trim() ?? string.Empty;

    /// <summary>
    /// The unit a value read from a point reports: the source's unit, which must agree with the unit configured for the quantity.
    /// </summary>
    /// <exception cref="WellSiteAutoPilotException"><c>CYGNET_UNIT_UNMAPPED</c> when the source or the configured unit is unknown;
    /// <c>CYGNET_UNIT_MISMATCH</c> when they are different units.</exception>
    public static string Resolve(string configuredUnit, string? sourceUnit)
    {
        var source = Map(sourceUnit) ?? throw new WellSiteAutoPilotException("CYGNET_UNIT_UNMAPPED", FailureKind.Validation,
            "The CygNet point's engineering unit is not one this adapter recognises.");
        var configured = Map(configuredUnit) ?? throw new WellSiteAutoPilotException("CYGNET_UNIT_UNMAPPED", FailureKind.Validation,
            "The unit configured for this quantity is not one this adapter recognises.");
        return source == configured ? source : throw new WellSiteAutoPilotException("CYGNET_UNIT_MISMATCH", FailureKind.Validation,
            "The CygNet point's engineering unit differs from the unit configured for this quantity.");
    }
}
