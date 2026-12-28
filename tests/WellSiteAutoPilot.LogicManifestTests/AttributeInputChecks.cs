using System.Text.Json;
using WellSiteAutoPilot.Application.Logic;
using WellSiteAutoPilot.Application.Logic.Rules;
using WellSiteAutoPilot.Domain.Logic;
using WellSiteAutoPilot.Failures;
using WellSiteAutoPilot.Integration.Contracts.Providers;
using WellSiteAutoPilot.Tests.Shared;

/// <summary>
/// An asset attribute input (the controller's device type): declared by its capability alone, as an enum of the values the module
/// handles, with no unit or age; checked against the adapter's own attributes; and kept that way in the package a rules module runs.
/// </summary>
internal static class AttributeInputChecks
{
    private static readonly LogicDataRequirement Device = new("device", "well", "DeviceType", "Current", null, null, true,
        RequiredCapability: AdapterReadRules.AssetAttributeCapability, Values: ["WellPilotRPOC", "LufkinSam"]);

    public static async Task RunAsync()
    {
        var manifest = new LogicModuleManifest(1, "acme.attribute", "1.0.0", "Attribute", "Acme", LogicRuntimeKind.DotNet,
            ExecutionProfile.ScheduledOneShot, "main:run", "1.0.0", [new LogicAssetRequirement("well", 1, 1, "well", [])], [Device], []);
        LogicModuleManifestValidator.Validate(manifest);
        foreach (var invalid in new[]
        {
            Device with { Values = null }, Device with { CanonicalUnit = "text" }, Device with { MaximumAgeSeconds = 900 }
        })
        {
            try { LogicModuleManifestValidator.Validate(manifest with { DataRequirements = [invalid] }); }
            catch (WellSiteAutoPilotException failure) when (failure.Code == "MODULE_DATA_ATTRIBUTE_INVALID") { continue; }
            throw new InvalidOperationException("An attribute input with no values, a unit or an age was accepted.");
        }

        // Judged against the adapter's own attributes: an enum of text, by its capability, never a number or a current reading.
        var rule = ShippedReadRules.Find("foresite")!;
        var text = new LogicValueSchema("authoring.device.string/v1", JsonSerializer.SerializeToElement(new { type = "string" }));
        var number = text with { Schema = JsonSerializer.SerializeToElement(new { type = "number" }) };
        string? Reason(LogicDataRequirement input) =>
            GuidedInputSupport.UnsupportedReason("foresite", "foresite", rule, rule.ResourceKind, input, "RRL");
        if (Reason(Device) is not null || Reason(Device with { ValueSchema = text }) is not null ||
            Reason(Device with { Values = null }) != GuidedInputSupport.AttributeValuesRequired ||
            Reason(Device with { ValueSchema = number }) != GuidedInputSupport.AttributeValuesRequired ||
            Reason(Device with { Quantity = "Field" }) != GuidedInputSupport.QuantityUnregistered ||
            Reason(Device with { RequiredCapability = AdapterReadRules.EngineeringCurrentCapability, ValueSchema = text }) is null ||
            Reason(Device with { Access = "History" }) is null)
            throw new InvalidOperationException("An attribute input was not judged by the adapter's own attributes.");

        // A rules module keeps the attribute's capability and values, and drops the draft's schema, as for a setpoint.
        var draft = manifest with
        {
            ManifestVersion = 2, MinimumSdkVersion = "1.2.0", OutputRequirements = [],
            DataRequirements = [Device with { ValueSchema = text }]
        };
        var definition = RulesDefinition.Parse("""
            {
              "parameters": [], "constraints": [], "calculations": [],
              "rules": [
                { "id": "Pilot", "when": "DeviceType == \"WellPilotRPOC\"", "reason": "A WellPilot controller.", "outcomeCode": "PILOT", "title": null, "recommend": null },
                { "id": "Other", "when": "true", "reason": "Another controller.", "outcomeCode": "OTHER", "title": null, "recommend": null }
              ]
            }
            """);
        var executable = await RulesPackageBuilder.ExecutableManifestAsync(draft, definition);
        var packaged = executable.DataRequirements.Single();
        if (executable.ManifestVersion != 1 || packaged.ValueSchema is not null ||
            packaged.RequiredCapability != AdapterReadRules.AssetAttributeCapability || packaged.Values?.SequenceEqual(Device.Values!) != true)
            throw new InvalidOperationException("The packaged rules module lost the attribute's capability or values.");
        var unlisted = RulesDefinition.Parse("""
            { "parameters": [], "constraints": [], "calculations": [],
              "rules": [ { "id": "Bad", "when": "DeviceType == \"Rotaflex\"", "reason": "x", "outcomeCode": "BAD", "title": null, "recommend": null } ] }
            """);
        var refused = false;
        try { await RulesPackageBuilder.ExecutableManifestAsync(draft, unlisted); }
        catch (WellSiteAutoPilotException) { refused = true; }
        if (!refused) throw new InvalidOperationException("A rule compared the attribute with a value the module does not list.");
        Console.WriteLine("Attribute inputs: declaration, adapter support and packaging passed.");
    }
}
