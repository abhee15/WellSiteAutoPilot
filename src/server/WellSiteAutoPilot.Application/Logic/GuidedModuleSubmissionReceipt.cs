namespace WellSiteAutoPilot.Application.Logic;

public enum GuidedModuleReviewStatus
{
    InReview = 0,
    ChangesRequested = 1,
    Approved = 2,
    /// <summary>The author took the revision back before a reviewer decided; it stays as history.</summary>
    Withdrawn = 3
}

public sealed record GuidedModuleReviewSummary(int Revision, GuidedModuleReviewStatus Status,
    DateTimeOffset SubmittedAtUtc, DateTimeOffset? DecidedAtUtc = null, string? DecisionBy = null,
    string? Reason = null);

public sealed record GuidedModuleSubmissionReceipt(Guid DraftId, int Revision, string PackageSha256,
    DateTimeOffset SubmittedAtUtc);

public sealed record GuidedModuleReviewItem(Guid DraftId, int Revision, string DisplayName, DateTimeOffset SubmittedAtUtc);

/// <summary>A submitted revision as its reviewer sees it: the exact package, its rules and the author's scenario results, as stored.</summary>
/// <summary>
/// A submitted revision as a reviewer reads it. A rules draft's revision carries its rules and the author's scenario
/// results; a code draft's carries the source the package was built from, in <see cref="CodeFiles"/>, and no rules.
/// </summary>
public sealed record GuidedModuleReviewSnapshot(Guid DraftId, int Revision, string PackageSha256, DateTimeOffset SubmittedAtUtc,
    ReadOnlyMemory<byte> PackageBytes, string ReviewedManifestJson, string? RulesJson, string RulesEvidenceJson,
    IReadOnlyList<GuidedModuleCodeFile>? CodeFiles = null)
{
    public required GuidedModuleReviewStatus Status { get; init; }
    public DateTimeOffset? DecidedAtUtc { get; init; }
    public string? DecisionBy { get; init; }
    public string? Reason { get; init; }

    /// <summary>What the module was made from, read from its draft; never part of what was reviewed or packaged.</summary>
    public GuidedModuleOrigin? Origin { get; init; }
}

public static class GuidedModuleReview
{
    public const int MaximumReasonLength = 2000;
    public const string PendingDecision = "Pending";
    public const string ChangesRequestedDecision = "ChangesRequested";
    public const string WithdrawnDecision = "Withdrawn";

    /// <summary>A decision that ends a submission's review without approving it.</summary>
    public static bool IsClosedWithoutApproval(string decision) =>
        decision is ChangesRequestedDecision or WithdrawnDecision;

    public static string ValidateChangeRequestReason(string? reason)
    {
        var trimmed = reason?.Trim();
        if (string.IsNullOrEmpty(trimmed))
            throw new WellSiteAutoPilot.Failures.WellSiteAutoPilotException("GUIDED_REVIEW_REASON_REQUIRED", WellSiteAutoPilot.Failures.FailureKind.Validation,
                "Describe the changes the author needs to make.");
        if (trimmed.Length > MaximumReasonLength || trimmed.Any(character =>
                char.IsControl(character) && character is not ('\r' or '\n' or '\t')))
            throw new WellSiteAutoPilot.Failures.WellSiteAutoPilotException("GUIDED_REVIEW_REASON_INVALID", WellSiteAutoPilot.Failures.FailureKind.Validation,
                $"The review feedback must be plain text of at most {MaximumReasonLength} characters.");
        return trimmed;
    }
}
