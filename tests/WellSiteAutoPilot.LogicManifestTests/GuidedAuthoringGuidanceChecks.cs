using WellSiteAutoPilot.Application.Logic;

internal static class GuidedAuthoringGuidanceChecks
{
    public static void Run()
    {
        // WellTypeAttribute: shared well-type extraction used by both live preview and configured-logic resolution.
        AssertEqual(null, GuidedInputSupport.WellTypeAttribute(null));
        AssertEqual(null, GuidedInputSupport.WellTypeAttribute("   "));
        AssertEqual(null, GuidedInputSupport.WellTypeAttribute("not json"));
        AssertEqual(null, GuidedInputSupport.WellTypeAttribute("[]"));
        AssertEqual(null, GuidedInputSupport.WellTypeAttribute("""{"wellType":""}"""));
        AssertEqual(null, GuidedInputSupport.WellTypeAttribute("""{"wellType":5}"""));
        AssertEqual(null, GuidedInputSupport.WellTypeAttribute("""{"other":"RRL"}"""));
        AssertEqual("RRL", GuidedInputSupport.WellTypeAttribute("""{"wellType":"RRL"}"""));

        // Authoring guidance mirrors the provider-owned catalogues exactly: it must never invent or drop entries.
        var readings = GuidedAuthoringGuidance.Readings;
        if (readings.Count == 0) throw new InvalidOperationException("Expected at least one reading guidance entry.");
        var rrl = readings.SingleOrDefault(reading => reading.Quantity == "CurrentSPM")
            ?? throw new InvalidOperationException("Expected CurrentSPM reading guidance.");
        if (!rrl.WellTypes.Contains("RRL")) throw new InvalidOperationException("Expected CurrentSPM to be reported for RRL wells.");
        if (readings.Select(reading => reading.Quantity).Distinct().Count() != readings.Count)
            throw new InvalidOperationException("Expected unique reading quantities in authoring guidance.");

        var setpoints = GuidedAuthoringGuidance.Setpoints;
        if (setpoints.Count == 0) throw new InvalidOperationException("Expected at least one setpoint guidance entry.");
        if (setpoints.Select(setpoint => setpoint.ElementId).Distinct().Count() != setpoints.Count)
            throw new InvalidOperationException("Expected unique setpoint element ids in authoring guidance.");

        Console.WriteLine("Pre-authoring guidance (well type attribute and static reading/setpoint catalogues) checks passed.");
    }

    private static void AssertEqual(string? expected, string? actual)
    {
        if (expected != actual)
            throw new InvalidOperationException($"Expected well type '{expected}' but got '{actual}'.");
    }
}
