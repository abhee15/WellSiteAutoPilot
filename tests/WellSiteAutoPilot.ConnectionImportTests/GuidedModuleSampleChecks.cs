using System.Text.Json;
using WellSiteAutoPilot.Application.Logic;
using WellSiteAutoPilot.Application.Logic.Rules;
using WellSiteAutoPilot.Application.Security;
using WellSiteAutoPilot.Failures;
using WellSiteAutoPilot.IntegrationGateway.Adapters;
using WellSiteAutoPilot.ModuleSdk.Rules;



/// <summary>Every registered catalogue sample must be a working module: valid, quiet, and proven by its own scenarios.</summary>
internal static class GuidedModuleSampleChecks
{
    private sealed record Saved(string Name, List<Named> Values, List<Named> Settings, string ExpectedOutcome,
        string? ExpectedSetpoint, decimal? ExpectedValue, Dictionary<string, decimal>? ExpectedGroup, List<Text>? TextSettings = null, List<Named>? ExpectedMembers = null,
        Dictionary<string, string>? PreviousState = null, string? ExpectedGroupStatus = null, Dictionary<string, string>? ExpectedState = null);

    private sealed record Named(string Name, decimal Value);

    private sealed record Text(string Name, string Value);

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
            var inputs = manifest.DataRequirements.Select(RulesInput.From).ToArray();
            if (RulesDiagnostics.Analyze(sample.RulesJson, inputs).Diagnostics.Count != 0)
                throw new InvalidOperationException(id + ": the rules must have no diagnostics.");
            var definition = RulesDefinition.Parse(sample.RulesJson);
            await RulesPackageBuilder.BuildAsync(manifest, definition);

            var saved = JsonSerializer.Deserialize<List<Saved>>(sample.ScenariosJson, web)!;
            if (saved.Count == 0 || saved.Any(item => string.IsNullOrWhiteSpace(item.ExpectedOutcome)))
                throw new InvalidOperationException(id + ": every scenario needs an expected outcome.");
            var cases = saved.Select(item => new RulesCase(item.Name, item.Values.ToDictionary(v => v.Name, v => v.Value),
                item.Settings.ToDictionary(s => s.Name, s => s.Value), item.ExpectedOutcome,
                TextSettings: item.TextSettings?.ToDictionary(s => s.Name, s => s.Value), PreviousState: item.PreviousState,
                ExpectedGroupStatus: item.ExpectedGroupStatus, ExpectedGroup: item.ExpectedGroup, ExpectedState: item.ExpectedState)).ToArray();
            GuidedRulesCases.Run(definition, inputs, cases);
            foreach (var (item, scenario) in saved.Zip(cases))
            {
                var run = RulesEngine.Run(definition, GuidedRulesCases.InputValues(inputs, scenario.Values, scenario.TextValues),
                    GuidedRulesCases.SettingValues(scenario.Settings, scenario.TextSettings), GuidedRulesCases.ContextOf(definition, scenario));
                if (item.ExpectedSetpoint is { } setpoint && run.Proposal?.Setpoint != setpoint)
                    throw new InvalidOperationException(id + ": '" + item.Name + "' proposed the wrong setpoint.");
                if (item.ExpectedValue is { } value && run.Proposal?.SuggestedValue != value)
                    throw new InvalidOperationException(id + ": '" + item.Name + "' proposed " + run.Proposal?.SuggestedValue + " not " + value + ".");
                if (item.ExpectedMembers is { } members &&
                    !members.Select(m => (m.Name, m.Value)).SequenceEqual((run.Group?.Members ?? []).Select(m => (m.Setpoint, m.SuggestedValue))))
                    throw new InvalidOperationException(id + ": '" + item.Name + "' proposed the wrong group members.");
            }

            // Starting twice gives two independent drafts; the saved content is the bundle's and runs through the rules preview.
            var repository = new MemoryDrafts();
            var service = new GuidedModuleDraftService(repository, null!, null!, null!, providers, CodeBuild.Builder);
            var subject = new AccessSubject(Guid.NewGuid());
            var actor = new SecurityActorContext(subject.UserId, "sample-check", null);
            var first = await service.StartSampleAsync(id, subject, actor);
            var second = await service.StartSampleAsync(id, subject, actor);
            if (first.Id == second.Id || first.Content.Manifest.ModuleId == second.Content.Manifest.ModuleId)
                throw new InvalidOperationException(id + ": each start needs its own module id.");
            // Gap 63: a start is a new module with an opaque id, never one made from the sample's, and the sample is its origin.
            foreach (var start in new[] { first, second })
                if (!start.Content.Manifest.ModuleId.StartsWith(GuidedModuleIds.Prefix, StringComparison.Ordinal) ||
                    !Guid.TryParseExact(start.Content.Manifest.ModuleId[GuidedModuleIds.Prefix.Length..], "D", out _) ||
                    start.Content.Manifest.ModuleId.Contains(manifest.ModuleId, StringComparison.OrdinalIgnoreCase) ||
                    start.Content.Origin != new GuidedModuleOrigin(GuidedModuleOrigin.SampleKind, id, sample.Info.Title))
                    throw new InvalidOperationException(id + ": a start needs an opaque module id and the sample as its origin.");
            if (first.Content.Manifest.DisplayName != manifest.DisplayName + " copy" ||
                second.Content.Manifest.DisplayName != manifest.DisplayName + " copy 2")
                throw new InvalidOperationException(id + ": a sample start is named a copy, and a second start avoids colliding with the first.");
            var stored = await service.GetAsync(first.Id, subject);
            if (stored.Revision != 1 || stored.Content.RulesJson != sample.RulesJson || stored.Content.ScenariosJson != sample.ScenariosJson ||
                stored.Content.Manifest.DataRequirements.Count != manifest.DataRequirements.Count)
                throw new InvalidOperationException(id + ": a started draft must hold the sample content.");
            // The origin is the server's record: an edit that leaves it out, or claims another, keeps the one the draft was made with.
            var claimed = stored.Content with { Origin = new GuidedModuleOrigin(GuidedModuleOrigin.SampleKind, "forged", "Forged") };
            if (stored.Edit(stored.Revision, stored.Content with { Origin = null }).Content.Origin != stored.Content.Origin ||
                stored.Edit(stored.Revision, claimed).Content.Origin != stored.Content.Origin)
                throw new InvalidOperationException(id + ": an edit must keep the draft's origin as it was made.");
            // Gap 11: a copy is a new module with its own opaque id, version 1.0.0 and name, that names what it was copied from.
            var copied = await service.CreateCopyAsync(stored.Id, subject, actor);
            if (copied.Id == stored.Id || copied.Content.Manifest.ModuleId == stored.Content.Manifest.ModuleId ||
                !copied.Content.Manifest.ModuleId.StartsWith(GuidedModuleIds.Prefix, StringComparison.Ordinal) ||
                copied.Content.Manifest.Version != "1.0.0" || copied.Content.RulesJson != stored.Content.RulesJson ||
                copied.Content.Manifest.DisplayName == stored.Content.Manifest.DisplayName ||
                copied.Content.Origin != new GuidedModuleOrigin(GuidedModuleOrigin.ModuleKind, stored.Content.Manifest.ModuleId,
                    stored.Content.Manifest.DisplayName, stored.Content.Manifest.Version))
                throw new InvalidOperationException(id + ": a copy must be a new module that records the module it came from.");
            foreach (var (item, scenario) in saved.Zip(cases))
            {
                // A scenario that needs a previous run is proven above and through the preview in GuidedRulesPreviewStateChecks.
                if (scenario.PreviousState is not null) continue;
                var preview = await service.PreviewRulesAsync(stored.Id, stored.Revision, scenario.Values, scenario.Settings, subject,
                    textSettings: scenario.TextSettings);
                if (preview.OutcomeCode != item.ExpectedOutcome)
                    throw new InvalidOperationException(id + ": '" + item.Name + "' differs in the rules preview.");
            }

            // A live read whose required History window held no samples holds the run instead of failing the preview.
            if (stored.Content.Manifest.DataRequirements.FirstOrDefault(input => input.Access == "History" && input.IsRequired) is { } window)
            {
                var named = saved.Zip(cases).First(pair => pair.Second.PreviousState is null).Second;
                var without = named.Values.Where(pair => pair.Key != window.Name).ToDictionary(pair => pair.Key, pair => pair.Value);
                var held = await service.PreviewRulesAsync(stored.Id, stored.Revision, without, named.Settings, subject,
                    textSettings: named.TextSettings, emptyHistory: [window.Name]);
                if (held.OutcomeCode != RulesEngine.HistoryWindowEmpty)
                    throw new InvalidOperationException(id + ": an empty required history window must hold the preview.");
            }

            // A live preview evaluates at the time of the read, so a once-a-day guard records that day, not a fixed one.
            if (saved.Zip(cases).FirstOrDefault(pair => pair.Second is { ExpectedState: not null, PreviousState: null }) is { Second: { } dated })
            {
                var liveDay = new DateTimeOffset(2030, 5, 6, 9, 0, 0, TimeSpan.Zero);
                var live = await service.PreviewRulesAsync(stored.Id, stored.Revision, dated.Values, dated.Settings, subject,
                    textSettings: dated.TextSettings, evaluationTimeUtc: liveDay);
                if (live.State is not { Count: > 0 } liveState || liveState.Values.Any(value => value != "2030-05-06"))
                    throw new InvalidOperationException(id + ": a live preview must evaluate at the time of the read.");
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

        if (GuidedModuleReview.ValidateChangeRequestReason("  Add a boundary case.\nShow the expected hold.  ") !=
            "Add a boundary case.\nShow the expected hold.")
            throw new InvalidOperationException("Review feedback was not normalized.");
        foreach (var (reason, code) in new[]
        {
            (" ", "GUIDED_REVIEW_REASON_REQUIRED"),
            ("bad\0feedback", "GUIDED_REVIEW_REASON_INVALID"),
            (new string('x', GuidedModuleReview.MaximumReasonLength + 1), "GUIDED_REVIEW_REASON_INVALID")
        })
        {
            try
            {
                GuidedModuleReview.ValidateChangeRequestReason(reason);
                throw new InvalidOperationException("Invalid review feedback was accepted.");
            }
            catch (WellSiteAutoPilotException exception) when (exception.Code == code)
            {
            }
        }

        TargetFillageRunStateChecks();
        RodBucklingGroupChecks();
        UnicoActionGroupChecks();
        Console.WriteLine("Guided module samples passed: " + GuidedModuleSamples.Registered.Count +
            " registered, all valid with no diagnostics, every saved scenario proven and each start independent.");
    }

    /// <summary>Saved scenarios start a fresh day, so the once-a-day guard and the alarm intents are proven here with state from an earlier run.</summary>
    private static void TargetFillageRunStateChecks()
    {
        var sample = GuidedModuleSamples.Find("vsd-target-fillage");
        var definition = RulesDefinition.Parse(sample.RulesJson);
        var numbers = new Dictionary<string, decimal>
        {
            ["AvgFillage"] = 80, ["AvgSpm"] = 7, ["CyclesYest"] = 8, ["RunTimeYest"] = 1800, ["MinSpm"] = 4, ["MaxSpm"] = 8, ["TargetFillage"] = 70
        };
        var inputs = numbers.ToDictionary(item => item.Key, item => RuleValue.OfNumber(item.Value));
        var settings = new Dictionary<string, RuleValue>
        {
            ["CyclesCheckOn"] = RuleValue.OfNumber(1), ["CyclesAllowed"] = RuleValue.OfNumber(5), ["CyclesReduceMaxOn"] = RuleValue.OfNumber(1),
            ["RuntimeCheckOn"] = RuleValue.OfNumber(1), ["MinRuntimeAllowed"] = RuleValue.OfNumber(10), ["RuntimeReduceMaxOn"] = RuleValue.OfNumber(1)
        };
        var time = GuidedRulesCases.ScenarioContext.EvaluationTimeUtc;

        var first = RulesEngine.Run(definition, inputs, settings, new RulesRunContext(time));
        if (first.OutcomeCode != "REDUCE_MAX_CYCLES" || first.State?[RulesEngine.OncePerPrefix + "CyclesReduceMax"] != "2000-01-01")
            throw new InvalidOperationException("The cycles reduction must decide and remember the day.");
        var sameDay = RulesEngine.Run(definition, inputs, settings, new RulesRunContext(time.AddHours(6), first.State));
        if (sameDay.OutcomeCode != "HOLD_CYCLES_ALREADY_REDUCED" || sameDay.Proposal is not null)
            throw new InvalidOperationException("A second run on the same day must hold, not reduce again.");
        var nextDay = RulesEngine.Run(definition, inputs, settings, new RulesRunContext(time.AddDays(1), first.State));
        if (nextDay.OutcomeCode != "REDUCE_MAX_CYCLES")
            throw new InvalidOperationException("The cycles reduction must be allowed again the next day.");

        settings["CyclesCheckOn"] = RuleValue.OfNumber(0);
        var runtime = RulesEngine.Run(definition, inputs, settings, new RulesRunContext(time));
        var runtimeSameDay = RulesEngine.Run(definition, inputs, settings, new RulesRunContext(time.AddHours(6), runtime.State));
        if (runtime.OutcomeCode != "REDUCE_MAX_RUNTIME" || runtimeSameDay.OutcomeCode != "HOLD_RUNTIME_ALREADY_REDUCED")
            throw new InvalidOperationException("The run time reduction must also happen once a day.");

        var low = new Dictionary<string, RuleValue>(inputs)
        {
            ["AvgFillage"] = RuleValue.OfNumber(60), ["AvgSpm"] = RuleValue.OfNumber(4), ["MinSpm"] = RuleValue.OfNumber(3)
        };
        var alarm = RulesEngine.Run(definition, low, new Dictionary<string, RuleValue>(), new RulesRunContext(time));
        if (alarm.OutcomeCode != "MIN_FILLAGE_SETPOINT" ||
            alarm.AlarmIntents?.Single() is not { Id: "VSD_Minimum_Fillage", Action: RulesAlarm.SetAction })
            throw new InvalidOperationException("The minimum fillage case must ask to raise its alarm.");
        var quiet = RulesEngine.Run(definition, inputs, new Dictionary<string, RuleValue>(), new RulesRunContext(time));
        if (quiet.AlarmIntents?.Single() is not { Id: "VSD_Minimum_Fillage", Action: RulesAlarm.ClearAction })
            throw new InvalidOperationException("Every other outcome must ask to clear the alarm.");
    }

    /// <summary>The two sections change together with their rollback, a failed invariant holds both, and no alarm is asked for.</summary>
    private static void RodBucklingGroupChecks()
    {
        var definition = RulesDefinition.Parse(GuidedModuleSamples.Find("rod-buckling-downstroke-speed").RulesJson);
        var inputs = new Dictionary<string, RuleValue>
        {
            ["Fillage"] = RuleValue.OfNumber(60), ["IdealPf"] = RuleValue.OfNumber(40), ["PoDeadBand"] = RuleValue.OfNumber(5),
            ["Sec4Spd"] = RuleValue.OfNumber(90), ["Sec5Spd"] = RuleValue.OfNumber(80)
        };
        var time = GuidedRulesCases.ScenarioContext.EvaluationTimeUtc;

        var step = RulesEngine.Run(definition, inputs, new Dictionary<string, RuleValue>(), new RulesRunContext(time));
        if (step.OutcomeCode != "STEP_DOWNSTROKE_SPEED" || step.Proposal is not null ||
            step.Group is not { Status: RulesGroupResult.ProposedStatus } group ||
            group.Members.Select(member => (member.Setpoint, member.PreviousValue, member.SuggestedValue))
                .SequenceEqual([("Sec4ScaSpd", 90m, 85m), ("Sec5ScaSpd", 80m, 75m)]) is false ||
            group.Rollback.Select(item => (item.Setpoint, item.Value)).SequenceEqual([("Sec5ScaSpd", 80m), ("Sec4ScaSpd", 90m)]) is false ||
            step.AlarmIntents is { Count: > 0 })
            throw new InvalidOperationException("The step must propose both sections together with a reverse-order rollback and no alarm.");

        var held = RulesEngine.Run(definition, inputs,
            new Dictionary<string, RuleValue> { ["defaultDownStroke"] = RuleValue.OfNumber(80) }, new RulesRunContext(time));
        if (held.OutcomeCode != "HOLD_STEP_ABOVE_DEFAULT" || held.ReasonCode != "STEP_ABOVE_DEFAULT" || held.Proposal is not null ||
            held.Group is not { Status: RulesGroupResult.HeldStatus, FailedInvariant: "StepStaysBelowDefault", Rollback.Count: 0 })
            throw new InvalidOperationException("A step above the default must hold both sections with its reason code.");

        try
        {
            RulesEngine.Run(definition, inputs, new Dictionary<string, RuleValue> { ["maxSpeedDec"] = RuleValue.OfNumber(100), ["defaultDownStroke"] = RuleValue.OfNumber(90) },
                new RulesRunContext(time));
            throw new InvalidOperationException("A floor above the default speed was accepted.");
        }
        catch (RuleExpressionException ex) when (ex.Code == "RULES_CONSTRAINT_VIOLATED")
        {
        }
    }

    /// <summary>The Unico speeds move as groups: the group evidence (members, rollback order, held invariant) is not in the saved scenarios, so it is proven here.</summary>
    private static void UnicoActionGroupChecks()
    {
        var definition = RulesDefinition.Parse(GuidedModuleSamples.Find("unico-target-fillage").RulesJson);
        var inputs = new Dictionary<string, RuleValue>
        {
            ["AvgFillage"] = RuleValue.OfNumber(60), ["AvgSpm"] = RuleValue.OfNumber(4), ["UpMinSpm"] = RuleValue.OfNumber(4),
            ["DownMinSpm"] = RuleValue.OfNumber(3.5m), ["UpMaxSpm"] = RuleValue.OfNumber(8), ["DownMaxSpm"] = RuleValue.OfNumber(8),
            ["TargetFillage"] = RuleValue.OfNumber(70)
        };
        var settings = new Dictionary<string, RuleValue> { ["AnalysisMethod"] = RuleValue.OfText("Gibbs") };
        var context = GuidedRulesCases.ScenarioContext;

        var reduce = RulesEngine.Run(definition, inputs, settings, context);
        if (reduce.OutcomeCode != "REDUCE_MIN_SPEED" || reduce.Proposal is not null || reduce.Group is not { Status: RulesGroupResult.ProposedStatus } group ||
            !group.Members.Select(m => (m.Setpoint, m.SuggestedValue, m.PreviousValue)).SequenceEqual([("UMINSPM", 3.9m, 4m), ("DMINSPM", 3.9m, 3.5m)]) ||
            !group.Rollback.Select(step => (step.Setpoint, step.Value)).SequenceEqual([("DMINSPM", 3.5m), ("UMINSPM", 4m)]))
            throw new InvalidOperationException("The minimum speeds must be proposed together with a rollback in reverse order.");

        var cycles = new Dictionary<string, RuleValue>(inputs) { ["CyclesYest"] = RuleValue.OfNumber(8), ["UpMaxSpm"] = RuleValue.OfNumber(5), ["DownMaxSpm"] = RuleValue.OfNumber(5) };
        var cycleSettings = new Dictionary<string, RuleValue>(settings)
        {
            ["CyclesAllowed"] = RuleValue.OfNumber(5), ["CyclesReduceMaxOn"] = RuleValue.OfNumber(1)
        };
        var noRoom = RulesEngine.Run(definition, cycles, cycleSettings, context);
        if (noRoom.OutcomeCode != "HOLD_CYCLES_NO_ROOM" || noRoom.ReasonCode != "MAX_AT_SPAN_LIMIT" || noRoom.Proposal is not null ||
            noRoom.Group is not { Status: RulesGroupResult.HeldStatus, FailedInvariant: "SpanKept" })
            throw new InvalidOperationException("A maximum reduction that loses the span must hold the whole group.");

        var roomy = RulesEngine.Run(definition, new Dictionary<string, RuleValue>(cycles) { ["UpMaxSpm"] = RuleValue.OfNumber(8), ["DownMaxSpm"] = RuleValue.OfNumber(7.5m) },
            cycleSettings, context);
        if (roomy.OutcomeCode != "REDUCE_MAX_CYCLES" || roomy.Group?.Members.Select(m => m.SuggestedValue).SequenceEqual([7.8m, 7.8m]) != true)
            throw new InvalidOperationException("The up and down maximum must follow the same reduced value.");

        var limited = RulesEngine.Run(definition, new Dictionary<string, RuleValue>(inputs) { ["DownMinSpm"] = RuleValue.OfNumber(3.9m), ["UpMinSpm"] = RuleValue.OfNumber(3.1m) },
            new Dictionary<string, RuleValue>(settings) { ["MinSpmReduceStep"] = RuleValue.OfNumber(0.2m), ["AbsMinSpmLimit"] = RuleValue.OfNumber(3) }, context);
        if (limited.Group is not { Status: RulesGroupResult.ProposedStatus } moved || moved.Members.Select(m => (m.Setpoint, m.Changed)).SequenceEqual([("UMINSPM", true), ("DMINSPM", true)]) != true ||
            moved.Members.Any(m => m.SuggestedValue != 3m))
            throw new InvalidOperationException("The minimum must be limited at the absolute minimum on both speeds.");

        var hold = RulesEngine.Run(definition, inputs, new Dictionary<string, RuleValue>(), context);
        if (hold.OutcomeCode != "HOLD_NOT_GIBBS" || hold.Group is not null)
            throw new InvalidOperationException("Without the Gibbs analysis method nothing may be proposed.");
    }

    private static void LogicModuleManifestFor(GuidedModuleSample sample, out WellSiteAutoPilot.Domain.Logic.LogicModuleManifest manifest)
    {
        using var source = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(sample.ManifestJson));
        manifest = LogicModuleManifestReader.ReadDraftAsync(source).GetAwaiter().GetResult();
    }

    internal sealed class MemoryDrafts : IGuidedModuleDraftRepository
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
            CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<GuidedModuleDraft>>(items.Values.OrderBy(draft => draft.Id).Skip(offset).Take(limit).ToArray());
        public Task UpdateOwnedAsync(GuidedModuleDraft draft, int expectedRevision, AccessSubject subject, SecurityActorContext actor,
            CancellationToken cancellationToken = default)
        {
            if (items.GetValueOrDefault(draft.Id)?.Revision != expectedRevision)
                throw new InvalidOperationException("A save must replace the revision it was based on.");
            items[draft.Id] = draft;
            return Task.CompletedTask;
        }
        public Task DeleteOwnedAsync(GuidedModuleDraft draft, int expectedRevision, AccessSubject subject, SecurityActorContext actor,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<GuidedModuleReviewItem>> ListPendingSubmissionsAsync(AccessSubject subject, int offset, int limit,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<GuidedModuleReviewSnapshot?> FindSubmissionAsync(Guid id, int revision, AccessSubject subject,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<GuidedModuleReviewSummary> RequestChangesAsync(Guid id, int revision, string reason, AccessSubject subject,
            SecurityActorContext actor, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<GuidedModuleReviewSummary> WithdrawOwnedAsync(Guid id, int revision, AccessSubject subject,
            SecurityActorContext actor, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<GuidedModuleSubmissionReceipt> SubmitOwnedAsync(GuidedModuleDraft draft, GuidedModuleSubmission submission,
            AccessSubject subject, SecurityActorContext actor, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }
}
