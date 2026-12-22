using WellSiteAutoPilot.Application.Logic.Projects;
using WellSiteAutoPilot.Integration.Contracts.Providers;

/// <summary>
/// Asset attributes: facts an adapter records about an asset (a controller's device type) that a module reads as text. A made-up
/// provider declares them, so nothing here depends on ForeSite: what a well-formed attribute is, the rule the description
/// implies, the fingerprint, and the generated stub that offline projects are checked against.
/// </summary>
internal static class AdapterAttributeChecks
{
    private const string Kind = "fakeplant.pump";

    public static void Run()
    {
        DescriptionProblems();
        Rules();
        Stub();
        Console.WriteLine("Asset attributes: description checks, rules, fingerprint and adapter stub passed.");
    }

    private static void DescriptionProblems()
    {
        Check(AdapterDescriptionCheck.Problems(Plant).Count == 0,
            "A well-formed description with an attribute was refused: " + string.Join(" ", AdapterDescriptionCheck.Problems(Plant)));
        Refused(Attribute("attribute.kind", "Panel") with { Capability = ProviderCapabilityKind.CurrentData }, "declared as configuration data");
        Refused(Attribute("attribute.name", "Panel model"), "letters, digits and underscores");
        Refused(Attribute("attribute.unit", "Panel") with { Unit = "text" }, "no unit or schema");
        Refused(Attribute("attribute.family", "Panel") with { QuantityPattern = "[A-Z][a-z]+" }, "only a scalar");
        Refused(Attribute("attribute.none", "Panel") with { ValueExamples = [] }, "value examples");
        Refused(Attribute("attribute.twice", "Panel") with { ValueExamples = ["A", "A"] }, "value examples");
        Refused(Attribute("attribute.padded", "Panel") with { ValueExamples = [" A"] }, "value examples");
        Refused(Attribute("attribute.long", "Panel") with { ValueExamples = [new string('A', 65)] }, "value examples");
        Refused(Attribute("attribute.control", "Panel") with { ValueExamples = ["A\nB"] }, "value examples");
        Refused(Read("current.examples", "Speed") with { ValueExamples = ["Fast"] }, "only an asset attribute read");
    }

    private static void Rules()
    {
        var rule = AdapterReadRule.FromDescriptor(Plant, Kind)!;
        Check(rule.AttributeQuantities!.SetEquals(["Controller"]) && !rule.CurrentQuantities.Contains("Controller"),
            "An attribute is listed as an attribute, never as a current reading.");
        Check(rule.ServesAttribute("Controller", AdapterReadRules.AssetAttributeCapability) &&
              !rule.ServesAttribute("Controller", AdapterReadRules.EngineeringCurrentCapability) &&
              !rule.ServesAttribute("Speed", AdapterReadRules.AssetAttributeCapability) &&
              rule.AllowsCurrentRead("Controller", AdapterReadRules.AssetAttributeCapability, null) &&
              rule.AllowsCurrentRead("Controller", AdapterReadRules.AssetAttributeCapability, "authoring.controller.string/v1") &&
              !rule.AllowsCurrentRead("Controller", null, null) &&
              !rule.AllowsScalarCurrentDeclaration("Controller", AdapterReadRules.AssetAttributeCapability, "number"),
            "An attribute is served by its capability alone, and never as a number.");
        Check(AdapterReadRules.IsDeclaredByCapability(AdapterReadRules.AssetAttributeCapability) &&
              AdapterReadRules.IsDeclaredByCapability(AdapterReadRules.EngineeringSetpointCapability) &&
              !AdapterReadRules.IsScalarCapability(AdapterReadRules.AssetAttributeCapability) &&
              !AdapterReadRules.IsSchemalessScalarCapability(AdapterReadRules.AssetAttributeCapability) &&
              !AdapterReadRules.IsDeclaredByCapability(AdapterReadRules.EngineeringCurrentCapability),
            "An attribute is declared by its capability like a setpoint, but it is not a number.");
        // Declaring an attribute changes what authoring learns, so it changes the fingerprint; its examples are suggestions only.
        var without = Plant with { Operations = [.. Plant.Operations!.Where(item => item.CapabilityId != AdapterReadRules.AssetAttributeCapability)] };
        var otherExamples = Plant with
        {
            Operations = [.. Plant.Operations!.Select(item => item.ValueExamples is null ? item : item with { ValueExamples = ["Other"] })]
        };
        Check(AdapterDescriptionFingerprint.Of(Plant) != AdapterDescriptionFingerprint.Of(without) &&
              AdapterDescriptionFingerprint.Of(Plant) == AdapterDescriptionFingerprint.Of(otherExamples),
            "An attribute must be part of the fingerprint, and its value examples must not.");
    }

    private static void Stub()
    {
        var rule = AdapterReadRule.FromDescriptor(Plant, Kind)!;
        var reads = ModuleProjectAdapterReads.From(rule);
        Check(reads.AttributeQuantities!.SequenceEqual(["Controller"]), "The stub must list the adapter's attributes.");
        var type = new ModuleProjectAssetType(Kind, AdapterAssetNoun.Well, null, reads);
        Check(type.ToRule("fakeplant").ServesAttribute("Controller", AdapterReadRules.AssetAttributeCapability),
            "A project is checked offline against the attributes its stub lists.");
        // A stub written before attributes existed lists none, which means its adapter served none.
        var older = type with { Reads = reads with { AttributeQuantities = null } };
        Check(!older.ToRule("fakeplant").ServesAttribute("Controller", AdapterReadRules.AssetAttributeCapability) &&
              older.ToRule("fakeplant").AllowsCurrentRead("Speed", null, null),
            "An older stub must serve no attributes and keep serving its readings.");
    }

    private static readonly AdapterDescriptor Plant = new(
        "fakeplant", "Fake plant", "A test-only adapter whose pumps record their controller.", 1, [],
        [new ProviderCapability(ProviderCapabilityKind.CurrentData, "Current values"),
            new ProviderCapability(ProviderCapabilityKind.ConfigurationData, "Pump details")],
        Operations: [Read("current.speed", "Speed"), Attribute("attribute.controller", "Controller") with { ValueExamples = ["PLC-1", "PLC-2"] }],
        AssetTypes: [new AdapterAssetType(Kind, AdapterAssetNoun.Well)]);

    private static AdapterOperationDescriptor Read(string key, string quantity) =>
        EngineeringOperationSchemas.Current(key, quantity, "Test read.", quantity, Kind, null, "UTC", "Source quality", 6);

    private static AdapterOperationDescriptor Attribute(string key, string quantity) =>
        Read(key, quantity) with { Capability = ProviderCapabilityKind.ConfigurationData, CapabilityId = AdapterReadRules.AssetAttributeCapability };

    private static void Refused(AdapterOperationDescriptor extra, string reason)
    {
        var problems = AdapterDescriptionCheck.Problems(Plant with { Operations = [.. Plant.Operations!, extra] });
        Check(problems.Any(problem => problem.Contains(reason, StringComparison.Ordinal)),
            $"Expected a description problem mentioning \"{reason}\"; got: " + (problems.Count == 0 ? "none" : string.Join(" | ", problems)));
    }

    private static void Check(bool valid, string message) { if (!valid) throw new InvalidOperationException(message); }
}
