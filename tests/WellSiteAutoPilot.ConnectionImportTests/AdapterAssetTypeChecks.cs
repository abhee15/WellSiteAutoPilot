using WellSiteAutoPilot.Application.Logic;
using WellSiteAutoPilot.Application.Logic.Projects;
using WellSiteAutoPilot.Domain.Logic;
using WellSiteAutoPilot.Integration.Contracts.Providers;
using WellSiteAutoPilot.IntegrationGateway.Adapters;
using WellSiteAutoPilot.IntegrationGateway.Providers;

/// <summary>
/// A provider can serve several kinds of object, and a reading can exist for some classes of one kind only (ForeSite's well
/// types). These checks use a made-up provider with wells and tanks, so nothing here depends on how ForeSite happens to look:
/// the descriptor declares its asset types, each type gets its own read rule, a class a reading never exists for is flagged
/// before run time, and the Gateway refuses a description that is ambiguous.
/// </summary>
internal static class AdapterAssetTypeChecks
{
    private const string Key = "fakefield";
    private const string WellKind = "fakefield.well";
    private const string TankKind = "fakefield.tank";

    private static readonly AdapterAssetClassification Lift = new("lift", "Lift type",
        [new AdapterAssetClass("rod", "Rod pump"), new AdapterAssetClass("gas", "Gas lift")]);

    private static readonly AdapterDescriptor Field = new(
        Key, "Fake field", "A test-only adapter with two asset types.", 1, [],
        [new ProviderCapability(ProviderCapabilityKind.CurrentData, "Current values")],
        GroupingFields: [new DiscoveryField("lift", "Lift type")],
        Operations:
        [
            Current("current.tank-level", "TankLevel", TankKind),
            Current("current.stroke-rate", "StrokeRate", WellKind) with { AppliesTo = ["rod"] },
            Current("current.oil-rate", "OilRate", WellKind)
        ],
        AssetTypes:
        [
            new AdapterAssetType(WellKind, AdapterAssetNoun.Well, Lift),
            new AdapterAssetType(TankKind, new AdapterAssetNoun("tank", "tanks"))
        ]);

    public static async Task RunAsync()
    {
        Check(AdapterDescriptionCheck.Problems(Field).Count == 0,
            "A well-formed description with two asset types was refused: " + string.Join(" ", AdapterDescriptionCheck.Problems(Field)));
        DescriptionProblems();

        // Each asset type has its own rule, in the order the descriptor declares the types (not the order of the reads).
        var option = (await new GuidedProviderCatalogue(new AdapterCatalogueChecks.Gateway(
                new AdapterCatalog(new SimulatedCygNetClient(new HttpClient()), [new AdapterRegistration(Field, [])]).List()))
            .ListAsync()).Single(item => item.AdapterKey == Key);
        Check(option.AssetTypes.Select(item => item.AssetType.ResourceKind).SequenceEqual([WellKind, TankKind]) &&
              option.Rules.Select(rule => rule.ResourceKind).SequenceEqual([WellKind, TankKind]),
            "The provider option does not list the descriptor's asset types in order.");
        var well = AdapterReadRule.FromDescriptor(Field, WellKind)!;
        var tank = AdapterReadRule.FromDescriptor(Field, TankKind)!;
        Check(well.CurrentQuantities.SetEquals(["StrokeRate", "OilRate"]) && tank.CurrentQuantities.SetEquals(["TankLevel"]) &&
              well.Classification == Lift && tank.Classification is null && tank.Applicability is null &&
              AdapterReadRule.FromDescriptor(Field, "fakefield.meter") is null && AdapterReadRule.FromDescriptor(null, WellKind) is null,
            "Each asset type must get exactly the reads declared on its resource kind, and its own classification.");

        // A reading that exists for some classes only is flagged for the others; an unknown class and an unlimited reading are not judged.
        var strokes = Input("StrokeRate");
        Check(GuidedInputSupport.UnsupportedReason(Key, Key, well, WellKind, strokes, "rod") is null &&
              GuidedInputSupport.UnsupportedReason(Key, Key, well, WellKind, strokes, "gas") == GuidedInputSupport.AssetClassUnsupported &&
              GuidedInputSupport.UnsupportedReason(Key, Key, well, WellKind, strokes, null) is null &&
              GuidedInputSupport.UnsupportedReason(Key, Key, well, WellKind, Input("OilRate"), "gas") is null &&
              GuidedInputSupport.UnsupportedReason(Key, Key, tank, TankKind, Input("TankLevel"), "gas") is null &&
              GuidedInputSupport.UnsupportedReason(Key, Key, tank, TankKind, strokes) == GuidedInputSupport.QuantityUnregistered,
            "Applicability must flag only the classes a reading never exists for, on the asset type that declares it.");
        Check(GuidedInputSupport.AssetClass(well, """{"lift":"gas"}""") == "gas" && GuidedInputSupport.AssetClass(tank, """{"lift":"gas"}""") is null,
            "An asset's class is read only for an asset type with a classification.");
        Check(well.AppliesToClass(AdapterReadRules.EngineeringCurrentCapability, "StrokeRate", "rod") &&
              !well.AppliesToClass(AdapterReadRules.EngineeringCurrentCapability, "StrokeRate", "gas") &&
              well.AppliesToClass(AdapterReadRules.EngineeringHistoryCapability, "StrokeRate", "gas") &&
              well.AppliesToClass(AdapterReadRules.EngineeringCurrentCapability, "StrokeRate", " ") &&
              well.AppliesToClass(AdapterReadRules.EngineeringCurrentCapability, null, "gas"),
            "A reading applies to a class unless the descriptor names other classes for that exact capability and quantity.");

        // The offline stub carries every asset type, and its rules judge a project exactly as the installed adapter does.
        var stub = ModuleProjectAdapterStub.From(option);
        Check(stub.AssetTypes.Select(item => item.ResourceKind).SequenceEqual([WellKind, TankKind]) &&
              stub.AssetTypes[0].Classification == Lift && stub.AssetTypes[1].Classification is null &&
              stub.AssetTypes[0].Reads.Applicability.Single() is { Quantity: "StrokeRate" } only && only.Classes.SequenceEqual(["rod"]),
            "The stub lost an asset type, its classification or its applicability.");
        var offline = stub.Rules();
        Check(offline.Zip(option.Rules).All(pair => pair.First.ResourceKind == pair.Second.ResourceKind &&
                pair.First.CurrentQuantities.SetEquals(pair.Second.CurrentQuantities) &&
                pair.First.AppliesToClass(AdapterReadRules.EngineeringCurrentCapability, "StrokeRate", "gas") ==
                pair.Second.AppliesToClass(AdapterReadRules.EngineeringCurrentCapability, "StrokeRate", "gas")),
            "The stub's rules do not match the installed adapter's.");

        // A module input is served when any asset type serves it: which type a role reads from is settled per asset at configure time.
        var manifest = new LogicModuleManifest(2, "authoring.field", "1.0.0", "Field", "Test", LogicRuntimeKind.DotNet,
            ExecutionProfile.ScheduledOneShot, "Entry", "1.2.0", [], [Input("TankLevel"), Input("StrokeRate"), Input("Missing")], [],
            RequiredAdapterKey: Key);
        var project = new ModuleProject(new ModuleProjectAdapter(Key, 1, "Fake field", []), ModuleProjectDefinitionKind.Rules,
            new GuidedModuleDraftContent(manifest), [], []);
        var unserved = ModuleProjectFormat.UnservedInputs(project, offline);
        Check(unserved.Select(item => item.InputId).SequenceEqual(["Missing"]) &&
              unserved.Single().Reason == GuidedInputSupport.QuantityUnregistered &&
              ModuleProjectFormat.UnservedInputs(project, [offline[1]]).Select(item => item.InputId).SequenceEqual(["StrokeRate", "Missing"]),
            "An input must be served when any asset type of the adapter serves it, and only then.");

        // The fingerprint behind DescriptionVersion moves with what authoring learns, and with nothing else.
        var print = AdapterDescriptionFingerprint.Of(Field);
        Check(print.Length == 64 && print == AdapterDescriptionFingerprint.Of(Field with
              {
                  DisplayName = "Renamed", Description = "Reworded.", DescriptionVersion = 7, Operations = [.. Field.Operations!.Reverse()]
              }),
            "Wording, read order and the version itself must not change the fingerprint.");
        string[] moved =
        [
            AdapterDescriptionFingerprint.Of(WithReads(Current("current.casing", "Casing", WellKind))),
            AdapterDescriptionFingerprint.Of(Field with { Operations = [.. Field.Operations!.Select(item => item with { AppliesTo = null })] }),
            AdapterDescriptionFingerprint.Of(Field with { AssetTypes = [.. Field.AssetTypes!.Reverse()] }),
            AdapterDescriptionFingerprint.Of(Field with { AssetTypes = [Field.AssetTypes![0] with { Classification = null }, Field.AssetTypes[1]] }),
            AdapterDescriptionFingerprint.Of(Field with { ExternalSources = [new AdapterExternalSource("lab", "Lab")] }),
            AdapterDescriptionFingerprint.Of(Field with { Operations = [.. Field.Operations!.Select(item => item with { Unit = "%" })] })
        ];
        Check(moved.All(item => item != print) && moved.Distinct(StringComparer.Ordinal).Count() == moved.Length,
            "A change to reads, applicability, asset types, classification, external sources or units must change the fingerprint.");

        Console.WriteLine("Adapter asset types, per-type reads and class applicability are checked.");
    }

    // Every way a description can be ambiguous is refused by the Gateway, with the reason in words.
    private static void DescriptionProblems()
    {
        var tooMany = Field with
        {
            AssetTypes = [.. Enumerable.Range(0, AdapterDescriptionCheck.MaximumAssetTypes + 1)
                .Select(index => new AdapterAssetType("kind." + index, AdapterAssetNoun.Well))]
        };
        Refused(tooMany, "at most");
        Refused(Field with { AssetTypes = [.. Field.AssetTypes!, Field.AssetTypes![1]] }, "more than once");
        Refused(Field with { AssetTypes = [Field.AssetTypes![0] with { Noun = new AdapterAssetNoun("well", " ") }, Field.AssetTypes[1]] }, "plural");
        Refused(Field with { AssetTypes = [Field.AssetTypes![0]] }, "not one of the declared asset types");
        Refused(Field with { GroupingFields = [new DiscoveryField("lift", "Lift type", AsAttribute: false)] }, "does not keep as an attribute");
        Refused(Field with { AssetTypes = [Field.AssetTypes![0] with { Classification = Lift with { Classes = [] } }, Field.AssetTypes[1]] }, "between 1 and");
        Refused(Field with
        {
            AssetTypes = [Field.AssetTypes![0] with { Classification = Lift with { Classes = [.. Lift.Classes, Lift.Classes[0]] } }, Field.AssetTypes[1]]
        }, "more than once");
        Refused(WithReads(Current("current.tank-temp", "TankTemp", TankKind) with { AppliesTo = ["rod"] }), "has no classification");
        Refused(WithReads(Current("current.casing", "Casing", WellKind) with { AppliesTo = ["plunger"] }), "distinct classes");
        Refused(WithReads(Current("current.casing", "Casing", WellKind) with { AppliesTo = [] }), "distinct classes");
        Refused(WithReads(Current("current.casing", "Casing", WellKind) with { AppliesTo = ["rod", "rod"] }), "distinct classes");
        Refused(WithReads(Current("current.stroke-rate-2", "StrokeRate", WellKind)), "disagree");

        // An adapter that declares no asset types keeps working: one type per resource kind its reads are on.
        var undeclared = Field with { AssetTypes = null, Operations = [Current("current.oil-rate", "OilRate", WellKind)] };
        Check(AdapterDescriptionCheck.Problems(undeclared).Count == 0 &&
              undeclared.AuthoringAssetTypes().Single() is { ResourceKind: WellKind, Classification: null },
            "An adapter without declared asset types must get one type per read resource kind, with no classification.");

        // The Gateway itself refuses to start with such a description.
        try
        {
            _ = new AdapterCatalog(new SimulatedCygNetClient(new HttpClient()), [new AdapterRegistration(tooMany, [])]);
        }
        catch (InvalidOperationException error) when (error.Message.Contains($"'{Key}'", StringComparison.Ordinal)) { return; }
        throw new InvalidOperationException("The Gateway accepted an adapter whose description has problems.");
    }

    private static AdapterDescriptor WithReads(params AdapterOperationDescriptor[] extra) => Field with { Operations = [.. Field.Operations!, .. extra] };

    private static void Refused(AdapterDescriptor descriptor, string reason)
    {
        var problems = AdapterDescriptionCheck.Problems(descriptor);
        Check(problems.Any(problem => problem.Contains(reason, StringComparison.Ordinal)),
            $"Expected a description problem mentioning \"{reason}\"; got: " + (problems.Count == 0 ? "none" : string.Join(" | ", problems)));
    }

    private static AdapterOperationDescriptor Current(string key, string quantity, string kind) =>
        EngineeringOperationSchemas.Current(key, quantity, "Test read.", quantity, kind, null, "UTC", "Source quality", 6);

    private static LogicDataRequirement Input(string quantity) => new(quantity, "well", quantity, "Current", null, null, false, null, null);

    private static void Check(bool valid, string message) { if (!valid) throw new InvalidOperationException(message); }
}
