using WellSiteAutoPilot.Failures;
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
        Console.WriteLine("CygNet units: source unit table, conversions, unitless points, unmapped and mismatch failures passed.");
    }
}
