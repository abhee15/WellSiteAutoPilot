using System.Text.Json;
using System.Text.Json.Nodes;
using WellSiteAutoPilot.Application.Logic;
using WellSiteAutoPilot.Application.Logic.Rules;
using WellSiteAutoPilot.Application.Security;
using WellSiteAutoPilot.Domain.Logic;
using WellSiteAutoPilot.Failures;
using WellSiteAutoPilot.IntegrationGateway.Adapters;
using WellSiteAutoPilot.ModuleSdk.Rules;

/// <summary>
/// An author can try changes before saving them, and a try on unsaved changes gives exactly what the same try gives once
/// those changes are saved: the typed preview and Run all, for every sample, after two kinds of change to its rules.
/// Unsaved changes are refused exactly where Save refuses them, and trying them never saves anything.
/// </summary>
internal static class GuidedRulesUnsavedPreviewChecks
{
    private sealed record Saved(string Name, List<Named> Values, List<Named> Settings, List<Text>? TextValues = null,
        List<Text>? TextSettings = null, Dictionary<string, string>? PreviousState = null, string? ExpectedOutcome = null);

    private sealed record Named(string Name, decimal Value);

    private sealed record Text(string Name, string Value);

    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    public static async Task RunAsync()
    {
        var providers = new GuidedProviderCatalogue(new AdapterCatalogueChecks.Gateway(new AdapterCatalog().List()));
        var catalog = new Catalog();
        var service = new GuidedModuleDraftService(new GuidedModuleSampleChecks.MemoryDrafts(), null!, null!, catalog, providers, CodeBuild.Builder);
        var subject = new AccessSubject(Guid.NewGuid());
        var actor = new SecurityActorContext(subject.UserId, "unsaved-preview-check", null);
        var runs = 0;
        var changed = 0;

        foreach (var sample in GuidedModuleSamples.List())
        {
            var saved = JsonSerializer.Deserialize<List<Saved>>(sample.ScenariosJson, Web)!;
            var cases = saved.Select(ToCase).ToArray();
            foreach (var (change, edit) in Changes)
            {
                var draft = await service.StartSampleAsync(sample.Info.Id, subject, actor);
                var unsaved = draft.Content with { RulesJson = edit(sample.RulesJson), ScenariosJson = null };
                var label = sample.Info.Id + " (" + change + ")";

                // The try on unsaved changes, then the same try once they are saved.
                var before = new List<string>();
                foreach (var item in saved)
                    before.Add(Json(await Preview(service, draft, item, subject, unsaved)));
                var checkedBefore = Json(await service.CheckRulesCasesAsync(draft.Id, draft.Revision, cases, subject, unsaved));
                var stored = await service.GetAsync(draft.Id, subject);
                if (stored.Revision != draft.Revision || stored.Content.RulesJson != sample.RulesJson)
                    throw new InvalidOperationException(label + ": trying unsaved changes must not save them.");
                var original = new List<string>();
                foreach (var item in saved)
                    original.Add(Json(await Preview(service, draft, item, subject, null)));

                var edited = await service.EditAsync(draft.Id, draft.Revision, unsaved, subject, actor);
                for (var index = 0; index < saved.Count; index++)
                {
                    var after = Json(await Preview(service, edited, saved[index], subject, null));
                    if (after != before[index])
                        throw new InvalidOperationException(label + ": '" + saved[index].Name +
                            "' gives a different result on unsaved changes than after saving them.\nUnsaved: " + before[index] + "\nSaved:   " + after);
                    if (after != original[index]) changed++;
                    runs++;
                }

                if (Json(await service.CheckRulesCasesAsync(edited.Id, edited.Revision, cases, subject)) != checkedBefore)
                    throw new InvalidOperationException(label + ": Run all gives a different report on unsaved changes than after saving them.");
            }
        }

        // The changes really ran: a try on unsaved changes is not quietly the saved rules.
        if (changed == 0)
            throw new InvalidOperationException("No change to a sample's rules changed a result, so the unsaved content was not what ran.");

        await RefusesLikeSaveAsync(service, catalog, subject, actor);
        Console.WriteLine($"Guided unsaved preview checks passed: {runs} tries on unsaved changes matched the same tries after saving ({changed} of them changed by the edit), Run all matched, and unsaved changes were refused where Save refuses them.");
    }

    /// <summary>Each change is valid rules that decides differently from the sample.</summary>
    private static readonly (string Name, Func<string, string> Edit)[] Changes =
    [
        ("a rule that always decides goes first", rules =>
        {
            var node = JsonNode.Parse(rules)!.AsObject();
            node["rules"]!.AsArray().Insert(0, new JsonObject
            {
                ["id"] = "UnsavedFirst",
                ["when"] = "true",
                ["reason"] = "A change that is not saved yet decides first.",
                ["outcomeCode"] = "UNSAVED_FIRST",
                ["title"] = null,
                ["recommend"] = null,
            });
            return node.ToJsonString();
        }),
        ("the rules are tried in the opposite order", rules =>
        {
            var node = JsonNode.Parse(rules)!.AsObject();
            var reversed = node["rules"]!.AsArray().Select(item => item!.DeepClone()).Reverse().ToArray();
            node["rules"] = new JsonArray(reversed);
            return node.ToJsonString();
        }),
    ];

    /// <summary>
    /// Unsaved changes are checked exactly as Save checks them, so a try refuses what Save refuses, with the same code:
    /// another provider, broken rules, a revision someone else replaced, and a version that is already approved.
    /// </summary>
    private static async Task RefusesLikeSaveAsync(GuidedModuleDraftService service, Catalog catalog, AccessSubject subject,
        SecurityActorContext actor)
    {
        var sample = GuidedModuleSamples.Find("vsd-target-fillage");
        var item = JsonSerializer.Deserialize<List<Saved>>(sample.ScenariosJson, Web)![0];
        var draft = await service.StartSampleAsync(sample.Info.Id, subject, actor);
        var other = (await new GuidedProviderCatalogue(new AdapterCatalogueChecks.Gateway(new AdapterCatalog().List())).ListAsync())
            .First(provider => provider.AdapterKey != draft.Content.Manifest.RequiredAdapterKey).AdapterKey;
        var broken = JsonNode.Parse(sample.RulesJson)!.AsObject();
        broken["rules"]!.AsArray()[0]!["when"] = "NoSuchInput > 1";

        var refusals = new (string Name, GuidedModuleDraftContent Content, int Revision)[]
        {
            ("another provider", draft.Content with
            {
                Manifest = draft.Content.Manifest with { RequiredAdapterKey = other }, ScenariosJson = null,
            }, draft.Revision),
            ("broken rules", draft.Content with { RulesJson = broken.ToJsonString(), ScenariosJson = null }, draft.Revision),
            ("a replaced revision", draft.Content with { ScenariosJson = null }, draft.Revision + 1),
        };
        foreach (var (name, content, revision) in refusals)
        {
            var save = await CodeOf(() => service.EditAsync(draft.Id, revision, content, subject, actor));
            var tried = await CodeOf(() => Preview(service, draft with { Revision = revision }, item, subject, content));
            var checkedCode = await CodeOf(() => service.CheckRulesCasesAsync(draft.Id, revision, [ToCase(item)], subject, content));
            if (save is null || tried != save || checkedCode != save)
                throw new InvalidOperationException("Unsaved changes with " + name + " must be refused as Save refuses them: Save " +
                    (save ?? "accepted") + ", preview " + (tried ?? "accepted") + ", Run all " + (checkedCode ?? "accepted") + ".");
        }

        // An approved version cannot change, so its unsaved changes cannot be tried; its saved revision still can.
        catalog.Installed = (draft.Content.Manifest.ModuleId, draft.Content.Manifest.Version);
        var installed = await CodeOf(() => Preview(service, draft, item, subject, draft.Content with { ScenariosJson = null }));
        var installedSave = await CodeOf(() => service.EditAsync(draft.Id, draft.Revision, draft.Content, subject, actor));
        if (installed is null || installed != installedSave)
            throw new InvalidOperationException("An approved version's unsaved changes must be refused as Save refuses them.");
        await Preview(service, draft, item, subject, null);
        catalog.Installed = null;

        var stored = await service.GetAsync(draft.Id, subject);
        if (stored.Revision != draft.Revision || stored.Content != draft.Content)
            throw new InvalidOperationException("A refused try must leave the saved draft as it was.");
    }

    private static Task<RulesRunResult> Preview(GuidedModuleDraftService service, GuidedModuleDraft draft, Saved item,
        AccessSubject subject, GuidedModuleDraftContent? unsaved) =>
        service.PreviewRulesAsync(draft.Id, draft.Revision,
            item.Values.ToDictionary(value => value.Name, value => value.Value, StringComparer.Ordinal),
            item.Settings.ToDictionary(value => value.Name, value => value.Value, StringComparer.Ordinal), subject,
            item.TextValues?.ToDictionary(value => value.Name, value => value.Value, StringComparer.Ordinal),
            item.TextSettings?.ToDictionary(value => value.Name, value => value.Value, StringComparer.Ordinal),
            previousState: item.PreviousState, unsaved: unsaved);

    private static RulesCase ToCase(Saved item) =>
        new(item.Name, item.Values.ToDictionary(value => value.Name, value => value.Value, StringComparer.Ordinal),
            item.Settings.ToDictionary(value => value.Name, value => value.Value, StringComparer.Ordinal), item.ExpectedOutcome,
            TextValues: item.TextValues?.ToDictionary(value => value.Name, value => value.Value, StringComparer.Ordinal),
            TextSettings: item.TextSettings?.ToDictionary(value => value.Name, value => value.Value, StringComparer.Ordinal),
            PreviousState: item.PreviousState);

    private static string Json<T>(T value) => JsonSerializer.Serialize(value, Web);

    private static async Task<string?> CodeOf(Func<Task> attempt)
    {
        try
        {
            await attempt();
            return null;
        }
        catch (WellSiteAutoPilotException error)
        {
            return error.Code;
        }
    }

    /// <summary>A catalogue with nothing approved, or one approved version when a check needs it.</summary>
    internal sealed class Catalog : ILogicModuleCatalogRepository
    {
        public (string ModuleId, string Version)? Installed { get; set; }

        public Task<InstalledLogicModule?> GetAsync(string moduleId, string version, CancellationToken cancellationToken = default) =>
            Task.FromResult(Installed == (moduleId, version)
                ? new InstalledLogicModule(Guid.NewGuid(), moduleId, version, moduleId, "check", default, default, "{}",
                    string.Empty, default, true, DateTimeOffset.UnixEpoch)
                : null);

        public Task<InstalledLogicModule> RegisterAuthorizedAsync(InstalledLogicModule logicModule, AccessSubject subject,
            SecurityActorContext actor, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<IReadOnlyCollection<InstalledLogicModule>> ListAsync(string? moduleId, int limit, int offset = 0,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task AddAsync(InstalledLogicModule logicModule, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }
}
