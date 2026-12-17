using WellSiteAutoPilot.Application.Security;

namespace WellSiteAutoPilot.Application.Logic;

public interface IGuidedModuleDraftRepository
{
    Task<IReadOnlyList<GuidedModuleDraft>> ListOwnedAsync(AccessSubject subject, int offset, int limit, string? adapterKey = null,
        CancellationToken cancellationToken = default);
    Task<GuidedModuleDraft?> FindOwnedAsync(Guid id, AccessSubject subject, CancellationToken cancellationToken = default);
    Task AddOwnedAsync(GuidedModuleDraft draft, AccessSubject subject, SecurityActorContext actor, CancellationToken cancellationToken = default);
    Task UpdateOwnedAsync(GuidedModuleDraft draft, int expectedRevision, AccessSubject subject, SecurityActorContext actor,
        CancellationToken cancellationToken = default);
    /// <summary>Removes an owned draft that was never submitted. Submitted drafts are review evidence and are kept.</summary>
    Task DeleteOwnedAsync(GuidedModuleDraft draft, int expectedRevision, AccessSubject subject, SecurityActorContext actor,
        CancellationToken cancellationToken = default);
    Task<IReadOnlyList<GuidedModuleReviewItem>> ListPendingSubmissionsAsync(AccessSubject subject, int offset, int limit,
        CancellationToken cancellationToken = default);
    Task<GuidedModuleReviewSnapshot?> FindSubmissionAsync(Guid id, int revision, AccessSubject subject, CancellationToken cancellationToken = default);
    Task<GuidedModuleReviewSummary> RequestChangesAsync(Guid id, int revision, string reason, AccessSubject subject,
        SecurityActorContext actor, CancellationToken cancellationToken = default);
    /// <summary>The owner takes a pending revision back from review; the submission stays as history.</summary>
    Task<GuidedModuleReviewSummary> WithdrawOwnedAsync(Guid id, int revision, AccessSubject subject,
        SecurityActorContext actor, CancellationToken cancellationToken = default);
    Task<GuidedModuleSubmissionReceipt> SubmitOwnedAsync(GuidedModuleDraft draft, GuidedModuleSubmission submission,
        AccessSubject subject, SecurityActorContext actor, CancellationToken cancellationToken = default);
}
