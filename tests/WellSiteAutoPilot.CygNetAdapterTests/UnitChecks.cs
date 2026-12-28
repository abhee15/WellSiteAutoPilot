using WellSiteAutoPilot.Failures;
using WellSiteAutoPilot.Integration.Contracts.Providers;
using WellSiteAutoPilot.Integration.CygNet.Adapter;

internal static class UnitChecks
{
    public static void Run()
    {
        foreach (var (source, expected) in new (string, string)[]
        {
            ("%", "%"), ("psi", "psi"), (" PSI ", "psi"), ("lb", "lb"), ("lbf", "lbf"), ("spm", "spm"), ("sec", "second"), ("Amps", "A"),
            ("bbl/D", "bbl/d"), ("MCFD", "Mscf/d"), ("deg F", "F")
        })
            if (CygNetUnits.Map(source) != expected)
                throw new InvalidOperationException($"Source unit '{source}' must map to '{expected}'.");
        if (CygNetUnits.Reconcile("lb", "lb").Unit != "lb" || CygNetUnits.Reconcile("%", "percent").Unit != "%" ||
            CygNetUnits.Reconcile("", "percent").Unit != "%" || CygNetUnits.Reconcile("", null).Unit != string.Empty)
            throw new InvalidOperationException("Agreeing units must resolve to the source's unit.");
        // A point with no unit takes the author's: the configuration is the only statement of what it holds.
        if (CygNetUnits.Reconcile("psi", null).Unit != "psi" || CygNetUnits.Reconcile("furlongs", " ").Unit != "furlongs")
            throw new InvalidOperationException("A unitless point must take the configured unit.");
        foreach (var (configured, source, expected, input, output) in new (string, string, string, double, double)[]
        {
            ("C", "F", "C", 212, 100), ("F", "C", "F", 100, 212), ("K", "C", "K", 0, 273.15), ("kPa", "psi", "kPa", 1, 6.894757),
            ("in", "1/64in", "in", 64, 1), ("m3/d", "bbl/D", "m3/d", 6.2898107704, 1), ("min", "second", "min", 120, 2), ("Mscf/d", "MMCFD", "Mscf/d", 1, 1000)
        })
        {
            var conversion = CygNetUnits.Reconcile(configured, source);
            if (conversion.Unit != expected || Math.Abs(conversion.Scaled(input) - output) > 1e-4)
                throw new InvalidOperationException($"{source} to {configured} must convert {input} to {output}, not {conversion.Scaled(input)} {conversion.Unit}.");
        }
        foreach (var (configured, source, code) in new (string, string?, string)[]
        {
            ("lb", "furlongs", "CYGNET_UNIT_UNMAPPED"), ("bpd", "%", "CYGNET_UNIT_UNMAPPED"),
            ("lbf", "lb", "CYGNET_UNIT_MISMATCH"), ("psi", "%", "CYGNET_UNIT_MISMATCH"), ("bbl", "bbl/D", "CYGNET_UNIT_MISMATCH")
        })
        {
            try { CygNetUnits.Reconcile(configured, source); }
            catch (WellSiteAutoPilotException error) when (error.Code == code) { continue; }
            throw new InvalidOperationException($"Configured '{configured}' with source '{source}' must fail with {code}.");
        }
        InUnitChecks();
        Console.WriteLine("CygNet units: source unit table, conversions, unitless points, unmapped and mismatch failures, and values in the module's own spelling passed.");
    }

    // Gap 62: a module that declares "s" gets "s" back, even though CygNet calls the unit "second", so the shared input check
    // (which compares labels and knows no provider's spellings) accepts it. The same holds for converted and history values.
    private static void InUnitChecks()
    {
        var at = new DateTimeOffset(2026, 12, 28, 0, 0, 0, TimeSpan.Zero);
        EngineeringValue Read(decimal value, string unit) => new("TMRUNT", value, unit, at, "Good", "cygnet", at);
        foreach (var (reported, requested, value, expected) in new (string, string, decimal, decimal)[]
        {
            ("second", "s", 78660m, 78660m), ("second", " sec ", 60m, 60m), ("second", "second", 5m, 5m), ("spm", "SPM", 8.5m, 8.5m),
            ("psi", "PSI", 210m, 210m), ("second", "min", 120m, 2m), ("%", "percent", 82.5m, 82.5m)
        })
        {
            var result = CygNetUnits.InUnit(Read(value, reported), requested);
            if (result.Unit != requested.Trim() || Math.Abs(result.Value!.Value - expected) > 0.0001m)
                throw new InvalidOperationException($"A {reported} point asked for in '{requested}' must read {expected} {requested.Trim()}, not {result.Value} {result.Unit}.");
        }
        if (CygNetUnits.InUnit(Read(5m, "second"), null).Unit != "second" || CygNetUnits.InUnit(Read(5m, "second"), " ").Unit != "second")
            throw new InvalidOperationException("A read that asks for no unit must keep the point's own unit.");
        var window = new HistoricalReadResult("TMRUNT", "cygnet", "TMRUNT", "Raw", at.AddHours(-1), at,
            [Read(1m, "second"), Read(2m, "second")], false, []);
        if (CygNetUnits.InUnit(window, "s").Samples.Any(sample => sample.Unit != "s"))
            throw new InvalidOperationException("History asked for in 's' must label every sample 's'.");
        foreach (var (reported, requested, code) in new (string, string, string)[]
        {
            ("second", "psi", "CYGNET_UNIT_MISMATCH"), ("second", "fortnights", "CYGNET_UNIT_UNMAPPED")
        })
        {
            try { CygNetUnits.InUnit(Read(1m, reported), requested); }
            catch (WellSiteAutoPilotException error) when (error.Code == code) { continue; }
            throw new InvalidOperationException($"A {reported} point asked for in '{requested}' must fail with {code}.");
        }
    }
}
