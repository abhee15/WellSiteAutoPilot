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

        Console.WriteLine("Pre-authoring guidance (asset attributes and asset class) checks passed.");
    }

    private static void AssertEqual(string? expected, string? actual)
    {
        if (expected != actual)
            throw new InvalidOperationException($"Expected well type '{expected}' but got '{actual}'.");
    }
}
