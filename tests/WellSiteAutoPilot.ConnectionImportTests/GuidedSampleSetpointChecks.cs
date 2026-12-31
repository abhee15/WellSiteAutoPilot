using System.Text.Json;
using WellSiteAutoPilot.Application.Logic;
using WellSiteAutoPilot.Application.Security;
using WellSiteAutoPilot.Failures;
using WellSiteAutoPilot.Integration.Contracts.Providers;
using WellSiteAutoPilot.IntegrationGateway.Adapters;

/// <summary>
/// Gap 43: a sample is written for one controller, so where it reads a setpoint (group, ordinal, element, unit) is a suggestion
/// the author confirms or changes on start. The catalogue lists each setpoint a sample reads, a start puts the author's
/// choices on the new draft without renaming anything its rules read, and a choice the server could not read is refused
/// before any draft is made.
/// </summary>
internal static class GuidedSampleSetpointChecks
{
    private sealed record Saved(string Name, List<Named> Values, List<Named> Settings, string ExpectedOutcome,
        List<Text>? TextSettings = null, Dictionary<string, string>? PreviousState = null);

    private sealed record Named(string Name, decimal Value);

    private sealed record Text(string Name, string Value);

    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    public static async Task RunAsync()
    {
        CatalogueListsEverySetpoint();
        SampleCommandsAreInTheForeSiteCatalogue();

        var providers = new GuidedProviderCatalogue(new AdapterCatalogueChecks.Gateway(new AdapterCatalog().List()));
        var repository = new GuidedModuleSampleChecks.MemoryDrafts();
        var service = new GuidedModuleDraftService(repository, null!, null!, null!, providers, CodeBuild.Builder);
        var subject = new AccessSubject(Guid.NewGuid());
        var actor = new SecurityActorContext(subject.UserId, "sample-setpoint-check", null);
        var sample = GuidedModuleSamples.Find("vsd-target-fillage");
        var suggested = sample.Setpoints.ToDictionary(item => item.InputId);
        Expect(suggested.Keys.Order(StringComparer.Ordinal).SequenceEqual(["in-max-spm", "in-min-spm", "in-target-fillage"]),
            "The speed window sample must list its three setpoints.");
        Expect(suggested["in-min-spm"] is { Name: "MinSpm", Group: "SetPoints", Ordinal: null, ElementId: "VFDMinSPM", Unit: "SPM" },
            "A listed setpoint carries the name its rules use and the sample's suggestion.");

        // The author's controller keeps two of them elsewhere; the third keeps the sample's suggestion.
        var started = await service.StartSampleAsync(sample.Info.Id, subject, actor,
        [
            new("in-min-spm", " GLCtlParms ", null, " SloSpeed ", " SPM "),
            new("in-max-spm", "VSD_SPEED_CFG_2", 1, "Sec4ScaSpd", "Hz")
        ]);
        var inputs = started.Content.Manifest.DataRequirements.ToDictionary(input => input.Id);
        Expect(inputs["in-min-spm"] is { Quantity: "GLCtlParms:SloSpeed", CanonicalUnit: "SPM", Alias: "MinSpm" },
            "A chosen setpoint is read from the author's group and element, in their unit, under its own name.");
        Expect(inputs["in-max-spm"] is { Quantity: "VSD_SPEED_CFG_2#1:Sec4ScaSpd", CanonicalUnit: "Hz", Alias: "MaxSpm" },
            "A chosen ordinal is kept.");
        Expect(inputs["in-target-fillage"] is { Quantity: "SetPoints:IdealPF", CanonicalUnit: "%" },
            "A setpoint the author left alone keeps the sample's suggestion.");
        using (var source = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(sample.ManifestJson)))
        {
            var original = await LogicModuleManifestReader.ReadDraftAsync(source);
            var others = original.DataRequirements.Where(input => !suggested.ContainsKey(input.Id)).ToArray();
            Expect(others.Length > 0 && others.All(input => inputs[input.Id] is var kept && (kept.Quantity, kept.CanonicalUnit, kept.Alias, kept.RequiredCapability, kept.Access) ==
                (input.Quantity, input.CanonicalUnit, input.Alias, input.RequiredCapability, input.Access)), "Inputs that are not setpoints are untouched.");
        }
        Expect(started.Content.RulesJson == sample.RulesJson && started.Content.ScenariosJson == sample.ScenariosJson,
            "Moving a setpoint changes nothing in the rules or the saved scenarios.");

        // Its rules read the same names, so every saved scenario still gives its outcome.
        var saved = JsonSerializer.Deserialize<List<Saved>>(sample.ScenariosJson, Web)!;
        foreach (var scenario in saved.Where(item => item.PreviousState is null))
        {
            var preview = await service.PreviewRulesAsync(started.Id, started.Revision, scenario.Values.ToDictionary(v => v.Name, v => v.Value),
                scenario.Settings.ToDictionary(s => s.Name, s => s.Value), subject,
                textSettings: scenario.TextSettings?.ToDictionary(s => s.Name, s => s.Value));
            Expect(preview.OutcomeCode == scenario.ExpectedOutcome, $"'{scenario.Name}' differs after moving the setpoints.");
        }

        var before = (await repository.ListOwnedAsync(subject, 0, 100)).Count;
        foreach (var (choices, code) in new (GuidedSampleSetpointChoice[] Choices, string Code)[]
        {
            ([new("in-avg-fillage", "SetPoints", null, "IdealPF", "%")], "GUIDED_SAMPLE_SETPOINT_UNKNOWN"),
            ([new("no-such-input", "SetPoints", null, "IdealPF", "%")], "GUIDED_SAMPLE_SETPOINT_UNKNOWN"),
            ([new("in-min-spm", "GLCtlParms", null, "SloSpeed", "SPM"), new("in-min-spm", "SetPoints", null, "VFDMinSPM", "SPM")],
                "GUIDED_SAMPLE_SETPOINT_DUPLICATE"),
            ([new("in-min-spm", "SetPoints#1", null, "VFDMinSPM", "SPM")], "MODULE_DATA_SETPOINT_QUANTITY_INVALID"),
            ([new("in-min-spm", "SetPoints", null, "VFD:MinSPM", "SPM")], "MODULE_DATA_SETPOINT_QUANTITY_INVALID"),
            ([new("in-min-spm", "SetPoints", -1, "VFDMinSPM", "SPM")], "MODULE_DATA_SETPOINT_QUANTITY_INVALID"),
            ([new("in-min-spm", "", null, "VFDMinSPM", "SPM")], "MODULE_DATA_SETPOINT_QUANTITY_INVALID"),
            ([new("in-min-spm", "GLCtlParms", null, "SloSpeed", "  ")], "MODULE_DATA_SETPOINT_UNIT_REQUIRED")
        })
        {
            try
            {
                await service.StartSampleAsync(sample.Info.Id, subject, actor, choices);
                throw new InvalidOperationException("A start with an unusable setpoint choice was accepted (" + code + ").");
            }
            catch (WellSiteAutoPilotException exception) when (exception.Code == code && exception.Kind == FailureKind.Validation)
            {
            }
        }
        Expect((await repository.ListOwnedAsync(subject, 0, 100)).Count == before, "A refused start makes no draft.");

        UnnamedSetpointKeepsItsName();
        Console.WriteLine("Sample setpoint checks passed: each start can say where the controller keeps the sample's setpoints.");
    }

    /// <summary>A command a sample names must be one ForeSite sends, and the setpoint group of the basic setpoints sample must name all three, or Autonomous mode is refused for it.</summary>
    private static void SampleCommandsAreInTheForeSiteCatalogue()
    {
        foreach (var sample in GuidedModuleSamples.List())
        {
            using var rules = JsonDocument.Parse(sample.RulesJson);
            var named = rules.RootElement.GetProperty("rules").EnumerateArray()
                .SelectMany(rule => (IEnumerable<JsonElement>)(rule.TryGetProperty("group", out var group) && group.ValueKind == JsonValueKind.Object
                    ? group.GetProperty("members").EnumerateArray().ToArray()
                    : rule.TryGetProperty("recommend", out var recommend) && recommend.ValueKind == JsonValueKind.Object ? [recommend] : []))
                .Where(member => member.TryGetProperty("command", out var command) && command.ValueKind == JsonValueKind.String)
                .Select(member => member.GetProperty("command").GetString()!)
                .Distinct(StringComparer.Ordinal).ToArray();
            foreach (var command in named)
                Expect(WellSiteAutoPilot.Integration.ForeSite.ForeSiteSetpointWriter.CommandOf(command) is not null,
                    $"Sample {sample.Info.Id} names the command {command}, which ForeSite does not send.");
            if (sample.Info.Id == "auc-basic-setpoints")
                Expect(named.Order(StringComparer.Ordinal).SequenceEqual(["SET_HiLim", "SET_POLoadSP", "SET_VFDMinSPM"]),
                    "The basic setpoints sample must name a command for each setpoint it changes.");
        }
    }

    /// <summary>Every sample lists exactly the setpoints its manifest reads, in manifest order, each with a unit.</summary>
    private static void CatalogueListsEverySetpoint()
    {
        var listedAny = false;
        foreach (var sample in GuidedModuleSamples.List())
        {
            using var source = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(sample.ManifestJson));
            var manifest = LogicModuleManifestReader.ReadDraftAsync(source).GetAwaiter().GetResult();
            var expected = manifest.DataRequirements
                .Where(input => input.RequiredCapability == AdapterReadRules.EngineeringSetpointCapability)
                .Select(input => (input.Id, input.Name, input.Quantity, input.CanonicalUnit)).ToArray();
            var listed = sample.Setpoints
                .Select(item => (item.InputId, item.Name, new SetpointQuantity(item.Group, item.Ordinal, item.ElementId).ToString(), (string?)item.Unit))
                .ToArray();
            Expect(listed.SequenceEqual(expected), sample.Info.Id + ": the catalogue must list every setpoint the sample reads.");
            Expect(sample.Setpoints.All(item => !string.IsNullOrWhiteSpace(item.Unit)), sample.Info.Id + ": every listed setpoint has a unit.");
            listedAny |= listed.Length > 0;
        }
        Expect(listedAny, "At least one sample reads a setpoint, so the start choices are exercised.");
    }

    /// <summary>An input named by its quantity keeps that name as an alias when it moves, so its rules still read it.</summary>
    private static void UnnamedSetpointKeepsItsName()
    {
        var sample = GuidedModuleSamples.Find("auc-basic-setpoints");
        using var source = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(sample.ManifestJson));
        var manifest = LogicModuleManifestReader.ReadDraftAsync(source).GetAwaiter().GetResult();
        var target = manifest.DataRequirements.First(input => input.RequiredCapability == AdapterReadRules.EngineeringSetpointCapability);
        var unnamed = manifest with
        {
            DataRequirements = manifest.DataRequirements.Select(input => input.Id == target.Id ? input with { Alias = null } : input).ToArray()
        };
        var moved = GuidedSampleSetpoints.Apply(unnamed, [new(target.Id, "GLCtlParms", 2, "HiLim", "lb")])
            .DataRequirements.Single(input => input.Id == target.Id);
        Expect(moved is { Quantity: "GLCtlParms#2:HiLim", CanonicalUnit: "lb" } && moved.Name == target.Quantity,
            "An unnamed setpoint keeps the name it had before it moved.");
        Expect(ReferenceEquals(GuidedSampleSetpoints.Apply(manifest, null), manifest) && ReferenceEquals(GuidedSampleSetpoints.Apply(manifest, []), manifest),
            "A start with no choices keeps the sample as it is.");
    }

    private static void Expect(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
