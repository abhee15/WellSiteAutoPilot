using WellSiteAutoPilot.Application.Logic;
using WellSiteAutoPilot.Integration.Contracts.Providers;
using WellSiteAutoPilot.Tests.Shared;

internal static class GuidedAuthoringGuidanceChecks
{
    public static void Run()
    {
        // AttributeText: the shared attribute read used by both live preview and configured-logic resolution.
        AssertEqual(null, GuidedInputSupport.AttributeText(null, "wellType"));
        AssertEqual(null, GuidedInputSupport.AttributeText("   ", "wellType"));
        AssertEqual(null, GuidedInputSupport.AttributeText("not json", "wellType"));
        AssertEqual(null, GuidedInputSupport.AttributeText("[]", "wellType"));
        AssertEqual(null, GuidedInputSupport.AttributeText("""{"wellType":""}""", "wellType"));
        AssertEqual(null, GuidedInputSupport.AttributeText("""{"wellType":5}""", "wellType"));
        AssertEqual(null, GuidedInputSupport.AttributeText("""{"other":"RRL"}""", "wellType"));
        AssertEqual("RRL", GuidedInputSupport.AttributeText("""{"wellType":"RRL"}""", "wellType"));

        // AssetClass: an asset's class is the attribute its adapter's asset type is classified by, and nothing without one.
        var foresite = ShippedReadRules.Find("foresite")!;
        AssertEqual("ESP", GuidedInputSupport.AssetClass(foresite, """{"wellType":"ESP","field":"North"}"""));
        AssertEqual(null, GuidedInputSupport.AssetClass(foresite with { Classification = null }, """{"wellType":"ESP"}"""));
        AssertEqual(null, GuidedInputSupport.AssetClass(null, """{"wellType":"ESP"}"""));
        AssertEqual("North", GuidedInputSupport.AssetClass(foresite with
        {
            Classification = new AdapterAssetClassification("field", "Field", [new AdapterAssetClass("North", "North")])
        }, """{"wellType":"ESP","field":"North"}"""));

        // Authoring guidance mirrors the provider-owned catalogues exactly: it must never invent or drop entries.
        var readings = GuidedAuthoringGuidance.Readings;
        if (readings.Count == 0) throw new InvalidOperationException("Expected at least one reading guidance entry.");
        var rrl = readings.SingleOrDefault(reading => reading.Quantity == "CurrentSPM")
            ?? throw new InvalidOperationException("Expected CurrentSPM reading guidance.");
        if (!rrl.WellTypes.Contains("RRL")) throw new InvalidOperationException("Expected CurrentSPM to be reported for RRL wells.");
        if (readings.Select(reading => reading.Quantity).Distinct().Count() != readings.Count)
            throw new InvalidOperationException("Expected unique reading quantities in authoring guidance.");

        Console.WriteLine("Pre-authoring guidance (asset attributes, asset class and static reading catalogue) checks passed.");
    }

    private static void AssertEqual(string? expected, string? actual)
    {
        if (expected != actual)
            throw new InvalidOperationException($"Expected well type '{expected}' but got '{actual}'.");
    }
}
