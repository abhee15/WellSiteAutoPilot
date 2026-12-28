using System.Data;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using WellSiteAutoPilot.Application.Logic;
using WellSiteAutoPilot.Application.Security;
using WellSiteAutoPilot.Failures;
using WellSiteAutoPilot.Domain.Logic;
using WellSiteAutoPilot.Persistence.Audit;
using WellSiteAutoPilot.Persistence.Security;

namespace WellSiteAutoPilot.Persistence.Logic;

public sealed class GuidedModuleDraftRepository(WellSiteAutoPilotDbContext db, TimeProvider clock) : IGuidedModuleDraftRepository
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() }
    };

    public async Task<GuidedModuleDraft?> FindOwnedAsync(Guid id, AccessSubject subject, CancellationToken cancellationToken = default)
    {
        var entity = await OwnedDrafts(subject).SingleOrDefaultAsync(item => item.Id == id, cancellationToken);
        if (entity is null) return null;
        var reviews = await LoadLatestReviewsAsync([id], cancellationToken);
        return ToDraft(entity) with { LatestReview = reviews.GetValueOrDefault(id) };
    }

    public async Task<IReadOnlyList<GuidedModuleDraft>> ListOwnedAsync(AccessSubject subject, int offset, int limit,
        string? adapterKey = null, CancellationToken cancellationToken = default)
    {
        var drafts = OwnedDrafts(subject);
        // The provider lives in the manifest; the filter runs before paging so every page holds only that provider's drafts.
        if (adapterKey is not null)
            drafts = drafts.Where(item => EF.Functions.JsonContains(item.ContentJson,
                JsonSerializer.Serialize(new { manifest = new { requiredAdapterKey = adapterKey } })));
        var entities = await drafts.OrderByDescending(item => item.UpdatedAtUtc).ThenBy(item => item.Id)
            .Skip(offset).Take(limit).ToArrayAsync(cancellationToken);
        var ids = entities.Select(item => item.Id).ToArray();
        var reviews = await LoadLatestReviewsAsync(ids, cancellationToken);
        return entities.Select(item => ToDraft(item) with { LatestReview = reviews.GetValueOrDefault(item.Id) }).ToArray();
    }

    private async Task<IReadOnlyDictionary<Guid, GuidedModuleReviewSummary>> LoadLatestReviewsAsync(Guid[] draftIds,
        CancellationToken cancellationToken)
    {
        if (draftIds.Length == 0) return new Dictionary<Guid, GuidedModuleReviewSummary>();
        var submissions = await db.GuidedModuleSubmissions.AsNoTracking()
            .Where(item => draftIds.Contains(item.DraftId))
            .Select(item => new
            {
                item.DraftId, item.Revision, item.PackageSha256, item.SubmittedAtUtc, item.ReviewDecision,
                item.DecisionAtUtc, item.DecisionByIdentity, item.DecisionReason
            }).ToArrayAsync(cancellationToken);
        var hashes = submissions.Select(item => item.PackageSha256).Distinct().ToArray();
        var approved = (await db.LogicModules.AsNoTracking()
            .Where(module => hashes.Contains(module.PackageSha256) && module.TrustStatus != nameof(LogicModuleTrustStatus.Untrusted))
            .Select(module => module.PackageSha256).Distinct().ToArrayAsync(cancellationToken)).ToHashSet(StringComparer.Ordinal);
        return submissions.GroupBy(item => item.DraftId).ToDictionary(group => group.Key, group =>
        {
            var latest = group.MaxBy(item => item.Revision)!;
            return new GuidedModuleReviewSummary(latest.Revision,
                ReviewStatus(latest.ReviewDecision, approved.Contains(latest.PackageSha256)), latest.SubmittedAtUtc,
                latest.DecisionAtUtc, latest.DecisionByIdentity, latest.DecisionReason);
        });
    }

    // A submission's own decision comes first: approval is recorded per package hash, so identical bytes resubmitted
    // as a later revision and approved there must not relabel an earlier revision that was returned or withdrawn.
    private static GuidedModuleReviewStatus ReviewStatus(string decision, bool approved) => decision switch
    {
        GuidedModuleReview.ChangesRequestedDecision => GuidedModuleReviewStatus.ChangesRequested,
        GuidedModuleReview.WithdrawnDecision => GuidedModuleReviewStatus.Withdrawn,
        _ => approved ? GuidedModuleReviewStatus.Approved : GuidedModuleReviewStatus.InReview
    };

    private IQueryable<GuidedModuleDraftEntity> OwnedDrafts(AccessSubject subject)
    {
        var authorized = ScopedAccessQueries.DeploymentGrants(db, subject.UserId, WellSitePermissions.GuidedDraftManage,
            subject.Groups, clock.GetUtcNow());
        return db.GuidedModuleDrafts.AsNoTracking().Where(item => item.OwnerUserId == subject.UserId && authorized.Any());
    }

    private static GuidedModuleDraft ToDraft(GuidedModuleDraftEntity entity) =>
        new(entity.Id, entity.OwnerUserId, entity.Revision, JsonSerializer.Deserialize<GuidedModuleDraftContent>(entity.ContentJson, Json)!)
        { UpdatedAtUtc = entity.UpdatedAtUtc };

    public Task AddOwnedAsync(GuidedModuleDraft draft, AccessSubject subject, SecurityActorContext actor,
        CancellationToken cancellationToken = default) =>
        WriteAsync(draft, subject, actor, "guided-draft.created", () =>
        {
            if (draft.Id == Guid.Empty || draft.Revision != 1) throw Conflict();
            db.GuidedModuleDrafts.Add(new()
            {
                Id = draft.Id, OwnerUserId = draft.OwnerUserId, Revision = draft.Revision,
                ContentJson = JsonSerializer.Serialize(draft.Content, Json), UpdatedAtUtc = clock.GetUtcNow()
            });
            return Task.CompletedTask;
        }, cancellationToken);

    public Task UpdateOwnedAsync(GuidedModuleDraft draft, int expectedRevision, AccessSubject subject, SecurityActorContext actor,
        CancellationToken cancellationToken = default) =>
        WriteAsync(draft, subject, actor, "guided-draft.edited", async () =>
        {
            if (expectedRevision < 1 || draft.Revision != (long)expectedRevision + 1) throw Conflict();
            if (await HasPendingReviewAsync(draft.Id, cancellationToken))
                throw new WellSiteAutoPilotException("GUIDED_DRAFT_IN_REVIEW", FailureKind.Conflict,
                    "This draft is in review. Wait for a decision before editing it.");
            var content = JsonSerializer.Serialize(draft.Content, Json);
            var changed = await db.GuidedModuleDrafts
                .Where(item => item.Id == draft.Id && item.OwnerUserId == subject.UserId && item.Revision == expectedRevision)
                .ExecuteUpdateAsync(set => set.SetProperty(item => item.Revision, draft.Revision)
                    .SetProperty(item => item.ContentJson, content)
                    .SetProperty(item => item.UpdatedAtUtc, clock.GetUtcNow()), cancellationToken);
            if (changed != 1) throw Conflict();
        }, cancellationToken);

    public Task DeleteOwnedAsync(GuidedModuleDraft draft, int expectedRevision, AccessSubject subject, SecurityActorContext actor,
        CancellationToken cancellationToken = default) =>
        WriteAsync(draft, subject, actor, "guided-draft.deleted", async () =>
        {
            if (expectedRevision < 1 || draft.Revision != expectedRevision) throw Conflict();
            // A submission is what a reviewer approved; the draft behind it stays so that evidence keeps its origin.
            if (await db.GuidedModuleSubmissions.AsNoTracking().AnyAsync(item => item.DraftId == draft.Id, cancellationToken))
                throw new WellSiteAutoPilotException("GUIDED_DRAFT_SUBMITTED", FailureKind.Conflict,
                    "A submitted draft is kept as review evidence and cannot be deleted.");
            var deleted = await db.GuidedModuleDrafts
                .Where(item => item.Id == draft.Id && item.OwnerUserId == subject.UserId && item.Revision == expectedRevision)
                .ExecuteDeleteAsync(cancellationToken);
            if (deleted != 1) throw Conflict();
        }, cancellationToken);

    public async Task<IReadOnlyList<GuidedModuleReviewItem>> ListPendingSubmissionsAsync(AccessSubject subject, int offset, int limit,
        CancellationToken cancellationToken = default)
    {
        var reviewed = db.LogicModules.Where(module => module.TrustStatus != nameof(LogicModuleTrustStatus.Untrusted));
        // The immutable package supplies the original name, including for existing submissions.
        // Filter and page before fetching the bounded guided packages. Evidence stays on the detail path.
        var page = await ReviewableSubmissions(subject)
            .Where(item => item.ReviewDecision == GuidedModuleReview.PendingDecision &&
                !reviewed.Any(module => module.PackageSha256 == item.PackageSha256))
            .OrderByDescending(item => item.SubmittedAtUtc).ThenBy(item => item.DraftId).ThenByDescending(item => item.Revision)
            .Skip(offset).Take(limit)
            .Select(item => new { item.DraftId, item.Revision, item.SubmittedAtUtc, item.PackageSha256, item.PackageBytes })
            .ToArrayAsync(cancellationToken);
        var items = new List<GuidedModuleReviewItem>(page.Length);
        foreach (var item in page)
        {
            var package = await InspectSubmissionAsync(item.PackageBytes, item.PackageSha256, cancellationToken);
            items.Add(new(item.DraftId, item.Revision, package.Manifest.DisplayName, item.SubmittedAtUtc));
        }
        return items;
    }

    private IQueryable<GuidedModuleSubmissionEntity> ReviewableSubmissions(AccessSubject subject)
    {
        var authorized = ScopedAccessQueries.DeploymentGrants(db, subject.UserId, WellSitePermissions.GuidedDraftReview,
            subject.Groups, clock.GetUtcNow());
        return db.GuidedModuleSubmissions.AsNoTracking().Where(_ => authorized.Any());
    }

    private static async Task<InspectedLogicModulePackage> InspectSubmissionAsync(byte[] bytes, string packageSha256,
        CancellationToken cancellationToken)
    {
        using var source = new MemoryStream(bytes);
        var inspected = await LogicModulePackageReader.ReadAsync(source, cancellationToken);
        // Guided authoring submits rules packages and code packages that carry their source; anything else was not
        // produced by this workflow.
        if (inspected.Sha256 != packageSha256 ||
            (inspected.RulesModule is null && GuidedModuleCodeBuilder.SourceOf(inspected, bytes) is null))
            throw new WellSiteAutoPilotException("GUIDED_SUBMISSION_INVALID", FailureKind.Conflict, "The reviewed package could not be verified.");
        return inspected;
    }

    public async Task<GuidedModuleReviewSnapshot?> FindSubmissionAsync(Guid id, int revision, AccessSubject subject,
        CancellationToken cancellationToken = default)
    {
        var entity = await ReviewableSubmissions(subject)
            .SingleOrDefaultAsync(item => item.DraftId == id && item.Revision == revision, cancellationToken);
        if (entity is null) return null;
        var approved = await db.LogicModules.AsNoTracking().AnyAsync(module => module.PackageSha256 == entity.PackageSha256 &&
            module.TrustStatus != nameof(LogicModuleTrustStatus.Untrusted), cancellationToken);
        var inspected = await InspectSubmissionAsync(entity.PackageBytes, entity.PackageSha256, cancellationToken);
        // The origin is the draft's history, set once when the draft was made, so the draft's current content holds it.
        var draftContent = await db.GuidedModuleDrafts.AsNoTracking().Where(item => item.Id == id)
            .Select(item => item.ContentJson).SingleOrDefaultAsync(cancellationToken);
        var origin = draftContent is null ? null : JsonSerializer.Deserialize<GuidedModuleDraftContent>(draftContent, Json)?.Origin;
        return new(id, revision, entity.PackageSha256, entity.SubmittedAtUtc, entity.PackageBytes, inspected.ManifestJson,
            inspected.RulesModule?.Definition.ToJson(), entity.EvidenceJson,
            inspected.RulesModule is null ? GuidedModuleCodeBuilder.SourceOf(inspected, entity.PackageBytes) : null)
        {
            Status = ReviewStatus(entity.ReviewDecision, approved), DecidedAtUtc = entity.DecisionAtUtc,
            DecisionBy = entity.DecisionByIdentity, Reason = entity.DecisionReason, Origin = origin
        };
    }

    public Task<GuidedModuleReviewSummary> RequestChangesAsync(Guid id, int revision, string reason,
        AccessSubject subject, SecurityActorContext actor, CancellationToken cancellationToken = default) =>
        DecidePendingAsync(id, revision, WellSitePermissions.GuidedDraftReview, ownerOnly: false,
            GuidedModuleReview.ChangesRequestedDecision, GuidedModuleReviewStatus.ChangesRequested, reason,
            "guided-submission.changes-requested", subject, actor, cancellationToken);

    public Task<GuidedModuleReviewSummary> WithdrawOwnedAsync(Guid id, int revision, AccessSubject subject,
        SecurityActorContext actor, CancellationToken cancellationToken = default) =>
        DecidePendingAsync(id, revision, WellSitePermissions.GuidedDraftManage, ownerOnly: true,
            GuidedModuleReview.WithdrawnDecision, GuidedModuleReviewStatus.Withdrawn, reason: null,
            "guided-submission.withdrawn", subject, actor, cancellationToken);

    /// <summary>
    /// Closes a pending submission without approving it. The serializable transaction locks the submission and reads
    /// the package's catalog state, while approval locks the catalog row and reads the submission decision, so
    /// PostgreSQL lets only one of two concurrent decisions commit. An owner-only decision also locks the owner's
    /// draft row, the row that edit and submit write.
    /// </summary>
    private async Task<GuidedModuleReviewSummary> DecidePendingAsync(Guid id, int revision, string permission,
        bool ownerOnly, string decision, GuidedModuleReviewStatus status, string? reason, string auditAction,
        AccessSubject subject, SecurityActorContext actor, CancellationToken cancellationToken)
    {
        RequireBoundActor(subject, actor);
        try
        {
            await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);
            await GrantWriteGuard.RequireDeploymentAsync(db, subject, permission, clock, cancellationToken);
            // Another author's draft reads as missing, so a withdrawal cannot probe which drafts exist.
            if (ownerOnly && await db.GuidedModuleDrafts.FromSqlInterpolated($"""
                    SELECT * FROM logic.guided_module_drafts
                     WHERE "Id" = {id} AND "OwnerUserId" = {subject.UserId}
                     FOR UPDATE
                    """).AsNoTracking().SingleOrDefaultAsync(cancellationToken) is null)
                throw SubmissionNotFound();
            var submission = await db.GuidedModuleSubmissions.FromSqlInterpolated($"""
                SELECT * FROM logic.guided_module_submissions
                 WHERE "DraftId" = {id} AND "Revision" = {revision}
                 FOR UPDATE
                """).AsNoTracking().SingleOrDefaultAsync(cancellationToken);
            if (submission is null) throw SubmissionNotFound();
            // The row locks can wait on another writer; recheck current authority.
            await GrantWriteGuard.RequireDeploymentAsync(db, subject, permission, clock, cancellationToken);
            if (submission.ReviewDecision != GuidedModuleReview.PendingDecision ||
                await db.LogicModules.AsNoTracking().AnyAsync(module => module.PackageSha256 == submission.PackageSha256 &&
                    module.TrustStatus != nameof(LogicModuleTrustStatus.Untrusted), cancellationToken))
                throw new WellSiteAutoPilotException("GUIDED_SUBMISSION_NOT_PENDING", FailureKind.Conflict,
                    "This submitted revision is no longer waiting for review.");

            var now = clock.GetUtcNow();
            var identity = actor.IdentityName.Trim();
            var changed = await db.GuidedModuleSubmissions
                .Where(item => item.DraftId == id && item.Revision == revision &&
                    item.ReviewDecision == GuidedModuleReview.PendingDecision)
                .ExecuteUpdateAsync(set => set
                    .SetProperty(item => item.ReviewDecision, decision)
                    .SetProperty(item => item.DecisionAtUtc, now)
                    .SetProperty(item => item.DecisionByUserId, subject.UserId)
                    .SetProperty(item => item.DecisionByIdentity, identity)
                    .SetProperty(item => item.DecisionReason, reason), cancellationToken);
            if (changed != 1) throw Conflict();
            db.AuditEvents.Add(new AuditEventEntity
            {
                Id = Guid.NewGuid(), OccurredAtUtc = now, ActorUserId = subject.UserId,
                ActorIdentity = identity, CorrelationId = actor.CorrelationId,
                Action = auditAction, TargetType = "guided-submission",
                TargetId = $"{id:D}/{revision}", DetailsJson = JsonSerializer.Serialize(new { id, revision, Reason = reason })
            });
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return new(revision, status, submission.SubmittedAtUtc, now, identity, reason);
        }
        catch (Exception error) when (error.GetBaseException() is PostgresException postgres &&
            postgres.SqlState is PostgresErrorCodes.SerializationFailure or PostgresErrorCodes.DeadlockDetected or
                PostgresErrorCodes.UniqueViolation)
        {
            throw new WellSiteAutoPilotException("GUIDED_SUBMISSION_REVIEW_CONFLICT", FailureKind.Conflict,
                "The review decision changed. Reload it before retrying.", innerException: error);
        }
    }

    private static WellSiteAutoPilotException SubmissionNotFound() =>
        new("GUIDED_SUBMISSION_NOT_FOUND", FailureKind.NotFound, "The guided submission was not found.");

    public async Task<GuidedModuleSubmissionReceipt> SubmitOwnedAsync(GuidedModuleDraft draft, GuidedModuleSubmission submission,
        AccessSubject subject, SecurityActorContext actor, CancellationToken cancellationToken = default)
    {
        if (submission.DraftId != draft.Id || submission.DraftRevision != draft.Revision) throw Conflict();
        GuidedModuleSubmissionReceipt? receipt = null;
        await WriteAsync(draft, subject, actor, "guided-draft.submitted", async () =>
        {
            // Lock the same row that edit updates, then compare the saved revision.
            var current = await db.GuidedModuleDrafts.FromSqlInterpolated($"""
                SELECT * FROM logic.guided_module_drafts
                 WHERE "Id" = {draft.Id} AND "OwnerUserId" = {subject.UserId}
                 FOR UPDATE
                """).AsNoTracking().SingleOrDefaultAsync(cancellationToken);
            if (current is null || current.Revision != draft.Revision) throw Conflict();

            if (await HasPendingReviewAsync(draft.Id, cancellationToken))
                throw new WellSiteAutoPilotException("GUIDED_DRAFT_IN_REVIEW", FailureKind.Conflict,
                    "This draft already has a revision in review.");

            var existing = await db.GuidedModuleSubmissions.AsNoTracking()
                .SingleOrDefaultAsync(item => item.DraftId == draft.Id && item.Revision == draft.Revision, cancellationToken);
            if (existing is not null)
                throw new WellSiteAutoPilotException("GUIDED_DRAFT_ALREADY_SUBMITTED", FailureKind.Conflict,
                    "This draft revision was already submitted.");

            var now = clock.GetUtcNow();
            var hash = submission.Artifact.Package.Sha256;
            db.GuidedModuleSubmissions.Add(new()
            {
                DraftId = draft.Id, Revision = draft.Revision, PackageSha256 = hash,
                PackageBytes = submission.Artifact.Bytes.ToArray(),
                EvidenceJson = submission.EvidenceJson, SubmittedAtUtc = now,
                ReviewDecision = GuidedModuleReview.PendingDecision
            });
            receipt = new(draft.Id, draft.Revision, hash, now);
        }, cancellationToken);
        return receipt!;
    }

    private Task<bool> HasPendingReviewAsync(Guid draftId, CancellationToken cancellationToken)
    {
        var approved = db.LogicModules.Where(module => module.TrustStatus != nameof(LogicModuleTrustStatus.Untrusted));
        return db.GuidedModuleSubmissions.AsNoTracking().AnyAsync(item => item.DraftId == draftId &&
            item.ReviewDecision == GuidedModuleReview.PendingDecision &&
            !approved.Any(module => module.PackageSha256 == item.PackageSha256), cancellationToken);
    }

    private static void RequireBoundActor(AccessSubject subject, SecurityActorContext actor)
    {
        if (subject.UserId == Guid.Empty || actor.UserId != subject.UserId || string.IsNullOrWhiteSpace(actor.IdentityName) ||
            actor.IdentityName.Length > 256 || actor.IdentityName.Any(char.IsControl) ||
            (actor.CorrelationId is { } correlation && (string.IsNullOrWhiteSpace(correlation) || correlation.Length > 128 ||
                correlation.Any(char.IsControl))))
            throw new WellSiteAutoPilotException("SECURITY_REQUEST_SUBJECT_INVALID", FailureKind.Authorization,
                "A bound authenticated user is required.");
    }

    private async Task WriteAsync(GuidedModuleDraft draft, AccessSubject subject, SecurityActorContext actor,
        string action, Func<Task> write, CancellationToken cancellationToken)
    {
        if (subject.UserId == Guid.Empty || actor.UserId != subject.UserId || draft.OwnerUserId != subject.UserId)
            throw new WellSiteAutoPilotException("GUIDED_DRAFT_ACCESS_DENIED", FailureKind.Authorization, "Draft owner access is required.");

        try
        {
            await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);
            await GrantWriteGuard.RequireDeploymentAsync(db, subject, WellSitePermissions.GuidedDraftManage, clock, cancellationToken);
            await write();
            db.AuditEvents.Add(new AuditEventEntity
            {
                Id = Guid.NewGuid(), OccurredAtUtc = clock.GetUtcNow(), ActorUserId = subject.UserId,
                ActorIdentity = actor.IdentityName, CorrelationId = actor.CorrelationId,
                Action = action, TargetType = "guided-draft", TargetId = draft.Id.ToString("D"),
                DetailsJson = JsonSerializer.Serialize(new { draft.Revision })
            });
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        catch (Exception error) when (error.GetBaseException() is PostgresException postgres &&
            postgres.SqlState is PostgresErrorCodes.SerializationFailure or PostgresErrorCodes.DeadlockDetected or PostgresErrorCodes.UniqueViolation)
        {
            throw new WellSiteAutoPilotException("GUIDED_DRAFT_REVISION_CONFLICT", FailureKind.Conflict,
                "The draft or its authority changed. Reload it before retrying.", innerException: error);
        }
    }

    private static WellSiteAutoPilotException Conflict() =>
        new("GUIDED_DRAFT_REVISION_CONFLICT", FailureKind.Conflict, "The guided draft changed. Reload it before retrying.");
}
