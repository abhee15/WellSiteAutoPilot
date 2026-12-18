using WellSiteAutoPilot.Domain.Logic;
using WellSiteAutoPilot.Failures;

namespace WellSiteAutoPilot.Application.Logic;

/// <summary>
/// Saved authoring content: a portable typed contract (roles, inputs, outputs, parameters) and, once the author has
/// written them, the rules that make it runnable and the scenarios that test them. Only drafts with rules can be
/// tried or submitted.
/// </summary>
public sealed record GuidedModuleDraftContent(LogicModuleManifest Manifest, IReadOnlyList<GuidedSourceHint>? SourceHints = null,
    string? RulesJson = null, string? ScenariosJson = null);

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
        RequireRevision(expectedRevision);
        if (!string.Equals(Content.Manifest.RequiredAdapterKey, content.Manifest.RequiredAdapterKey, StringComparison.Ordinal))
            throw new WellSiteAutoPilotException("GUIDED_DRAFT_PROVIDER_IMMUTABLE", FailureKind.Validation,
                "A guided draft keeps the provider it was created for. Copy the contract into a new draft to target another provider.");
        if (!string.Equals(Content.Manifest.ModuleId, content.Manifest.ModuleId, StringComparison.Ordinal) ||
            !string.Equals(Content.Manifest.Version, content.Manifest.Version, StringComparison.Ordinal) ||
            Content.Manifest.EntryPoint != content.Manifest.EntryPoint)
            throw new WellSiteAutoPilotException("GUIDED_DRAFT_IDENTITY_IMMUTABLE", FailureKind.Validation,
                "A guided draft edit must preserve the module identity and version.");
        return this with { Content = content, Revision = checked(Revision + 1) };
    }

    /// <summary>Packages the draft's rules and runs the author's scenarios against them as review evidence.</summary>
    public async Task<GuidedModuleSubmission> PrepareRulesSubmissionAsync(
        int expectedRevision, IReadOnlyList<Rules.RulesCase> cases, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(cases);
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
        RequireRevision(expectedRevision);
        if (Content.RulesJson is not { } json)
            throw new WellSiteAutoPilotException("GUIDED_RULES_MISSING", FailureKind.Validation,
                "This draft has no rules to try.");
        return Rules.GuidedRulesCases.Check(Rules.RulesDefinition.Parse(json),
            Content.Manifest.DataRequirements.Select(Rules.RulesInput.From).ToArray(), cases);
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
