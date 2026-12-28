using WellSiteAutoPilot.Failures;
using WellSiteAutoPilot.Integration.Contracts.Providers;

namespace WellSiteAutoPilot.Integration.CygNet.Adapter;

/// <summary>
/// Maps the free-text engineering unit of a CygNet point record (PNT <c>PrimaryUnits</c>) to the unit WSA reports. CygNet
/// does not require a unit (most points have none) and the same UDC can carry different units on different facilities, so a
/// unit is read from each point. A configured unit is the author's expectation: it is met by the source's own unit, by a
/// conversion within the same category (as ForeSite converts CygNet values), or, when the point reports no unit, taken as the
/// author's statement of what the point holds. A different category is refused rather than relabelled.
/// </summary>
public static class CygNetUnits
{
    private sealed record UnitDefinition(string Name, string Category, double Factor, double Offset = 0);

    // Each unit converts to its category's base unit as base = value * Factor + Offset.
    private static readonly UnitDefinition[] Definitions =
    [
        new("%", "Percent", 1), new("psi", "Pressure", 1), new("kPa", "Pressure", 0.1450377377), new("bar", "Pressure", 14.50377377),
        new("lb", "Force", 1), new("lbf", "ForceLbf", 1), new("spm", "Rate", 1), new("A", "Current", 1), new("V", "Voltage", 1),
        new("second", "Time", 1), new("min", "Time", 60), new("h", "Time", 3600),
        new("C", "Temperature", 1), new("F", "Temperature", 5.0 / 9.0, -160.0 / 9.0), new("K", "Temperature", 1, -273.15),
        new("in", "Length", 1), new("1/64in", "Length", 1.0 / 64), new("mm", "Length", 1 / 25.4), new("cm", "Length", 1 / 2.54),
        new("ft", "Length", 12), new("m", "Length", 100 / 2.54),
        new("bbl", "Volume", 1), new("m3", "Volume", 6.2898107704),
        new("bbl/d", "FlowRate", 1), new("m3/d", "FlowRate", 6.2898107704),
        new("Mscf", "GasVolume", 1), new("MMscf", "GasVolume", 1000),
        new("Mscf/d", "GasRate", 1), new("MMscf/d", "GasRate", 1000),
        new("hp", "Power", 1), new("kW", "Power", 1.3410220896)
    ];

    private static readonly Dictionary<string, UnitDefinition> ByName = Definitions.ToDictionary(unit => unit.Name, StringComparer.Ordinal);

    // CygNet's own spellings of those units (the names ForeSite's CygNet unit map recognises).
    private static readonly Dictionary<string, string> Table = new(StringComparer.OrdinalIgnoreCase)
    {
        ["percent"] = "%", ["amp"] = "A", ["amps"] = "A", ["volt"] = "V", ["s"] = "second", ["sec"] = "second", ["minute"] = "min",
        ["hour"] = "h", ["hr"] = "h", ["deg F"] = "F", ["inch"] = "in", ["foot"] = "ft", ["meter"] = "m", ["KPa"] = "kPa",
        ["bbl/D"] = "bbl/d", ["m3D"] = "m3/d", ["MCF"] = "Mscf", ["MMCF"] = "MMscf", ["MCFD"] = "Mscf/d", ["MMCFD"] = "MMscf/d"
    };

    static CygNetUnits()
    {
        foreach (var unit in Definitions) Table.TryAdd(unit.Name, unit.Name);
    }

    /// <summary>The WSA unit for a source unit, or null when the table does not know it.</summary>
    public static string? Map(string? sourceUnit) =>
        sourceUnit is not null && Table.TryGetValue(sourceUnit.Trim(), out var unit) ? unit : null;

    /// <summary>The unit a point reports when no unit was configured for it: WSA's name for a known unit, else the source's own text, or empty when it reports none.</summary>
    public static string Source(string? sourceUnit) => Map(sourceUnit) ?? sourceUnit?.Trim() ?? string.Empty;

    /// <summary>How a value read from a point becomes a value in the reported unit: <c>value * Scale + Offset</c>.</summary>
    public readonly record struct Conversion(string Unit, double Scale = 1, double Offset = 0)
    {
        public double Scaled(double value) => value * Scale + Offset;

        public decimal Scaled(decimal value) => Scale == 1 && Offset == 0 ? value : (decimal)Scaled((double)value);
    }

    /// <summary>
    /// The unit and conversion for a value read from a point, given the unit configured for the quantity (empty when none).
    /// </summary>
    /// <exception cref="WellSiteAutoPilotException"><c>CYGNET_UNIT_UNMAPPED</c> when a unit that differs from the other is not one this
    /// adapter recognises; <c>CYGNET_UNIT_MISMATCH</c> when the two are units of different kinds.</exception>
    public static Conversion Reconcile(string configuredUnit, string? sourceUnit)
    {
        var configuredText = configuredUnit?.Trim() ?? string.Empty;
        var sourceText = sourceUnit?.Trim() ?? string.Empty;
        if (configuredText.Length == 0) return new(Source(sourceText));
        if (sourceText.Length == 0) return new(Map(configuredText) ?? configuredText);
        var configured = Map(configuredText);
        var source = Map(sourceText);
        if (configured is null || source is null)
            return string.Equals(configuredText, sourceText, StringComparison.OrdinalIgnoreCase) ? new(sourceText)
                : throw new WellSiteAutoPilotException("CYGNET_UNIT_UNMAPPED", FailureKind.Validation,
                    "The unit of the CygNet point or the unit configured for this quantity is not one this adapter recognises.");
        if (configured == source) return new(source);
        UnitDefinition from = ByName[source], to = ByName[configured];
        if (from.Category != to.Category)
            throw new WellSiteAutoPilotException("CYGNET_UNIT_MISMATCH", FailureKind.Validation,
                "The CygNet point's engineering unit differs from the unit configured for this quantity.");
        var scale = from.Factor / to.Factor;
        return new(configured, scale, (from.Offset - to.Offset) / to.Factor);
    }

    /// <summary>
    /// The value expressed in the unit a module asked for, labelled with that unit as the module spelled it (a module that
    /// declares <c>s</c> gets <c>s</c>, not this adapter's own name <c>second</c>); unchanged when it asked for none.
    /// </summary>
    /// <remarks>
    /// Which spellings name the same unit is CygNet's knowledge, so it is settled here, once the point's unit is recognised or
    /// converted: the shared input check above the Gateway compares labels and never learns a provider's spellings.
    /// </remarks>
    public static EngineeringValue InUnit(EngineeringValue value, string? requestedUnit)
    {
        if (string.IsNullOrWhiteSpace(requestedUnit)) return value;
        var conversion = Reconcile(requestedUnit, value.Unit);
        return value with { Value = value.Value is { } number ? conversion.Scaled(number) : null, Unit = requestedUnit.Trim() };
    }

    /// <summary>The samples of a history result expressed in the unit a module asked for; unchanged when it asked for none.</summary>
    public static HistoricalReadResult InUnit(HistoricalReadResult result, string? requestedUnit)
    {
        if (string.IsNullOrWhiteSpace(requestedUnit) || result.Samples.Count == 0) return result;
        return result with { Samples = [.. result.Samples.Select(sample => InUnit(sample, requestedUnit))] };
    }
}

