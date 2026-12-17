using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using WellSiteAutoPilot.Application.Logic;
using WellSiteAutoPilot.Application.Logic.Rules;
using WellSiteAutoPilot.Application.Security;
using WellSiteAutoPilot.Failures;
using WellSiteAutoPilot.IntegrationGateway.Adapters;

/// <summary>
/// The rules preview reads a previous run the way a saved scenario does (P244): the state a preview leaves, handed back
/// as the previous state, is what the next run sees, and a previous state the module does not declare is refused.
/// Every registered sample is tried, so a sample that later remembers values is covered without a new check.
/// </summary>
internal static class GuidedRulesPreviewStateChecks
{
    private sealed record Saved(string Name, List<Named> Values, List<Named> Settings, List<Text>? TextSettings = null,
        Dictionary<string, string>? PreviousState = null, Dictionary<string, string>? ExpectedState = null, string? ExpectedOutcome = null);

    private sealed record Named(string Name, decimal Value);

    private sealed record Text(string Name, string Value);

    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    public static async Task RunAsync()
    {
        var providers = new GuidedProviderCatalogue(new AdapterCatalogueChecks.Gateway(new AdapterCatalog().List()));
        var service = new GuidedModuleDraftService(new GuidedModuleSampleChecks.MemoryDrafts(), TimeProvider.System, null!, null!, null!, providers);
        var subject = new AccessSubject(Guid.NewGuid());
        var actor = new SecurityActorContext(subject.UserId, "preview-state-check", null);
        var chained = 0;

        foreach (var sample in GuidedModuleSamples.List())
        {
            var id = sample.Info.Id;
            var draft = await service.StartSampleAsync(id, subject, actor);
            var definition = RulesDefinition.Parse(sample.RulesJson);
            var guarded = definition.Rules.Where(rule => rule.OncePer is not null).Select(rule => rule.Id).ToHashSet(StringComparer.Ordinal);
            foreach (var scenario in JsonSerializer.Deserialize<List<Saved>>(sample.ScenariosJson, Web)!)
            {
                var values = scenario.Values.ToDictionary(item => item.Name, item => item.Value, StringComparer.Ordinal);
                var settings = scenario.Settings.ToDictionary(item => item.Name, item => item.Value, StringComparer.Ordinal);
                var text = scenario.TextSettings?.ToDictionary(item => item.Name, item => item.Value, StringComparer.Ordinal);
                var run = await service.PreviewRulesAsync(draft.Id, draft.Revision, values, settings, subject, textSettings: text,
                    previousState: scenario.PreviousState);

                // A saved scenario and the preview agree, previous state included, and the preview returns the state the run leaves.
                if (scenario.ExpectedOutcome is { } expected && run.OutcomeCode != expected)
                    throw new InvalidOperationException(id + ": '" + scenario.Name + "' gives " + run.OutcomeCode + " in the preview, not " + expected + ".");
                if (run.State is null)
                    throw new InvalidOperationException(id + ": the preview must return the state the run leaves.");
                if (scenario.ExpectedState is { } wanted && wanted.Any(pair => !run.State.TryGetValue(pair.Key, out var actual) || actual != pair.Value))
                    throw new InvalidOperationException(id + ": '" + scenario.Name + "' leaves a different state in the preview.");

                // A once-a-day rule that decided records the day, and the next run, given that state, does not decide it again.
                if (run.RuleId is not { } ruleId || !guarded.Contains(ruleId) || scenario.PreviousState is not null) continue;
                if (!run.State.TryGetValue(RulesEngine.OncePerPrefix + ruleId, out var day) ||
                    day != GuidedRulesCases.ScenarioContext.EvaluationTimeUtc.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture))
                    throw new InvalidOperationException(id + ": '" + scenario.Name + "' must record the day its once-a-day rule decided.");
                var next = await service.PreviewRulesAsync(draft.Id, draft.Revision, values, settings, subject, textSettings: text,
                    previousState: run.State);
                if (next.RuleId == ruleId)
                    throw new InvalidOperationException(id + ": '" + scenario.Name + "' decided its once-a-day rule twice in one day.");
                var fresh = await service.PreviewRulesAsync(draft.Id, draft.Revision, values, settings, subject, textSettings: text);
                if (fresh.RuleId != ruleId)
                    throw new InvalidOperationException(id + ": without a previous state the run is the first of its day.");
                chained++;
            }
        }

        if (chained == 0)
            throw new InvalidOperationException("At least one sample must prove a previous state through the rules preview.");

        await RefusesAsync(service, subject, actor, new Dictionary<string, string> { ["Ghost"] = "1" }, "is not a state item");
        await RefusesAsync(service, subject, actor, new Dictionary<string, string> { [RulesEngine.OncePerPrefix + "CyclesReduceMax"] = null! },
            "Give a value");
        await RefusesAsync(service, subject, actor, new Dictionary<string, string> { [RulesEngine.OncePerPrefix + "CyclesHold"] = "2000-01-01" },
            "is not a state item");
        await DeclaredStateAsync(service, subject, actor);
        Console.WriteLine($"Guided rules preview state checks passed: {chained} once-a-day decision(s) carried to the next run through the preview, a declared state read only when the sample gives it, undeclared and empty previous state refused.");
    }

    /// <summary>
    /// A rule that reads a declared state decides only when the sample gives that state, and the state it leaves comes
    /// back in the preview, so an author can test previous() and hasPrevious() without a live run.
    /// </summary>
    private static async Task DeclaredStateAsync(GuidedModuleDraftService service, AccessSubject subject, SecurityActorContext actor)
    {
        var sample = GuidedModuleSamples.Find("cygnet-low-fillage-review");
        var draft = await service.StartSampleAsync(sample.Info.Id, subject, actor);
        var rules = JsonNode.Parse(sample.RulesJson)!.AsObject();
        rules["state"] = new JsonArray(new JsonObject { ["name"] = "Streak", ["kind"] = "number" });
        rules["rules"]!.AsArray().Insert(0, new JsonObject
        {
            ["id"] = "Repeat",
            ["when"] = "hasPrevious(Streak)",
            ["reason"] = "The previous run left a streak.",
            ["outcomeCode"] = "PUMP_FILLAGE_REPEAT",
            ["title"] = null,
            ["recommend"] = null,
            ["set"] = new JsonObject { ["Streak"] = "previous(Streak) + 1" },
        });
        draft = await service.CreateAsync(draft.Content with { RulesJson = rules.ToJsonString() }, subject, actor);
        var values = new Dictionary<string, decimal>(StringComparer.Ordinal) { ["Fillage"] = 82.5m };
        var settings = new Dictionary<string, decimal>(StringComparer.Ordinal);

        var first = await service.PreviewRulesAsync(draft.Id, draft.Revision, values, settings, subject);
        if (first.RuleId == "Repeat" || first.State?.ContainsKey("Streak") == true)
            throw new InvalidOperationException("A rule that reads a previous state decided on a sample with no previous state.");
        var next = await service.PreviewRulesAsync(draft.Id, draft.Revision, values, settings, subject,
            previousState: new Dictionary<string, string> { ["Streak"] = "2" });
        if (next.RuleId != "Repeat" || next.State is null || !next.State.TryGetValue("Streak", out var streak) || streak != "3")
            throw new InvalidOperationException("Given a previous state, the rule that reads it must decide and leave the state it sets.");
    }

    /// <summary>A previous state that names something the module does not keep, or gives no value, is refused before the run.</summary>
    private static async Task RefusesAsync(GuidedModuleDraftService service, AccessSubject subject, SecurityActorContext actor,
        IReadOnlyDictionary<string, string> previous, string message)
    {
        var sample = GuidedModuleSamples.Find("vsd-target-fillage");
        var draft = await service.StartSampleAsync(sample.Info.Id, subject, actor);
        var scenario = JsonSerializer.Deserialize<List<Saved>>(sample.ScenariosJson, Web)![0];
        try
        {
            await service.PreviewRulesAsync(draft.Id, draft.Revision,
                scenario.Values.ToDictionary(item => item.Name, item => item.Value, StringComparer.Ordinal),
                scenario.Settings.ToDictionary(item => item.Name, item => item.Value, StringComparer.Ordinal), subject,
                textSettings: scenario.TextSettings?.ToDictionary(item => item.Name, item => item.Value, StringComparer.Ordinal),
                previousState: previous);
            throw new InvalidOperationException("The preview accepted a previous state it must refuse: " + string.Join(", ", previous.Keys) + ".");
        }
        catch (WellSiteAutoPilotException error) when (error.Code == GuidedRulesCases.ValuesInvalid &&
            error.Kind == FailureKind.Validation && error.Message.Contains(message, StringComparison.Ordinal))
        {
        }
    }
}
