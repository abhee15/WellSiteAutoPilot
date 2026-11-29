using WellSiteAutoPilot.Failures;
using WellSiteAutoPilot.Integration.CygNet.Adapter;

internal static class UnitChecks
{
    public static void Run()
    {
        foreach (var (source, expected) in new (string, string)[]
        {
            ("%", "%"), ("psi", "psi"), (" PSI ", "psi"), ("lb", "lb"), ("lbf", "lbf"), ("spm", "spm"), ("sec", "second"), ("Amps", "A")
        })
            if (CygNetUnits.Map(source) != expected)
                throw new InvalidOperationException($"Source unit '{source}' must map to '{expected}'.");
        if (CygNetUnits.Resolve("lb", "lb") != "lb" || CygNetUnits.Resolve("%", "percent") != "%")
            throw new InvalidOperationException("Agreeing units must resolve to the source's unit.");
        foreach (var (configured, source, code) in new (string, string?, string)[]
        {
            ("lb", "furlongs", "CYGNET_UNIT_UNMAPPED"), ("%", "", "CYGNET_UNIT_UNMAPPED"), ("%", null, "CYGNET_UNIT_UNMAPPED"),
            ("bpd", "%", "CYGNET_UNIT_UNMAPPED"), ("lbf", "lb", "CYGNET_UNIT_MISMATCH"), ("psi", "%", "CYGNET_UNIT_MISMATCH")
        })
        {
            try { CygNetUnits.Resolve(configured, source); }
            catch (WellSiteAutoPilotException error) when (error.Code == code) { continue; }
            throw new InvalidOperationException($"Configured '{configured}' with source '{source}' must fail with {code}.");
        }
        Console.WriteLine("CygNet units: source unit table, unmapped and mismatch failures passed.");
    }
}
