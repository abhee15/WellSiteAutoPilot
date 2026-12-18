using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using NJsonSchema;
using WellSiteAutoPilot.Application.Logic;
using WellSiteAutoPilot.Application.Logic.Projects;
using WellSiteAutoPilot.Domain.Logic;
using WellSiteAutoPilot.Failures;
using WellSiteAutoPilot.Integration.Contracts.Providers;
using WellSiteAutoPilot.Tests.Shared;

namespace WellSiteAutoPilot.ExecutionContractV2Tests;

/// <summary>
/// The module project format (ADR-013): what the app downloads, the CLI checks and an import reads. Every shipped sample must
/// survive download and import unchanged and byte for byte; a project is checked as strictly as a saved draft; the adapter
/// it was written against decides whether an installation can take it back; and the published schema describes exactly what
/// the writer writes.
/// </summary>
internal static class ModuleProjectChecks
{
    private static readonly JsonSerializerOptions ManifestJson = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() }
    };

    private static readonly ModuleProjectAdapter ForeSite =
        new("foresite", 1, "ForeSite", [new AdapterExternalSource("well-tests", "Well tests")]);

    public static async Task RunAsync()
    {
        await SamplesRoundTripAsync();
        await NormalizesWhatAnEditorChangesAsync();
        await SourceHintsAsync();
        await CodeProjectsAsync();
        await RejectionsAsync();
        Compatibility();
        await AdapterStubAsync();
        await UnservedInputsAsync();
        await SchemaDescribesTheWriterAsync();
        Console.WriteLine("Module project checks passed.");
    }

    private static async Task SamplesRoundTripAsync()
    {
        foreach (var sample in GuidedModuleSamples.List())
        {
            var content = await SampleContentAsync(sample);
            var adapter = ForeSite with { Key = content.Manifest.RequiredAdapterKey! };
            var written = ModuleProjectFormat.Write(new ModuleProject(adapter, ModuleProjectDefinitionKind.Rules, content, [], []));
            Expect(written.Select(entry => entry.Path).SequenceEqual(
                    [ModuleProjectFormat.ProjectFileName, ModuleProjectFormat.ManifestFileName, ModuleProjectFormat.RulesFileName,
                        ModuleProjectFormat.ScenariosFileName]),
                $"{sample.Info.Id}: a rules project is the project file, the manifest, the rules and the scenarios, in that order.");
            Expect(written.All(entry => Encoding.UTF8.GetString(entry.Content.Span) is var text && !text.Contains('\r') && text.EndsWith('\n')),
                $"{sample.Info.Id}: project files use \"\\n\" and end with one.");

            var read = await ModuleProjectFormat.ReadAsync(written);
            Expect(read.Definition == ModuleProjectDefinitionKind.Rules && read.Adapter.Key == adapter.Key &&
                   read.Adapter.DescriptionVersion == adapter.DescriptionVersion && read.Adapter.DisplayName == adapter.DisplayName &&
                   read.Adapter.ExternalSources.SequenceEqual(adapter.ExternalSources) && read.Ignored.Count == 0 && read.CodeFiles.Count == 0,
                $"{sample.Info.Id}: the project reads back as the rules project it was written as.");
            Expect(JsonNode.DeepEquals(Manifest(read.Content.Manifest), Manifest(content.Manifest)),
                $"{sample.Info.Id}: the manifest reads back unchanged.");
            Expect(JsonNode.DeepEquals(JsonNode.Parse(read.Content.RulesJson!), JsonNode.Parse(sample.RulesJson)) &&
                   JsonNode.DeepEquals(JsonNode.Parse(read.Content.ScenariosJson!), JsonNode.Parse(sample.ScenariosJson)),
                $"{sample.Info.Id}: the rules and scenarios read back unchanged.");
            Expect(Same(written, ModuleProjectFormat.Write(read)), $"{sample.Info.Id}: writing what was read gives the same bytes.");
        }

        // A draft that has a manifest and nothing else yet is still a project.
        var bare = await SampleContentAsync(GuidedModuleSamples.Find("vsd-target-fillage")) with { RulesJson = null, ScenariosJson = null };
        var files = ModuleProjectFormat.Write(new ModuleProject(ForeSite, ModuleProjectDefinitionKind.Rules, bare, [], []));
        Expect(files.Count == 2, "A draft without rules writes only the project file and the manifest.");
        var back = await ModuleProjectFormat.ReadAsync(files);
        Expect(back.Content.RulesJson is null && back.Content.ScenariosJson is null, "A project without rules reads back without rules.");
    }

    // Offline authors edit in their own tools: a byte order mark, Windows line endings, indentation and extra files are normal.
    private static async Task NormalizesWhatAnEditorChangesAsync()
    {
        var written = await RulesProjectAsync();
        var edited = written.Select(entry => entry.Path switch
            {
                ModuleProjectFormat.ManifestFileName => entry with { Content = Encoding.UTF8.GetBytes("\uFEFF" + Encoding.UTF8.GetString(entry.Content.Span)) },
                ModuleProjectFormat.RulesFileName => entry with { Content = Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(entry.Content.Span).Replace("\n", "\r\n", StringComparison.Ordinal)) },
                ModuleProjectFormat.ScenariosFileName => entry with { Content = Encoding.UTF8.GetBytes(JsonNode.Parse(entry.Content.Span)!.ToJsonString()) },
                _ => entry
            })
            .Append(new ModuleProjectEntry("README.md", "# Notes\n"u8.ToArray()))
            .Append(new ModuleProjectEntry("adapter/foresite_stub.py", "# generated\n"u8.ToArray()))
            .Append(new ModuleProjectEntry("code/ignored.cs", "// not a code project\n"u8.ToArray()))
            .ToArray();
        var read = await ModuleProjectFormat.ReadAsync(edited);
        Expect(read.Ignored.SequenceEqual(["README.md", "adapter/foresite_stub.py", "code/ignored.cs"]),
            "Files a project does not use are listed back, sorted, and a rules project does not read code/.");
        Expect(Same(written, ModuleProjectFormat.Write(read)), "A project edited in another editor writes back in the canonical form.");
    }

    private static async Task SourceHintsAsync()
    {
        var content = await SampleContentAsync(GuidedModuleSamples.Find("vsd-target-fillage"));
        var input = content.Manifest.DataRequirements.First().Id;
        var hinted = content with { SourceHints = [new GuidedSourceHint(input, "well-tests")] };
        var written = ModuleProjectFormat.Write(new ModuleProject(ForeSite, ModuleProjectDefinitionKind.Rules, hinted, [], []));
        var read = await ModuleProjectFormat.ReadAsync(written);
        Expect(read.Content.SourceHints is [var hint] && hint == new GuidedSourceHint(input, "well-tests"),
            "An input read from an external source keeps that source through download and import.");

        var unknown = Edit(written, ModuleProjectFormat.ProjectFileName, project => project["sourceHints"]![0]!["externalSource"] = "scada");
        await RejectAsync(unknown, "GUIDED_SOURCE_HINT_INVALID", ModuleProjectFormat.ProjectFileName + ": ");
    }

    private static async Task CodeProjectsAsync()
    {
        LogicModuleManifest manifest;
        await using (var source = File.OpenRead(Path.Combine(AppContext.BaseDirectory, "module-project", "dotnet.manifest.json")))
            manifest = await LogicModuleManifestReader.ReadAsync(source);
        ModuleProjectEntry[] code =
        [
            new("code/WellInputCheck/EntryPoint.cs", "// entry point\n"u8.ToArray()),
            new("code/WellInputCheck/WellInputCheck.csproj", "<Project />\n"u8.ToArray())
        ];
        var project = new ModuleProject(ForeSite, ModuleProjectDefinitionKind.Code, new GuidedModuleDraftContent(manifest), code, []);
        var written = ModuleProjectFormat.Write(project);
        var read = await ModuleProjectFormat.ReadAsync(written.Append(new ModuleProjectEntry("README.md", "# Notes\n"u8.ToArray())).ToArray());
        Expect(read.Definition == ModuleProjectDefinitionKind.Code && read.CodeFiles.Select(file => file.Path).SequenceEqual(code.Select(file => file.Path)) &&
               read.Ignored.SequenceEqual(["README.md"]) && read.Content.RulesJson is null,
            "A code project reads back with its source files under code/.");
        Expect(Same(written, ModuleProjectFormat.Write(read)), "A code project writes back the same bytes.");

        await RejectAsync(written.Where(entry => !entry.Path.StartsWith(ModuleProjectFormat.CodeFolder, StringComparison.Ordinal)).ToArray(),
            "MODULE_PROJECT_INVALID");
        var rulesSample = GuidedModuleSamples.Find("vsd-target-fillage");
        await RejectAsync(written.Append(new ModuleProjectEntry(ModuleProjectFormat.RulesFileName, Encoding.UTF8.GetBytes(rulesSample.RulesJson))).ToArray(),
            "MODULE_PROJECT_INVALID");
        // A contract-only draft manifest has no runnable entry point, so it is not a code module, whichever check says so first.
        var draft = (await SampleContentAsync(rulesSample)).Manifest;
        await RejectAsync(Replace(written, ModuleProjectFormat.ManifestFileName, JsonSerializer.SerializeToUtf8Bytes(draft, ManifestJson)),
            "MODULE_PROJECT_INVALID", ModuleProjectFormat.ManifestFileName, anyCode: true);
    }

    private static async Task RejectionsAsync()
    {
        var project = await RulesProjectAsync();
        var without = (string path) => project.Where(entry => entry.Path != path).ToArray();

        await RejectAsync(without(ModuleProjectFormat.ProjectFileName), "MODULE_PROJECT_INVALID");
        await RejectAsync(without(ModuleProjectFormat.ManifestFileName), "MODULE_PROJECT_INVALID");
        await RejectAsync(project.Append(new ModuleProjectEntry("../outside.json", "{}"u8.ToArray())).ToArray(), "MODULE_PROJECT_INVALID");
        await RejectAsync(project.Append(new ModuleProjectEntry("adapter\\stub.py", "#"u8.ToArray())).ToArray(), "MODULE_PROJECT_INVALID");
        await RejectAsync(project.Append(new ModuleProjectEntry("adapter/CON.py", "#"u8.ToArray())).ToArray(), "MODULE_PROJECT_INVALID");
        await RejectAsync(project.Append(new ModuleProjectEntry("MODULE.RULES.JSON", "{}"u8.ToArray())).ToArray(), "MODULE_PROJECT_INVALID");

        // A newer format is named as such even when it carries fields this version has never heard of.
        await RejectAsync(Edit(project, ModuleProjectFormat.ProjectFileName, file =>
        {
            file["projectFormat"] = 2;
            file["layout"] = "v2";
        }), "MODULE_PROJECT_FORMAT_UNSUPPORTED");
        await RejectAsync(Edit(project, ModuleProjectFormat.ProjectFileName, file => file["notes"] = "x"), "MODULE_PROJECT_INVALID");
        await RejectAsync(Edit(project, ModuleProjectFormat.ProjectFileName, file => file.Remove("adapter")), "MODULE_PROJECT_INVALID");
        await RejectAsync(Edit(project, ModuleProjectFormat.ProjectFileName, file => file["adapter"]!["descriptionVersion"] = 0), "MODULE_PROJECT_INVALID");
        await RejectAsync(Edit(project, ModuleProjectFormat.ProjectFileName, file => file["adapter"]!["key"] = " "), "MODULE_PROJECT_INVALID");
        await RejectAsync(Edit(project, ModuleProjectFormat.ProjectFileName, file => file["definition"] = "Spreadsheet"), "MODULE_PROJECT_INVALID");
        await RejectAsync(Edit(project, ModuleProjectFormat.ProjectFileName, file => file["adapter"]!["externalSources"] = new JsonArray(
            new JsonObject { ["key"] = "a", ["displayName"] = "A" }, new JsonObject { ["key"] = "a", ["displayName"] = "A again" })), "MODULE_PROJECT_INVALID");
        await RejectAsync(Replace(project, ModuleProjectFormat.ProjectFileName,
            """{"projectFormat":1,"adapter":{"key":"foresite","descriptionVersion":1,"displayName":"ForeSite","externalSources":[]},"definition":"Rules","definition":"Code"}"""u8.ToArray()),
            "MODULE_PROJECT_INVALID");
        await RejectAsync(Replace(project, ModuleProjectFormat.ProjectFileName, "[]"u8.ToArray()), "MODULE_PROJECT_INVALID");

        // The manifest must be written for the project's adapter, and a rules project's manifest must stay a draft contract.
        await RejectAsync(Edit(project, ModuleProjectFormat.ManifestFileName, manifest => manifest["requiredAdapterKey"] = "cygnet"), "MODULE_PROJECT_INVALID");
        await RejectAsync(Edit(project, ModuleProjectFormat.ManifestFileName, manifest => manifest["entryPoint"] = "Sample.Entry"),
            "GUIDED_CONTRACT_INVALID", ModuleProjectFormat.ManifestFileName + ": ");
        await RejectAsync(Edit(project, ModuleProjectFormat.ManifestFileName, manifest => manifest.Remove("moduleId")),
            "MODULE_PROJECT_INVALID", ModuleProjectFormat.ManifestFileName);

        await RejectAsync(Replace(project, ModuleProjectFormat.RulesFileName, "{ not json"u8.ToArray()), "MODULE_PROJECT_INVALID", ModuleProjectFormat.RulesFileName);
        await RejectAsync(Replace(project, ModuleProjectFormat.RulesFileName, new byte[ModuleProjectFormat.MaximumRulesFileBytes + 1]), "MODULE_PROJECT_INVALID");
        await RejectAsync(Replace(project, ModuleProjectFormat.ScenariosFileName, "{}"u8.ToArray()),
            "GUIDED_SCENARIOS_INVALID", ModuleProjectFormat.ScenariosFileName + ": ");
        await RejectAsync(without(ModuleProjectFormat.RulesFileName), "GUIDED_SCENARIOS_INVALID", ModuleProjectFormat.ScenariosFileName + ": ");
        await RejectAsync(Enumerable.Range(0, ModuleProjectFormat.MaximumEntries).Select(index => new ModuleProjectEntry($"notes/{index}.md", "#"u8.ToArray()))
            .Concat(project).ToArray(), "MODULE_PROJECT_INVALID");
    }

    private static void Compatibility()
    {
        var rule = new AdapterReadRule("foresite", "Well", new HashSet<string>(StringComparer.Ordinal));
        GuidedProviderOption[] installed = [new("foresite", "ForeSite", [], [new AdapterAssetReads(new AdapterAssetType("Well", AdapterAssetNoun.Well), rule)], DescriptionVersion: 2)];

        Expect(ModuleProjectFormat.RequireInstalled(ForeSite, installed) == installed[0], "An older description imports against a newer adapter.");
        Expect(ModuleProjectFormat.RequireInstalled(ForeSite with { Key = "ForeSite", DescriptionVersion = 2 }, installed) == installed[0],
            "The same description imports, and adapter keys compare without letter case as the catalogue does.");
        Reject(() => ModuleProjectFormat.RequireInstalled(ForeSite with { DescriptionVersion = 3 }, installed), "MODULE_PROJECT_ADAPTER_NEWER");
        Reject(() => ModuleProjectFormat.RequireInstalled(ForeSite with { Key = "cygnet", DisplayName = "CygNet" }, installed),
            "MODULE_PROJECT_ADAPTER_NOT_INSTALLED");
        Expect(new AdapterDescriptor("x", "X", "X", 1, [], []).DescriptionVersion == 1,
            "An adapter that never set its description version is at version 1.");
        // The descriptor travels Gateway -> Server as JSON: an older Gateway that sends no version reads as version 1, and a
        // raised version survives the trip.
        var wire = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        var older = JsonSerializer.Deserialize<AdapterDescriptor>(
            """{"key":"old","displayName":"Old","description":"d","settingsVersion":1,"fields":[],"capabilities":[]}""", wire)!;
        var raised = new AdapterDescriptor("x", "X", "X", 1, [], [], DescriptionVersion: 3);
        Expect(older.DescriptionVersion == 1 &&
               JsonSerializer.Deserialize<AdapterDescriptor>(JsonSerializer.Serialize(raised, wire), wire)!.DescriptionVersion == 3,
            "The description version must survive the Gateway's JSON, and default to 1 when an older Gateway leaves it out.");
    }

    private static readonly AdapterAssetClassification WellTypes = new("wellType", "Well type",
        [new AdapterAssetClass("RRL", "RRL"), new AdapterAssetClass("ESP", "ESP")]);

    private static readonly AdapterReadRule ForeSiteReads = new("foresite", "Well",
        new HashSet<string>(["RunTimeYesterday", "CyclesYesterday"], StringComparer.Ordinal),
        [new StructuredCurrentRead("SurfaceCard", "engineering.structured", "foresite.surface-card/v1")],
        ServesDailyQuantities: true, HistoryQuantities: new HashSet<string>(["PumpFillage"], StringComparer.Ordinal),
        ServesSetpoints: true, Classification: WellTypes,
        Applicability: [new AdapterReadApplicability(AdapterReadRules.EngineeringHistoryCapability, "PumpFillage",
            new HashSet<string>(["RRL"], StringComparer.Ordinal))],
        QuantityNames: [new(AdapterReadRules.EngineeringDailyCapability, "[A-Z][A-Za-z]{0,15}")],
        DailyQuantities: new HashSet<string>(["CyclesToday"], StringComparer.Ordinal),
        AlarmQuantities: new HashSet<string>(["ActiveAlarmCount"], StringComparer.Ordinal));

    // A second asset type with no classification, so the stub's handling of several types is covered.
    private static readonly AdapterReadRule PadReads = new("foresite", "Pad", new HashSet<string>(["PadPressure"], StringComparer.Ordinal));

    private static readonly AdapterAssetReads[] ForeSiteTypes =
    [
        new(new AdapterAssetType("Well", AdapterAssetNoun.Well, WellTypes), ForeSiteReads),
        new(new AdapterAssetType("Pad", new AdapterAssetNoun("pad", "pads")), PadReads)
    ];

    // The generated stub travels with the project, reads back as it was written, and must belong to the project's adapter.
    private static async Task AdapterStubAsync()
    {
        var content = await SampleContentAsync(GuidedModuleSamples.Find("vsd-target-fillage"));
        var type = ModuleProjectAssetType.From(ForeSiteTypes[0]);
        var round = type.ToRule("foresite");
        Expect(round.ResourceKind == "Well" && round.CurrentQuantities.SetEquals(ForeSiteReads.CurrentQuantities) &&
               round.HistoryQuantities!.SetEquals(ForeSiteReads.HistoryQuantities!) && round.WellTestQuantities!.Count == 0 &&
               round.StructuredCurrentReads!.SequenceEqual(ForeSiteReads.StructuredCurrentReads!) && round.ServesDailyQuantities &&
               round.ServesSetpoints && !round.ServesAlarmCounts && !round.ServesNamedPoints && round.Classification == WellTypes &&
               round.QuantityNames!.SequenceEqual(ForeSiteReads.QuantityNames!) && round.DailyQuantities!.SetEquals(["CyclesToday"]) &&
               round.AlarmQuantities!.SetEquals(["ActiveAlarmCount"]) &&
               round.ServesDaily("OilVolume", AdapterReadRules.EngineeringDailyCapability) &&
               !round.ServesDaily("oilVolume", AdapterReadRules.EngineeringDailyCapability) &&
               round.AppliesToClass(AdapterReadRules.EngineeringHistoryCapability, "PumpFillage", "RRL") &&
               !round.AppliesToClass(AdapterReadRules.EngineeringHistoryCapability, "PumpFillage", "ESP"),
            "The stub's asset type must give back the read rule it was made from, with its classification and applicability.");
        Expect(type.Reads.CurrentQuantities.SequenceEqual(["CyclesYesterday", "RunTimeYesterday"]),
            "The stub lists reads in a fixed order, so the same descriptor always gives the same file.");
        var unclassified = ModuleProjectAssetType.From(ForeSiteTypes[1]).ToRule("foresite");
        Expect(unclassified.Classification is null && unclassified.Applicability is null && unclassified.ResourceKind == "Pad",
            "An asset type without a classification reads back without one.");

        var provider = new GuidedProviderOption("foresite", "ForeSite", ForeSite.ExternalSources, ForeSiteTypes, 1);
        var written = ModuleProjectFormat.Write(ModuleProject.FromDraft(content, provider));
        Expect(written.Select(entry => entry.Path).SequenceEqual(
                [ModuleProjectFormat.ProjectFileName, ModuleProjectFormat.AdapterFileName, ModuleProjectFormat.ManifestFileName,
                    ModuleProjectFormat.RulesFileName, ModuleProjectFormat.ScenariosFileName]),
            "A downloaded draft carries its adapter stub right after the project file.");
        Expect(Same([written[1]], [ModuleProjectFormat.WriteAdapterStub(ModuleProjectAdapterStub.From(provider))]),
            "A project's stub is the same file modules/authoring/adapters holds for that adapter.");
        var read = await ModuleProjectFormat.ReadAsync(written);
        Expect(read.AdapterAssetTypes is { Count: 2 } types && types[0].Classification is { AttributeKey: "wellType", Label: "Well type" } classification &&
               classification.Classes.SequenceEqual(WellTypes.Classes) && types[1].Classification is null &&
               read.Ignored.Count == 0 && Same(written, ModuleProjectFormat.Write(read)),
            "A project with a stub reads back with every asset type and writes the same bytes.");

        await RejectAsync(Edit(written, ModuleProjectFormat.AdapterFileName, stub => stub["adapter"]!["key"] = "cygnet"),
            "MODULE_PROJECT_INVALID", ModuleProjectFormat.AdapterFileName);
        await RejectAsync(Edit(written, ModuleProjectFormat.AdapterFileName, stub => stub["adapter"]!["descriptionVersion"] = 2),
            "MODULE_PROJECT_INVALID", ModuleProjectFormat.AdapterFileName);
        await RejectAsync(Edit(written, ModuleProjectFormat.AdapterFileName, stub => Type(stub, 0)["reads"]!["writes"] = true),
            "MODULE_PROJECT_INVALID", ModuleProjectFormat.AdapterFileName);
        await RejectAsync(Edit(written, ModuleProjectFormat.AdapterFileName, stub => Type(stub, 0)["reads"]!["currentQuantities"] = new JsonArray(" ")),
            "MODULE_PROJECT_INVALID", ModuleProjectFormat.AdapterFileName);
        await RejectAsync(Edit(written, ModuleProjectFormat.AdapterFileName, stub => stub.Remove("assetTypes")),
            "MODULE_PROJECT_INVALID", ModuleProjectFormat.AdapterFileName);
        await RejectAsync(Replace(written, ModuleProjectFormat.AdapterFileName, "[]"u8.ToArray()),
            "MODULE_PROJECT_INVALID", ModuleProjectFormat.AdapterFileName);
        // Asset types: at least one, each once; classes named once; applicability only names classes of its own type's classification.
        await RejectAsync(Edit(written, ModuleProjectFormat.AdapterFileName, stub => stub["assetTypes"] = new JsonArray()),
            "MODULE_PROJECT_INVALID", ModuleProjectFormat.AdapterFileName);
        await RejectAsync(Edit(written, ModuleProjectFormat.AdapterFileName, stub => stub["assetTypes"]!.AsArray().Add(Type(stub, 0).DeepClone())),
            "MODULE_PROJECT_INVALID", ModuleProjectFormat.AdapterFileName);
        await RejectAsync(Edit(written, ModuleProjectFormat.AdapterFileName, stub => Type(stub, 0).Remove("classification")),
            "MODULE_PROJECT_INVALID", ModuleProjectFormat.AdapterFileName);
        await RejectAsync(Edit(written, ModuleProjectFormat.AdapterFileName, stub => Type(stub, 0)["classification"] = null),
            "MODULE_PROJECT_INVALID", ModuleProjectFormat.AdapterFileName);
        await RejectAsync(Edit(written, ModuleProjectFormat.AdapterFileName,
                stub => Type(stub, 0)["reads"]!["applicability"]![0]!["classes"] = new JsonArray("PCP")),
            "MODULE_PROJECT_INVALID", ModuleProjectFormat.AdapterFileName);
        await RejectAsync(Edit(written, ModuleProjectFormat.AdapterFileName,
                stub => Type(stub, 0)["classification"]!["classes"]!.AsArray().Add(Type(stub, 0)["classification"]!["classes"]![0]!.DeepClone())),
            "MODULE_PROJECT_INVALID", ModuleProjectFormat.AdapterFileName);
        await RejectAsync(Edit(written, ModuleProjectFormat.AdapterFileName, stub => Type(stub, 1)["noun"]!["plural"] = " "),
            "MODULE_PROJECT_INVALID", ModuleProjectFormat.AdapterFileName);
        // A reading family must be a pattern the app can check, and an older stub without the family lists is not trusted.
        await RejectAsync(Edit(written, ModuleProjectFormat.AdapterFileName,
                stub => Type(stub, 0)["reads"]!["quantityNames"]![0]!["pattern"] = "[A-Z"),
            "MODULE_PROJECT_INVALID", ModuleProjectFormat.AdapterFileName);
        await RejectAsync(Edit(written, ModuleProjectFormat.AdapterFileName,
                stub => Type(stub, 0)["reads"]!["quantityNames"]![0]!["pattern"] = new string('a', AdapterQuantityNames.MaximumPatternLength + 1)),
            "MODULE_PROJECT_INVALID", ModuleProjectFormat.AdapterFileName);
        await RejectAsync(Edit(written, ModuleProjectFormat.AdapterFileName, stub => Type(stub, 0)["reads"]!.AsObject().Remove("quantityNames")),
            "MODULE_PROJECT_INVALID", ModuleProjectFormat.AdapterFileName);
        await RejectAsync(Edit(written, ModuleProjectFormat.AdapterFileName, stub => Type(stub, 0)["reads"]!.AsObject().Remove("dailyQuantities")),
            "MODULE_PROJECT_INVALID", ModuleProjectFormat.AdapterFileName);
    }

    private static JsonObject Type(JsonObject stub, int index) => stub["assetTypes"]![index]!.AsObject();

    // Offline, the stub's reads decide which inputs the adapter cannot serve, with the reason a live test gives.
    private static async Task UnservedInputsAsync()
    {
        var content = await SampleContentAsync(GuidedModuleSamples.Find("vsd-target-fillage"));
        var project = new ModuleProject(ForeSite, ModuleProjectDefinitionKind.Rules, content, [], []);
        var inputs = content.Manifest.DataRequirements.Select(input => input.Id).ToArray();

        var none = new AdapterReadRule("foresite", "Well", new HashSet<string>(StringComparer.Ordinal));
        var unserved = ModuleProjectFormat.UnservedInputs(project, [none]);
        Expect(unserved.Select(input => input.InputId).SequenceEqual(inputs) &&
               unserved.All(input => input.Reason == GuidedInputSupport.QuantityUnregistered && input.Explanation.Length > 0),
            "An adapter that reads nothing serves none of the inputs, listed in manifest order.");

        var hinted = project with { Content = content with { SourceHints = [new GuidedSourceHint(inputs[0], "well-tests")] } };
        Expect(ModuleProjectFormat.UnservedInputs(hinted, [none]).Select(input => input.InputId).SequenceEqual(inputs.Skip(1)),
            "An input read from an external source is not the adapter's to serve.");

        var other = new AdapterReadRule("cygnet", "Facility", new HashSet<string>(StringComparer.Ordinal));
        Expect(ModuleProjectFormat.UnservedInputs(project, [other]).All(input => input.Reason == GuidedInputSupport.AdapterMismatch),
            "A rule for another adapter serves nothing a manifest written for ForeSite asks for.");

        // An input is served when any asset type serves it; an unserved one carries the first asset type's reason.
        var full = ShippedReadRules.Find("foresite")!;
        var alone = ModuleProjectFormat.UnservedInputs(project, [full]);
        Expect(alone.Count < inputs.Length &&
               ModuleProjectFormat.UnservedInputs(project, [none with { ResourceKind = "Pad" }, full]).SequenceEqual(alone) &&
               ModuleProjectFormat.UnservedInputs(project, [full, none with { ResourceKind = "Pad" }]).SequenceEqual(alone),
            "Another asset type that serves nothing must not take away what one asset type serves.");
        Expect(ModuleProjectFormat.UnservedInputs(project, [none, other]).All(input => input.Reason == GuidedInputSupport.QuantityUnregistered),
            "An input no asset type serves carries the first asset type's reason.");
        var refused = false;
        try { ModuleProjectFormat.UnservedInputs(project, []); }
        catch (ArgumentException) { refused = true; }
        Expect(refused, "An adapter with no asset types cannot judge a project.");
    }

    // The schema is built beside the reader from the same limits; validating a project file that uses every field proves it
    // lists every field the writer writes, and an unknown field must fail it as it fails the reader.
    private static async Task SchemaDescribesTheWriterAsync()
    {
        var schema = await JsonSchema.FromJsonAsync(ModuleProjectFormat.Schema().ToJsonString());
        var content = await SampleContentAsync(GuidedModuleSamples.Find("vsd-target-fillage"));
        content = content with { SourceHints = [new GuidedSourceHint(content.Manifest.DataRequirements.First().Id, "well-tests")] };
        var file = ModuleProjectFormat.Write(new ModuleProject(ForeSite, ModuleProjectDefinitionKind.Rules, content, [], []))[0];
        var text = Encoding.UTF8.GetString(file.Content.Span);
        var errors = schema.Validate(text);
        Expect(errors.Count == 0, "The written project file must match the published schema: " + string.Join("; ", errors.Select(error => error.Path + " " + error.Kind)));

        var extra = JsonNode.Parse(text)!.AsObject();
        extra["notes"] = "x";
        Expect(schema.Validate(extra.ToJsonString()).Count > 0, "The schema must refuse a field the reader refuses.");
        Expect(ModuleProjectFormat.Schema()["$id"]!.GetValue<string>() == ModuleProjectFormat.SchemaId, "The schema carries its own id.");
    }

    private static async Task<IReadOnlyList<ModuleProjectEntry>> RulesProjectAsync() =>
        ModuleProjectFormat.Write(new ModuleProject(ForeSite, ModuleProjectDefinitionKind.Rules,
            await SampleContentAsync(GuidedModuleSamples.Find("vsd-target-fillage")), [], []));

    private static async Task<GuidedModuleDraftContent> SampleContentAsync(GuidedModuleSample sample)
    {
        await using var source = new MemoryStream(Encoding.UTF8.GetBytes(sample.ManifestJson));
        return new GuidedModuleDraftContent(await LogicModuleManifestReader.ReadDraftAsync(source), RulesJson: sample.RulesJson,
            ScenariosJson: sample.ScenariosJson);
    }

    private static JsonNode Manifest(LogicModuleManifest manifest) => JsonSerializer.SerializeToNode(manifest, ManifestJson)!;

    private static bool Same(IReadOnlyList<ModuleProjectEntry> first, IReadOnlyList<ModuleProjectEntry> second) =>
        first.Count == second.Count && first.Zip(second).All(pair =>
            pair.First.Path == pair.Second.Path && pair.First.Content.Span.SequenceEqual(pair.Second.Content.Span));

    private static ModuleProjectEntry[] Replace(IReadOnlyList<ModuleProjectEntry> project, string path, byte[] content) =>
        project.Select(entry => entry.Path == path ? entry with { Content = content } : entry).ToArray();

    private static ModuleProjectEntry[] Edit(IReadOnlyList<ModuleProjectEntry> project, string path, Action<JsonObject> edit)
    {
        var node = JsonNode.Parse(project.Single(entry => entry.Path == path).Content.Span)!.AsObject();
        edit(node);
        return Replace(project, path, Encoding.UTF8.GetBytes(node.ToJsonString()));
    }

    private static async Task RejectAsync(IReadOnlyList<ModuleProjectEntry> project, string code, string? detailStart = null, bool anyCode = false)
    {
        try
        {
            await ModuleProjectFormat.ReadAsync(project);
        }
        catch (WellSiteAutoPilotException ex)
        {
            Expect(anyCode || ex.Code == code, $"Expected {code}, got {ex.Code}: {ex.SafeDetail}");
            Expect(detailStart is null || ex.SafeDetail.StartsWith(detailStart, StringComparison.Ordinal),
                $"Expected the problem to name {detailStart}: {ex.SafeDetail}");
            return;
        }
        throw new InvalidOperationException($"A project that should fail with {code} was read.");
    }

    private static void Reject(Action action, string code)
    {
        try
        {
            action();
        }
        catch (WellSiteAutoPilotException ex)
        {
            Expect(ex.Code == code, $"Expected {code}, got {ex.Code}: {ex.SafeDetail}");
            return;
        }
        throw new InvalidOperationException($"Expected {code}.");
    }

    private static void Expect(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
