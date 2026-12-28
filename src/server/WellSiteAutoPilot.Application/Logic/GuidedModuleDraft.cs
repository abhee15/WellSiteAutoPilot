using WellSiteAutoPilot.Domain.Logic;
using WellSiteAutoPilot.Failures;

namespace WellSiteAutoPilot.Application.Logic;

/// <summary>
/// Saved authoring content: a portable typed contract (roles, inputs, outputs, parameters) and, once the author has
/// written them, the rules that make it runnable and the scenarios that test them. Only drafts with rules can be
/// tried. A code draft, imported from a code project written offline, holds the project's executable manifest and its
/// source (<see cref="GuidedModuleCode"/>) instead of rules; it is changed offline and submitted as the app builds it.
/// </summary>
public sealed record GuidedModuleDraftContent(LogicModuleManifest Manifest, IReadOnlyList<GuidedSourceHint>? SourceHints = null,
    string? RulesJson = null, string? ScenariosJson = null, GuidedModuleCode? Code = null)
{
    /// <summary>
    /// Where the module came from, when it was started from a sample: kept apart from its identity (gap 63), set only by the
    /// server when it makes the draft, and kept through every edit and new version. Null for a module started blank or imported.
    /// </summary>
    public GuidedModuleOrigin? Origin { get; init; }
}

/// <summary>
/// The provenance of a module: what it was made from, like a repository's "generated from" link. It is a record of the past,
/// never part of the module's identity, so the module stays independent of its source (gap 63).
/// </summary>
/// <param name="Kind"><see cref="SampleKind"/> for a module started from a sample, <see cref="ModuleKind"/> for a copy of another
/// module.</param>
/// <param name="SourceId">The sample's id, or the copied module's id.</param>
/// <param name="SourceTitle">The sample's title, or the copied module's name, when the module was made from it.</param>
/// <param name="SourceVersion">The copied module's version; null for a sample.</param>
public sealed record GuidedModuleOrigin(string Kind, string SourceId, string SourceTitle, string? SourceVersion = null)
{
    public const string SampleKind = "Sample";
    public const string ModuleKind = "Module";
}

/// <summary>
/// Module ids for modules made in the app. A module id is identity for software, never a name for people: it is opaque,
/// assigned once when a new module is made and never derived from a name, a sample or a module it was copied from, and the
/// display name changes freely around it (gap 63). The web's blank module uses the same form.
/// </summary>
public static class GuidedModuleIds
{
    public const string Prefix = "authoring.";

    public static string New() => Prefix + Guid.NewGuid().ToString("D");
}

/// <summary>Editable authoring state. Submission captures an artifact from an exact draft revision.</summary>
public sealed record GuidedModuleDraft(
    Guid Id, Guid OwnerUserId, int Revision, GuidedModuleDraftContent Content)
{
    /// <summary>When the draft was last saved; set by storage, so a draft that was never loaded from it has none.</summary>
    public DateTimeOffset? UpdatedAtUtc { get; init; }

    /// <summary>The latest immutable submission and its review outcome, when this draft has entered review.</summary>
    public GuidedModuleReviewSummary? LatestReview { get; init; }
    public GuidedModuleDraft Edit(int expectedRevision, GuidedModuleDraftContent content)
    {
        ArgumentNullException.ThrowIfNull(content);
        RequireRules();
        RequireRevision(expectedRevision);
        if (content.Code is not null)
            throw new WellSiteAutoPilotException("GUIDED_DRAFT_IS_CODE", FailureKind.Validation,
                "Code comes into a draft only by importing a code project, which makes a new draft.");
        if (!string.Equals(Content.Manifest.RequiredAdapterKey, content.Manifest.RequiredAdapterKey, StringComparison.Ordinal))
            throw new WellSiteAutoPilotException("GUIDED_DRAFT_PROVIDER_IMMUTABLE", FailureKind.Validation,
                "A guided draft keeps the provider it was created for. Copy the contract into a new draft to target another provider.");
        if (!string.Equals(Content.Manifest.ModuleId, content.Manifest.ModuleId, StringComparison.Ordinal) ||
            !string.Equals(Content.Manifest.Version, content.Manifest.Version, StringComparison.Ordinal) ||
            Content.Manifest.EntryPoint != content.Manifest.EntryPoint)
            throw new WellSiteAutoPilotException("GUIDED_DRAFT_IDENTITY_IMMUTABLE", FailureKind.Validation,
                "A guided draft edit must preserve the module identity and version.");
        // Where the module came from is the server's record, so an edit neither drops nor rewrites it.
        return this with { Content = content with { Origin = Content.Origin }, Revision = checked(Revision + 1) };
    }

    /// <summary>
    /// The next revision of a code draft, from a newer copy of its project: the code is written offline, so a change, such as
    /// one a reviewer asked for, comes back by importing the project again into the same draft. It stays the same module
    /// (identity, version, runtime and provider); its code and entry point may change.
    /// </summary>
    public GuidedModuleDraft ReplaceCode(int expectedRevision, GuidedModuleDraftContent content)
    {
        ArgumentNullException.ThrowIfNull(content);
        if (Content.Code is null)
            throw new WellSiteAutoPilotException("GUIDED_DRAFT_IS_RULES", FailureKind.Validation,
                "This draft is built in the app. Import the project as a new draft instead.");
        RequireRevision(expectedRevision);
        if (content.Code is null)
            throw new WellSiteAutoPilotException("GUIDED_DRAFT_IS_CODE", FailureKind.Validation,
                "This draft is code. Import a code project to update it.");
        if (!string.Equals(Content.Manifest.RequiredAdapterKey, content.Manifest.RequiredAdapterKey, StringComparison.Ordinal))
            throw new WellSiteAutoPilotException("GUIDED_DRAFT_PROVIDER_IMMUTABLE", FailureKind.Validation,
                "The project is for another provider than this draft.");
        if (!string.Equals(Content.Manifest.ModuleId, content.Manifest.ModuleId, StringComparison.Ordinal) ||
            !string.Equals(Content.Manifest.Version, content.Manifest.Version, StringComparison.Ordinal) ||
            Content.Manifest.Runtime != content.Manifest.Runtime)
            throw new WellSiteAutoPilotException("GUIDED_DRAFT_IDENTITY_IMMUTABLE", FailureKind.Validation,
                "The project is another module, version or runtime than this draft. Import it as a new draft instead.");
        return this with { Content = content with { Origin = Content.Origin }, Revision = checked(Revision + 1) };
    }

    /// <summary>Packages the draft's rules and runs the author's scenarios against them as review evidence.</summary>
    public async Task<GuidedModuleSubmission> PrepareRulesSubmissionAsync(
        int expectedRevision, IReadOnlyList<Rules.RulesCase> cases, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(cases);
        RequireRules();
        RequireRevision(expectedRevision);
        if (Content.RulesJson is not { } json)
            throw new WellSiteAutoPilotException("GUIDED_RULES_MISSING", FailureKind.Validation,
                "This draft has no rules to submit.");
        var definition = Rules.RulesDefinition.Parse(json);
        var evidence = Rules.GuidedRulesCases.Run(definition,
            Content.Manifest.DataRequirements.Select(Rules.RulesInput.From).ToArray(), cases);
        var artifact = await Rules.RulesPackageBuilder.BuildAsync(Content.Manifest, definition, cancellationToken);
        return new(Id, Revision, artifact, Rules.GuidedRulesCases.ToJson(evidence));
    }

    /// <summary>Runs the author's scenarios against this revision's rules and reports each one; nothing is saved or submitted.</summary>
    public IReadOnlyList<Rules.RulesCaseCheck> CheckRulesCases(int expectedRevision, IReadOnlyList<Rules.RulesCase> cases)
    {
        ArgumentNullException.ThrowIfNull(cases);
        RequireRules();
        RequireRevision(expectedRevision);
        if (Content.RulesJson is not { } json)
            throw new WellSiteAutoPilotException("GUIDED_RULES_MISSING", FailureKind.Validation,
                "This draft has no rules to try.");
        return Rules.GuidedRulesCases.Check(Rules.RulesDefinition.Parse(json),
            Content.Manifest.DataRequirements.Select(Rules.RulesInput.From).ToArray(), cases);
    }

    /// <summary>
    /// Builds this revision's code into its package. A code draft is submitted with no scenario results: its code cannot run
    /// before it is reviewed, so testing it is the reviewer's reading and the author's own tests offline.
    /// </summary>
    public async Task<GuidedModuleSubmission> PrepareCodeSubmissionAsync(int expectedRevision, GuidedModuleCodeBuilder builder,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(builder);
        if (Content.Code is null)
            throw new WellSiteAutoPilotException("GUIDED_CODE_MISSING", FailureKind.Validation,
                "This draft has rules, which are submitted with their scenarios.");
        RequireRevision(expectedRevision);
        return new(Id, Revision, await builder.BuildAsync(Content, cancellationToken), "[]");
    }

    /// <summary>
    /// Refuses what only a rules draft can do (editing in the app, scenarios, preview, a .NET download): a code draft is
    /// changed offline and imported again.
    /// </summary>
    public void RequireRules()
    {
        if (Content.Code is not null)
            throw new WellSiteAutoPilotException("GUIDED_DRAFT_IS_CODE", FailureKind.Validation,
                "This draft is code written offline. Change it offline and import the project again.");
    }

    internal void RequireRevision(int expectedRevision)
    {
        if (expectedRevision != Revision)
            throw new WellSiteAutoPilotException("GUIDED_DRAFT_REVISION_CONFLICT", FailureKind.Conflict,
                "The guided draft changed. Reload it before retrying.");
    }
}

/// <summary>A draft revision's package and the author's scenario results, as stored for review.</summary>
public sealed record GuidedModuleSubmission(Guid DraftId, int DraftRevision, GuidedModuleArtifact Artifact, string EvidenceJson);
