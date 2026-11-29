using System.Text.Json;
using WellSiteAutoPilot.Application.Logic;
using WellSiteAutoPilot.Application.Logic.Rules;
using WellSiteAutoPilot.Application.Security;
using WellSiteAutoPilot.Failures;
using WellSiteAutoPilot.IntegrationGateway.Adapters;



/// <summary>Every registered catalogue sample must be a working module: valid, quiet, and proven by its own scenarios.</summary>
internal static class GuidedModuleSampleChecks
{
    private sealed record Saved(string Name, List<Named> Values, List<Named> Settings, string ExpectedOutcome,
        string? ExpectedSetpoint, decimal? ExpectedValue);

    private sealed record Named(string Name, decimal Value);

    public static async Task RunAsync()
    {
        var web = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        var providers = new GuidedProviderCatalogue(new AdapterCatalogueChecks.Gateway(new AdapterCatalog().List()));
        var available = (await providers.ListAsync()).Select(provider => provider.AdapterKey).ToArray();
        if (GuidedModuleSamples.List().Count != GuidedModuleSamples.Registered.Count || GuidedModuleSamples.Registered.Count == 0)
            throw new InvalidOperationException("Every registered sample must load.");
        if (GuidedModuleSamples.Registered.Distinct(StringComparer.Ordinal).Count() != GuidedModuleSamples.Registered.Count)
            throw new InvalidOperationException("Sample ids must be unique.");

        foreach (var sample in GuidedModuleSamples.List())
        {
            var id = sample.Info.Id;
            if (new[] { sample.Info.Title, sample.Info.Summary, sample.Info.AdapterKey, sample.Info.Category }.Any(string.IsNullOrWhiteSpace) ||
                sample.Info.Showcases.Count == 0 || sample.Info.Limitations.Count == 0 ||
                !available.Contains(sample.Info.AdapterKey))
                throw new InvalidOperationException(id + ": the catalogue entry is incomplete.");

            LogicModuleManifestFor(sample, out var manifest);
            if (manifest.RequiredAdapterKey != sample.Info.AdapterKey || manifest.DisplayName != sample.Info.Title)
                throw new InvalidOperationException(id + ": the manifest must match its catalogue entry.");

            var content = new GuidedModuleDraftContent(manifest, RulesJson: sample.RulesJson, ScenariosJson: sample.ScenariosJson);
            GuidedRulesDraft.Validate(content);
            var inputs = manifest.DataRequirements.Select(input => new RulesInput(input.Name, input.CanonicalUnit)).ToArray();
            if (RulesDiagnostics.Analyze(sample.RulesJson, inputs).Diagnostics.Count != 0)
                throw new InvalidOperationException(id + ": the rules must have no diagnostics.");
            var definition = RulesDefinition.Parse(sample.RulesJson);
            await RulesPackageBuilder.BuildAsync(manifest, definition);

            var saved = JsonSerializer.Deserialize<List<Saved>>(sample.ScenariosJson, web)!;
            if (saved.Count == 0 || saved.Any(item => string.IsNullOrWhiteSpace(item.ExpectedOutcome)))
                throw new InvalidOperationException(id + ": every scenario needs an expected outcome.");
            var names = inputs.Select(input => input.Name).ToArray();
            var cases = saved.Select(item => new RulesCase(item.Name, item.Values.ToDictionary(v => v.Name, v => v.Value),
                item.Settings.ToDictionary(s => s.Name, s => s.Value), item.ExpectedOutcome)).ToArray();
            GuidedRulesCases.Run(definition, names, cases);
            foreach (var (item, scenario) in saved.Zip(cases))
            {
                var run = RulesEngine.Run(definition, scenario.Values, scenario.Settings);
                if (item.ExpectedSetpoint is { } setpoint && run.Proposal?.Setpoint != setpoint)
                    throw new InvalidOperationException(id + ": '" + item.Name + "' proposed the wrong setpoint.");
                if (item.ExpectedValue is { } value && run.Proposal?.SuggestedValue != value)
                    throw new InvalidOperationException(id + ": '" + item.Name + "' proposed " + run.Proposal?.SuggestedValue + " not " + value + ".");
            }

            // Starting twice gives two independent drafts; the saved content is the bundle's and runs through the rules preview.
            var repository = new MemoryDrafts();
            var service = new GuidedModuleDraftService(repository, TimeProvider.System, null!, null!, null!, providers);
            var subject = new AccessSubject(Guid.NewGuid());
            var actor = new SecurityActorContext(subject.UserId, "sample-check", null);
            var first = await service.StartSampleAsync(id, subject, actor);
            var second = await service.StartSampleAsync(id, subject, actor);
            if (first.Id == second.Id || first.Content.Manifest.ModuleId == second.Content.Manifest.ModuleId ||
                !first.Content.Manifest.ModuleId.StartsWith(manifest.ModuleId, StringComparison.Ordinal))
                throw new InvalidOperationException(id + ": each start needs its own module id.");
            var stored = await service.GetAsync(first.Id, subject);
            if (stored.Revision != 1 || stored.Content.RulesJson != sample.RulesJson || stored.Content.ScenariosJson != sample.ScenariosJson ||
                stored.Content.Manifest.DataRequirements.Count != manifest.DataRequirements.Count)
                throw new InvalidOperationException(id + ": a started draft must hold the sample content.");
            foreach (var (item, scenario) in saved.Zip(cases))
            {
                var preview = await service.PreviewRulesAsync(stored.Id, stored.Revision, scenario.Values, scenario.Settings, subject);
                if (preview.OutcomeCode != item.ExpectedOutcome)
                    throw new InvalidOperationException(id + ": '" + item.Name + "' differs in the rules preview.");
            }
        }

        try
        {
            GuidedModuleSamples.Find("no-such-sample");
            throw new InvalidOperationException("An unknown sample was found.");
        }
        catch (WellSiteAutoPilotException ex) when (ex.Code == "GUIDED_SAMPLE_NOT_FOUND")
        {
        }

        Console.WriteLine("Guided module samples passed: " + GuidedModuleSamples.Registered.Count +
            " registered, all valid with no diagnostics, every saved scenario proven and each start independent.");
    }

    private static void LogicModuleManifestFor(GuidedModuleSample sample, out WellSiteAutoPilot.Domain.Logic.LogicModuleManifest manifest)
    {
        using var source = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(sample.ManifestJson));
        manifest = LogicModuleManifestReader.ReadDraftAsync(source).GetAwaiter().GetResult();
    }

    private sealed class MemoryDrafts : IGuidedModuleDraftRepository
    {
        private readonly Dictionary<Guid, GuidedModuleDraft> items = [];

        public Task AddOwnedAsync(GuidedModuleDraft draft, AccessSubject subject, SecurityActorContext actor, CancellationToken cancellationToken = default)
        {
            items[draft.Id] = draft;
            return Task.CompletedTask;
        }

        public Task<GuidedModuleDraft?> FindOwnedAsync(Guid id, AccessSubject subject, CancellationToken cancellationToken = default) =>
            Task.FromResult(items.GetValueOrDefault(id));

        public Task<IReadOnlyList<GuidedModuleDraft>> ListOwnedAsync(AccessSubject subject, int offset, int limit, string? adapterKey = null,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task UpdateOwnedAsync(GuidedModuleDraft draft, int expectedRevision, AccessSubject subject, SecurityActorContext actor,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task DeleteOwnedAsync(GuidedModuleDraft draft, int expectedRevision, AccessSubject subject, SecurityActorContext actor,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<GuidedModuleReviewItem>> ListPendingSubmissionsAsync(AccessSubject subject, int offset, int limit,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<GuidedModuleReviewSnapshot?> FindSubmissionAsync(Guid id, int revision, AccessSubject subject,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<GuidedModuleSubmissionReceipt> SubmitOwnedAsync(GuidedModuleDraft draft, GuidedModuleSubmission submission,
            AccessSubject subject, SecurityActorContext actor, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }
}
