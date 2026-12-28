using WellSiteAutoPilot.Application.Security;
using WellSiteAutoPilot.Failures;
using WellSiteAutoPilot.Domain.Logic;
using WellSiteAutoPilot.Integration.Contracts.Providers;
using WellSiteAutoPilot.ModuleSdk;
using WellSiteAutoPilot.ModuleSdk.Rules;

namespace WellSiteAutoPilot.Application.Logic;

public sealed class GuidedModuleDraftService(IGuidedModuleDraftRepository drafts,
    LogicModulePackageService packages, LogicModuleApprovalService approvals, ILogicModuleCatalogRepository catalog,
    GuidedProviderCatalogue providers, GuidedModuleCodeBuilder codeBuilder)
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
        if (content.Code is null) await ValidateContentAsync(content, provider, cancellationToken);
        // A code draft is only ever made whole from a project, so it is built once here: code that does not compile is
        // refused on arrival with the compiler's errors, instead of failing later at submission.
        else _ = await codeBuilder.BuildAsync(content, cancellationToken);
        var draft = new GuidedModuleDraft(Guid.NewGuid(), subject.UserId, 1, content);
        await drafts.AddOwnedAsync(draft, subject, actor, cancellationToken);
        return draft;
    }

    /// <summary>
    /// Replaces a code draft's code with a newer copy of its project, built first so code that doesn't compile is refused
    /// before anything is saved. See <see cref="GuidedModuleDraft.ReplaceCode"/>.
    /// </summary>
    public async Task<GuidedModuleDraft> ReplaceCodeAsync(Guid id, int expectedRevision, GuidedModuleDraftContent content,
        AccessSubject subject, SecurityActorContext actor, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(content);
        var draft = await GetAsync(id, subject, cancellationToken);
        await RequireNotInstalledAsync(draft, cancellationToken);
        var provider = await providers.RequireAsync(content, cancellationToken);
        content = provider.Canonicalize(content);
        var replaced = draft.ReplaceCode(expectedRevision, content);
        _ = await codeBuilder.BuildAsync(content, cancellationToken);
        await drafts.UpdateOwnedAsync(replaced, expectedRevision, subject, actor, cancellationToken);
        return replaced;
    }

    /// <summary>
    /// Makes a new draft from a catalogue sample. Each start is a new, independent module: it gets its own opaque module id
    /// (<see cref="GuidedModuleIds"/>), never one made from the sample's, and records the sample it came from as its origin.
    /// <paramref name="setpoints"/> are where the author's controller keeps the setpoints the sample reads; any left out keep
    /// the sample's suggestion (see <see cref="GuidedSampleSetpoints"/>).
    /// </summary>
    public async Task<GuidedModuleDraft> StartSampleAsync(string sampleId, AccessSubject subject, SecurityActorContext actor,
        IReadOnlyList<GuidedSampleSetpointChoice>? setpoints = null, CancellationToken cancellationToken = default)
    {
        var sample = GuidedModuleSamples.Find(sampleId);
        LogicModuleManifest manifest;
        using (var source = new MemoryStream(global::System.Text.Encoding.UTF8.GetBytes(sample.ManifestJson)))
            manifest = await LogicModuleManifestReader.ReadDraftAsync(source, cancellationToken);
        var unique = GuidedSampleSetpoints.Apply(manifest, setpoints) with
        {
            ModuleId = GuidedModuleIds.New(),
            DisplayName = await NextAvailableNameAsync(manifest.DisplayName, subject, cancellationToken),
            EntryPoint = GuidedContractDraft.UnsetEntryPoint
        };
        return await CreateAsync(new GuidedModuleDraftContent(unique, RulesJson: sample.RulesJson, ScenariosJson: sample.ScenariosJson)
            { Origin = new(GuidedModuleOrigin.SampleKind, sample.Info.Id, sample.Info.Title) }, subject, actor, cancellationToken);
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

    /// <summary>
    /// Builds a code draft's revision into its package and submits it for review; see <see cref="GuidedModuleCodeBuilder"/>.
    /// A revision the author withdrew is never submitted twice, so its unchanged code goes back as the next revision, as
    /// the app does for a withdrawn rules draft; the receipt names the revision submitted.
    /// </summary>
    public async Task<GuidedModuleSubmissionReceipt> SubmitCodeAsync(Guid id, int expectedRevision, AccessSubject subject,
        SecurityActorContext actor, CancellationToken cancellationToken = default)
    {
        var draft = await GetAsync(id, subject, cancellationToken);
        await RequireNotInstalledAsync(draft, cancellationToken);
        if (draft.Content.Code is not null &&
            draft.LatestReview is { Status: GuidedModuleReviewStatus.Withdrawn } withdrawn && withdrawn.Revision == expectedRevision)
        {
            var next = draft.ReplaceCode(expectedRevision, draft.Content);
            await drafts.UpdateOwnedAsync(next, expectedRevision, subject, actor, cancellationToken);
            draft = next with { LatestReview = null };
            expectedRevision = next.Revision;
        }
        var submission = await draft.PrepareCodeSubmissionAsync(expectedRevision, codeBuilder, cancellationToken);
        return await drafts.SubmitOwnedAsync(draft, submission, subject, actor, cancellationToken);
    }

    /// <summary>
    /// Runs every scenario the author has, saved or not, against the rules and reports each one passed or failed, the
    /// way submission checks them. With <paramref name="unsaved"/> the rules are the author's unsaved changes, prepared
    /// as <see cref="ResolveAsync"/> says; otherwise the saved revision. Nothing is read from a well and nothing is saved.
    /// </summary>
    public async Task<IReadOnlyList<Rules.RulesCaseCheck>> CheckRulesCasesAsync(Guid id, int expectedRevision,
        IReadOnlyList<Rules.RulesCase> cases, AccessSubject subject, GuidedModuleDraftContent? unsaved = null,
        CancellationToken cancellationToken = default)
    {
        var draft = await ResolveAsync(id, expectedRevision, unsaved, subject, cancellationToken);
        try
        {
            return draft.CheckRulesCases(draft.Revision, cases);
        }
        catch (RuleExpressionException ex)
        {
            throw new WellSiteAutoPilotException(ex.Code, FailureKind.Validation, ex.Message);
        }
    }

    private static Task ValidateContentAsync(GuidedModuleDraftContent content, GuidedProviderOption provider,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(content);
        GuidedSourceHints.Validate(content, provider.ExternalSources);
        Rules.GuidedRulesDraft.Validate(content);
        return GuidedContractDraft.ValidateAsync(content.Manifest, cancellationToken);
    }

    /// <summary>Checks rules text the author is still typing and says where each problem is. Nothing is saved.</summary>
    public async Task<Rules.RulesDiagnosticsResult> ValidateRulesAsync(Guid id, string? rulesJson,
        IReadOnlyList<Rules.RulesInput> inputs, AccessSubject subject, CancellationToken cancellationToken = default)
    {
        (await GetAsync(id, subject, cancellationToken)).RequireRules();
        return Rules.RulesDiagnostics.Analyze(rulesJson, inputs);
    }

    /// <summary>
    /// Runs the draft's rules against values the author types. Nothing is read from a well and nothing is saved.
    /// <paramref name="previousState"/> is what the last completed run left, by state name, as a saved scenario gives it;
    /// without it the run is the first of its day. The result carries the state this run leaves. With
    /// <paramref name="unsaved"/> the run uses the author's unsaved changes, prepared as <see cref="ResolveAsync"/> says.
    /// </summary>
    public async Task<RulesRunResult> PreviewRulesAsync(Guid id, int expectedRevision,
        IReadOnlyDictionary<string, decimal> values, IReadOnlyDictionary<string, decimal> settings,
        AccessSubject subject, IReadOnlyDictionary<string, string>? textValues = null,
        IReadOnlyDictionary<string, string>? textSettings = null, IReadOnlyCollection<string>? emptyHistory = null,
        DateTimeOffset? evaluationTimeUtc = null, IReadOnlyDictionary<string, string>? previousState = null,
        GuidedModuleDraftContent? unsaved = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(values);
        ArgumentNullException.ThrowIfNull(settings);
        var draft = await ResolveAsync(id, expectedRevision, unsaved, subject, cancellationToken);
        return PreviewRules(draft, values, settings, textValues, textSettings, emptyHistory, evaluationTimeUtc, previousState);
    }

    /// <summary>
    /// The content a try runs against. Without <paramref name="unsaved"/> it is the saved revision. With it, it is what
    /// saving those changes on top of <paramref name="expectedRevision"/> would store: the same provider checks,
    /// canonical form and validation as <see cref="EditAsync"/>, so a try refuses exactly what Save refuses and runs
    /// exactly what Save would keep. Nothing is stored.
    /// </summary>
    public async Task<GuidedModuleDraft> ResolveAsync(Guid id, int expectedRevision, GuidedModuleDraftContent? unsaved,
        AccessSubject subject, CancellationToken cancellationToken = default)
    {
        var draft = await GetAsync(id, subject, cancellationToken);
        if (unsaved is null)
        {
            draft.RequireRevision(expectedRevision);
            return draft;
        }

        draft.RequireRules();
        await RequireNotInstalledAsync(draft, cancellationToken);
        return await PrepareEditAsync(draft, expectedRevision, unsaved, cancellationToken);
    }

    /// <summary>Runs a resolved draft's rules; see <see cref="PreviewRulesAsync"/>.</summary>
    public static RulesRunResult PreviewRules(GuidedModuleDraft draft,
        IReadOnlyDictionary<string, decimal> values, IReadOnlyDictionary<string, decimal> settings,
        IReadOnlyDictionary<string, string>? textValues = null, IReadOnlyDictionary<string, string>? textSettings = null,
        IReadOnlyCollection<string>? emptyHistory = null, DateTimeOffset? evaluationTimeUtc = null,
        IReadOnlyDictionary<string, string>? previousState = null)
    {
        ArgumentNullException.ThrowIfNull(draft);
        ArgumentNullException.ThrowIfNull(values);
        ArgumentNullException.ThrowIfNull(settings);
        draft.RequireRules();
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
        catch (RuleExpressionException ex)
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
        draft.RequireRules();
        await RequireNotInstalledAsync(draft, cancellationToken);
        var edited = await PrepareEditAsync(draft, expectedRevision, content, cancellationToken);
        await drafts.UpdateOwnedAsync(edited, expectedRevision, subject, actor, cancellationToken);
        return edited;
    }

    /// <summary>The next revision as saving <paramref name="content"/> would store it, checked but not stored.</summary>
    private async Task<GuidedModuleDraft> PrepareEditAsync(GuidedModuleDraft draft, int expectedRevision,
        GuidedModuleDraftContent content, CancellationToken cancellationToken)
    {
        var provider = await providers.RequireAsync(content, cancellationToken);
        content = provider.Canonicalize(content);
        var edited = draft.Edit(expectedRevision, content);
        await ValidateContentAsync(content, provider, cancellationToken);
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
        // A code module's version is written in its code too, so its next version is made offline and imported.
        draft.RequireRules();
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

    /// <summary>
    /// Copies one of the author's modules into a new, separate module (gap 11, ADR-016): a new opaque module id, version 1.0.0,
    /// a name that does not collide with the author's drafts, and the copied module and version as its origin. Nothing ties the
    /// copy to its source afterwards. <see cref="CreateNewVersionAsync"/> stays the way to change the same module.
    /// A code module's identity is written in its project, so it is copied offline and imported instead.
    /// </summary>
    public async Task<GuidedModuleDraft> CreateCopyAsync(Guid id, AccessSubject subject, SecurityActorContext actor,
        CancellationToken cancellationToken = default)
    {
        var draft = await GetAsync(id, subject, cancellationToken);
        draft.RequireRules();
        var source = draft.Content.Manifest;
        var copy = source with
        {
            ModuleId = GuidedModuleIds.New(),
            Version = "1.0.0",
            DisplayName = await NextAvailableNameAsync(source.DisplayName, subject, cancellationToken)
        };
        return await CreateAsync(draft.Content with
        {
            Manifest = copy,
            Origin = new(GuidedModuleOrigin.ModuleKind, source.ModuleId, source.DisplayName, source.Version)
        }, subject, actor, cancellationToken);
    }

    private async Task RequireNotInstalledAsync(GuidedModuleDraft draft, CancellationToken cancellationToken)
    {
        var manifest = draft.Content.Manifest;
        if (await catalog.GetAsync(manifest.ModuleId, manifest.Version, cancellationToken) is not null)
            throw new WellSiteAutoPilotException("GUIDED_DRAFT_VERSION_INSTALLED", FailureKind.Conflict,
                "This version is approved and cannot be changed. Create a new version to make changes.");
    }
}
