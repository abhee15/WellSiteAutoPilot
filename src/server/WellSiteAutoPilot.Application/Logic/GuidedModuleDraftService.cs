using WellSiteAutoPilot.Application.Security;
using WellSiteAutoPilot.Failures;
using WellSiteAutoPilot.Domain.Logic;
using WellSiteAutoPilot.Integration.Contracts.Providers;
using WellSiteAutoPilot.ModuleSdk;

namespace WellSiteAutoPilot.Application.Logic;

public sealed class GuidedModuleDraftService(IGuidedModuleDraftRepository drafts, TimeProvider clock,
    LogicModulePackageService packages, LogicModuleApprovalService approvals, ILogicModuleCatalogRepository catalog,
    GuidedProviderCatalogue providers)
{
    public async Task<IReadOnlyList<GuidedModuleDraft>> ListAsync(AccessSubject subject, int offset, int limit,
        string? adapterKey = null, CancellationToken cancellationToken = default)
    {
        if (offset < 0 || limit is < 1 or > 100)
            throw new WellSiteAutoPilotException("GUIDED_DRAFT_PAGE_INVALID", FailureKind.Validation,
                "Provide a nonnegative offset and a page size from 1 to 100.");
        string? provider = null;
        if (!string.IsNullOrWhiteSpace(adapterKey))
            provider = (await providers.FindAsync(adapterKey, cancellationToken))?.AdapterKey ??
                throw new WellSiteAutoPilotException("GUIDED_DRAFT_PROVIDER_UNKNOWN", FailureKind.Validation,
                    "That provider is not supported for module authoring.");
        return await drafts.ListOwnedAsync(subject, offset, limit, provider, cancellationToken);
    }

    public async Task<GuidedModuleDraft> CreateAsync(GuidedModuleDraftContent content, AccessSubject subject, SecurityActorContext actor,
        CancellationToken cancellationToken = default)
    {
        var provider = await providers.RequireAsync(content, cancellationToken);
        content = provider.Canonicalize(content);
        await ValidateContentAsync(content, provider, cancellationToken);
        var draft = new GuidedModuleDraft(Guid.NewGuid(), subject.UserId, 1, content);
        await drafts.AddOwnedAsync(draft, subject, actor, cancellationToken);
        return draft;
    }

    /// <summary>Makes a new draft from a catalogue sample. Each start gets its own module id, so a sample can be started twice.</summary>
    public async Task<GuidedModuleDraft> StartSampleAsync(string sampleId, AccessSubject subject, SecurityActorContext actor,
        CancellationToken cancellationToken = default)
    {
        var sample = GuidedModuleSamples.Find(sampleId);
        LogicModuleManifest manifest;
        using (var source = new MemoryStream(global::System.Text.Encoding.UTF8.GetBytes(sample.ManifestJson)))
            manifest = await LogicModuleManifestReader.ReadDraftAsync(source, cancellationToken);
        var unique = manifest with
        {
            ModuleId = manifest.ModuleId + "-" + Guid.NewGuid().ToString("N")[..6],
            DisplayName = await NextAvailableNameAsync(manifest.DisplayName, subject, cancellationToken),
            EntryPoint = GuidedContractDraft.UnsetEntryPoint
        };
        return await CreateAsync(new GuidedModuleDraftContent(unique, RulesJson: sample.RulesJson, ScenariosJson: sample.ScenariosJson),
            subject, actor, cancellationToken);
    }

    /// <summary>
    /// Suffixes "copy", "copy 2", "copy 3"... until the name is not already used by one of the author's own drafts,
    /// the same convention Google Docs, Figma and Notion use when duplicating something. The author can still rename
    /// it afterwards; this only avoids starting with a name that collides.
    /// </summary>
    private async Task<string> NextAvailableNameAsync(string baseName, AccessSubject subject, CancellationToken cancellationToken)
    {
        var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        const int pageSize = 100;
        for (var offset = 0; ; offset += pageSize)
        {
            var page = await drafts.ListOwnedAsync(subject, offset, pageSize, adapterKey: null, cancellationToken);
            foreach (var owned in page) taken.Add(owned.Content.Manifest.DisplayName.Trim());
            if (page.Count < pageSize) break;
        }
        var candidate = baseName + " copy";
        for (var suffix = 2; taken.Contains(candidate); suffix++) candidate = baseName + " copy " + suffix;
        return candidate;
    }

    public async Task<DeclarativeThresholdEvidence> PreviewAsync(Guid id, int expectedRevision, decimal? value,
        string parametersJson, AccessSubject subject, GuidedPressureReading? pressure = null,
        CancellationToken cancellationToken = default)
    {
        var draft = await GetAsync(id, subject, cancellationToken);
        draft.RequireThresholdLogic();
        var submission = await draft.PrepareSubmissionAsync(expectedRevision,
            [CreateSample(draft, value, parametersJson, pressure)], cancellationToken);
        return submission.Evidence.Single();
    }

    public Task<IReadOnlyList<GuidedModuleReviewItem>> ListPendingSubmissionsAsync(AccessSubject subject, int offset, int limit,
        CancellationToken cancellationToken = default)
    {
        if (offset < 0 || limit is < 1 or > 100)
            throw new WellSiteAutoPilotException("GUIDED_REVIEW_PAGE_INVALID", FailureKind.Validation,
                "Provide a nonnegative offset and a page size from 1 to 100.");
        return drafts.ListPendingSubmissionsAsync(subject, offset, limit, cancellationToken);
    }

    public async Task<GuidedModuleReviewSnapshot> GetSubmissionAsync(Guid id, int revision, AccessSubject subject,
        CancellationToken cancellationToken = default) =>
        await drafts.FindSubmissionAsync(id, revision, subject, cancellationToken) ??
        throw new WellSiteAutoPilotException("GUIDED_SUBMISSION_NOT_FOUND", FailureKind.NotFound, "The guided submission was not found.");

    public async Task<InstalledLogicModule> ApproveSubmissionAsync(Guid id, int revision, string expectedPackageSha256,
        string reason, AccessSubject subject, SecurityActorContext actor, CancellationToken cancellationToken = default)
    {
        var reviewed = await GetSubmissionAsync(id, revision, subject, cancellationToken);
        // Approval is retry-safe for the same immutable package. A repeated call after a successful approval
        // flows through the catalog's existing idempotent approval path; a returned or withdrawn revision stays closed.
        if (reviewed.Status is GuidedModuleReviewStatus.ChangesRequested or GuidedModuleReviewStatus.Withdrawn)
            throw new WellSiteAutoPilotException("GUIDED_SUBMISSION_NOT_PENDING", FailureKind.Conflict,
                "This submitted revision is no longer waiting for review.");
        if (!string.Equals(expectedPackageSha256, reviewed.PackageSha256, StringComparison.Ordinal))
            throw new WellSiteAutoPilotException("GUIDED_SUBMISSION_HASH_MISMATCH", FailureKind.Conflict,
                "The submitted package differs from the reviewed package.");
        var reviewedReason = LogicModuleApproval.ValidateReason(reason);

        // Registration and approval can be retried independently. Registration pins
        // the exact bytes and leaves a new package untrusted until approval commits.
        using var bytes = new MemoryStream(reviewed.PackageBytes.ToArray(), writable: false);
        var registered = await packages.UploadAsync(bytes, subject, actor, cancellationToken);
        return await approvals.ApproveAsync(registered.ModuleId, registered.Version, reviewedReason,
            subject, actor, cancellationToken);
    }

    public Task<GuidedModuleReviewSummary> RequestChangesAsync(Guid id, int revision, string? reason,
        AccessSubject subject, SecurityActorContext actor, CancellationToken cancellationToken = default) =>
        drafts.RequestChangesAsync(id, revision, GuidedModuleReview.ValidateChangeRequestReason(reason), subject, actor,
            cancellationToken);

    /// <summary>
    /// The owner takes a pending revision back from review. It leaves the queue, stays as history, and the draft becomes
    /// editable; submitting again needs a newly saved revision, because each submission is one immutable revision.
    /// </summary>
    public Task<GuidedModuleReviewSummary> WithdrawAsync(Guid id, int revision, AccessSubject subject,
        SecurityActorContext actor, CancellationToken cancellationToken = default) =>
        drafts.WithdrawOwnedAsync(id, revision, subject, actor, cancellationToken);

    public async Task<GuidedModuleSubmissionReceipt> SubmitRulesAsync(Guid id, int expectedRevision,
        IReadOnlyList<Rules.RulesCase> cases, AccessSubject subject, SecurityActorContext actor,
        CancellationToken cancellationToken = default)
    {
        var draft = await GetAsync(id, subject, cancellationToken);
        await RequireNotInstalledAsync(draft, cancellationToken);
        var submission = await draft.PrepareRulesSubmissionAsync(expectedRevision, cases, cancellationToken);
        return await drafts.SubmitOwnedAsync(draft, submission, subject, actor, cancellationToken);
    }

    public async Task<GuidedModuleSubmissionReceipt> SubmitAsync(Guid id, int expectedRevision,
        IReadOnlyList<decimal?>? readings, AccessSubject subject, SecurityActorContext actor,
        IReadOnlyList<GuidedPressureReading?>? pressureReadings = null, CancellationToken cancellationToken = default)
    {
        var draft = await GetAsync(id, subject, cancellationToken);
        await RequireNotInstalledAsync(draft, cancellationToken);
        draft.RequireThresholdLogic();
        // Authored cases are the evidence of record. Posted readings remain for drafts saved before cases existed.
        var stored = draft.Content.SampleCases is { Count: > 0 } authored ? authored : null;
        if (stored is not null && (readings is not null || pressureReadings is not null))
            throw new WellSiteAutoPilotException("GUIDED_DRAFT_SCENARIOS_INVALID", FailureKind.Validation,
                "This draft has saved sample cases; submit without posting readings.");
        if (stored is null && ((readings is null) == (pressureReadings is null) ||
            (readings?.Count ?? pressureReadings?.Count) is < 1 or > 50 || pressureReadings?.Any(sample => sample is null) == true))
            throw new WellSiteAutoPilotException("GUIDED_DRAFT_SCENARIOS_INVALID", FailureKind.Validation,
                "Provide between one and fifty sample readings.");
        var samples = stored is not null
            ? stored.Select(item => draft.Content.Manifest.EntryPoint == DeclarativeThresholdModule.DifferenceEntryPoint
                ? CreateSample(draft, null, "{}", new GuidedPressureReading(item.CasingPsi, item.TubingPsi))
                : CreateSample(draft, item.Value, "{}", null)).ToArray()
            : readings is not null
                ? readings.Select(value => CreateSample(draft, value, "{}", null)).ToArray()
                : pressureReadings!.Select(pressure => CreateSample(draft, null, "{}", pressure)).ToArray();
        var submission = await draft.PrepareSubmissionAsync(expectedRevision, samples, cancellationToken);
        if (stored is not null) GuidedSampleCases.RequireExpectations(stored, submission.Evidence);
        return await drafts.SubmitOwnedAsync(draft, submission, subject, actor, cancellationToken);
    }

    private DeclarativeThresholdSample CreateSample(GuidedModuleDraft draft, decimal? value, string parametersJson,
        GuidedPressureReading? pressure)
    {
        var difference = draft.Content.Manifest.EntryPoint == DeclarativeThresholdModule.DifferenceEntryPoint;
        if (difference != (pressure is not null) || difference && value is not null)
            throw new WellSiteAutoPilotException("GUIDED_DRAFT_SCENARIOS_INVALID", FailureKind.Validation,
                "Provide sample readings for the draft calculation.");
        var asset = Guid.NewGuid();
        var run = Guid.NewGuid();
        var now = clock.GetUtcNow();
        var requirements = draft.Content.Manifest.DataRequirements;
        LogicInputValue? Observation(LogicDataRequirement requirement, decimal? reading) => reading is { } number
            ? new(requirement.Id, asset, requirement.Quantity, number, requirement.CanonicalUnit!, now, "Good", "guided-preview")
            : null;
        return difference
            ? new(run, run.ToString("D"), asset, now, parametersJson, "{}",
                Observation(requirements.Single(input => input.Id == "casing-pressure"), pressure!.CasingPsi),
                Observation(requirements.Single(input => input.Id == "tubing-pressure"), pressure.TubingPsi))
            : new(run, run.ToString("D"), asset, now, parametersJson, "{}", Observation(requirements.Single(), value));
    }

    private static Task ValidateContentAsync(GuidedModuleDraftContent content, GuidedProviderOption provider,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(content);
        GuidedSampleCases.Validate(content);
        GuidedSourceHints.Validate(content, provider.ExternalSources);
        Rules.GuidedRulesDraft.Validate(content);
        return content.Definition is { } definition
            ? DeclarativeThresholdPackageBuilder.BuildAsync(content.Manifest, definition, cancellationToken)
            : GuidedContractDraft.ValidateAsync(content.Manifest, cancellationToken);
    }

    /// <summary>Checks rules text the author is still typing and says where each problem is. Nothing is saved.</summary>
    public async Task<Rules.RulesDiagnosticsResult> ValidateRulesAsync(Guid id, string? rulesJson,
        IReadOnlyList<Rules.RulesInput> inputs, AccessSubject subject, CancellationToken cancellationToken = default)
    {
        await GetAsync(id, subject, cancellationToken);
        return Rules.RulesDiagnostics.Analyze(rulesJson, inputs);
    }

    /// <summary>
    /// Runs the draft's rules against values the author types. Nothing is read from a well and nothing is saved.
    /// <paramref name="previousState"/> is what the last completed run left, by state name, as a saved scenario gives it;
    /// without it the run is the first of its day. The result carries the state this run leaves.
    /// </summary>
    public async Task<Rules.RulesRunResult> PreviewRulesAsync(Guid id, int expectedRevision,
        IReadOnlyDictionary<string, decimal> values, IReadOnlyDictionary<string, decimal> settings,
        AccessSubject subject, IReadOnlyDictionary<string, string>? textValues = null,
        IReadOnlyDictionary<string, string>? textSettings = null, IReadOnlyCollection<string>? emptyHistory = null,
        DateTimeOffset? evaluationTimeUtc = null, IReadOnlyDictionary<string, string>? previousState = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(values);
        ArgumentNullException.ThrowIfNull(settings);
        var draft = await GetAsync(id, subject, cancellationToken);
        draft.RequireRevision(expectedRevision);
        if (draft.Content.RulesJson is not { } json)
            throw new WellSiteAutoPilotException("GUIDED_RULES_MISSING", FailureKind.Validation,
                "This draft has no rules to try.");
        try
        {
            var definition = Rules.RulesDefinition.Parse(json);
            return Rules.RulesEngine.Run(definition,
                Rules.GuidedRulesCases.InputValues(draft.Content.Manifest.DataRequirements.Where(input => emptyHistory?.Contains(input.Name) != true)
                    .Select(Rules.RulesInput.From).ToArray(), values, textValues),
                Rules.GuidedRulesCases.SettingValues(settings, textSettings),
                Rules.GuidedRulesCases.ContextOf(definition, previousState) with
                {
                    EvaluationTimeUtc = evaluationTimeUtc ?? Rules.GuidedRulesCases.ScenarioContext.EvaluationTimeUtc,
                    EmptyHistoryInputs = emptyHistory is { Count: > 0 } ? emptyHistory : null
                });
        }
        catch (Rules.RuleExpressionException ex)
        {
            throw new WellSiteAutoPilotException(ex.Code, FailureKind.Validation, ex.Message);
        }
    }

    public async Task<GuidedModuleDraft> GetAsync(Guid id, AccessSubject subject, CancellationToken cancellationToken = default) =>
        await drafts.FindOwnedAsync(id, subject, cancellationToken) ??
        throw new WellSiteAutoPilotException("GUIDED_DRAFT_NOT_FOUND", FailureKind.NotFound, "The guided draft was not found.");

    public async Task DeleteAsync(Guid id, int expectedRevision, AccessSubject subject, SecurityActorContext actor,
        CancellationToken cancellationToken = default)
    {
        var draft = await GetAsync(id, subject, cancellationToken);
        draft.RequireRevision(expectedRevision);
        await drafts.DeleteOwnedAsync(draft, expectedRevision, subject, actor, cancellationToken);
    }

    public async Task<GuidedModuleDraft> EditAsync(Guid id, int expectedRevision, GuidedModuleDraftContent content,
        AccessSubject subject, SecurityActorContext actor, CancellationToken cancellationToken = default)
    {
        var draft = await GetAsync(id, subject, cancellationToken);
        await RequireNotInstalledAsync(draft, cancellationToken);
        var provider = await providers.RequireAsync(content, cancellationToken);
        content = provider.Canonicalize(content);
        var edited = draft.Edit(expectedRevision, content);
        await ValidateContentAsync(content, provider, cancellationToken);
        await drafts.UpdateOwnedAsync(edited, expectedRevision, subject, actor, cancellationToken);
        return edited;
    }

    /// <summary>
    /// An approved version is immutable, so changing an approved module means a new draft of the same module at the
    /// next patch version, starting from the approved content.
    /// </summary>
    public async Task<GuidedModuleDraft> CreateNewVersionAsync(Guid id, AccessSubject subject, SecurityActorContext actor,
        CancellationToken cancellationToken = default)
    {
        var draft = await GetAsync(id, subject, cancellationToken);
        var manifest = draft.Content.Manifest;
        if (await catalog.GetAsync(manifest.ModuleId, manifest.Version, cancellationToken) is null)
            throw new WellSiteAutoPilotException("GUIDED_DRAFT_VERSION_NOT_INSTALLED", FailureKind.Conflict,
                "This version has not been approved yet, so it can still be edited.");

        var latest = (await catalog.ListAsync(manifest.ModuleId, 1000, 0, cancellationToken))
            .Select(item => Version.TryParse(item.Version, out var parsed) ? parsed : null)
            .OfType<Version>()
            .Append(Version.TryParse(manifest.Version, out var own) ? own : new Version(1, 0, 0))
            .Max()!;
        var next = new Version(latest.Major, latest.Minor, Math.Max(latest.Build, 0) + 1).ToString(3);
        return await CreateAsync(draft.Content with { Manifest = manifest with { Version = next } }, subject, actor, cancellationToken);
    }

    private async Task RequireNotInstalledAsync(GuidedModuleDraft draft, CancellationToken cancellationToken)
    {
        var manifest = draft.Content.Manifest;
        if (await catalog.GetAsync(manifest.ModuleId, manifest.Version, cancellationToken) is not null)
            throw new WellSiteAutoPilotException("GUIDED_DRAFT_VERSION_INSTALLED", FailureKind.Conflict,
                "This version is approved and cannot be changed. Create a new version to make changes.");
    }
}

public sealed record GuidedPressureReading(decimal? CasingPsi, decimal? TubingPsi);
