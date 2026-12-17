using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using WellSiteAutoPilot.Application.Logic;
using WellSiteAutoPilot.Application.Security;
using WellSiteAutoPilot.Domain.Logic;
using WellSiteAutoPilot.Domain.Security;
using WellSiteAutoPilot.Failures;
using WellSiteAutoPilot.Persistence;
using WellSiteAutoPilot.Persistence.Logic;
using WellSiteAutoPilot.Persistence.Security;

internal static class GuidedModuleReviewLifecycleChecks
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() }
    };

    /// <summary>
    /// Each party in the lifecycle is its own principal holding only the permission its step needs, so the check
    /// proves the authorization boundaries and does not depend on grants that earlier suites change on shared users.
    /// </summary>
    public static async Task RunAsync(DbContextOptions<WellSiteAutoPilotDbContext> options, TimeProvider clock)
    {
        // Later suites share this database and check global invariants (legacy grant migration compares every active
        // user with legacy access), so these fixture principals step aside even when a check fails.
        var principals = new List<Guid>();
        try { await RunLifecycleAsync(options, clock, principals); }
        finally { await RetirePrincipalsAsync(options, principals); }
    }

    private static async Task RunLifecycleAsync(DbContextOptions<WellSiteAutoPilotDbContext> options, TimeProvider clock,
        List<Guid> principals)
    {
        var now = clock.GetUtcNow();
        var draftId = Guid.NewGuid();
        var sample = GuidedModuleSamples.Find("cygnet-low-fillage-review");
        using var manifestSource = new MemoryStream(Encoding.UTF8.GetBytes(sample.ManifestJson));
        var manifest = await LogicModuleManifestReader.ReadDraftAsync(manifestSource);
        var content = new GuidedModuleDraftContent(manifest, RulesJson: sample.RulesJson,
            ScenariosJson: sample.ScenariosJson);
        // Unique hashes: earlier suites in the shared CI database register trusted modules with
        // fixed hashes such as 'a' x 64, which would make this submission look approved.
        var firstHash = UniqueHash();

        var (authorId, authorIdentity) = await CreatePrincipalAsync(options, principals, now, "guided-author",
            WellSitePermissions.GuidedDraftManage);
        var (reviewerId, reviewerIdentity) = await CreatePrincipalAsync(options, principals, now, "guided-reviewer",
            WellSitePermissions.GuidedDraftReview);
        await using (var setup = new WellSiteAutoPilotDbContext(options))
        {
            setup.GuidedModuleDrafts.Add(new GuidedModuleDraftEntity
            {
                Id = draftId, OwnerUserId = authorId, Revision = 1,
                ContentJson = JsonSerializer.Serialize(content, Json), UpdatedAtUtc = now
            });
            setup.GuidedModuleSubmissions.Add(new GuidedModuleSubmissionEntity
            {
                DraftId = draftId, Revision = 1, PackageSha256 = firstHash,
                PackageBytes = [1], EvidenceJson = "{}", SubmittedAtUtc = now
            });
            await setup.SaveChangesAsync();
        }

        var author = new AccessSubject(authorId);
        var authorActor = new SecurityActorContext(authorId, authorIdentity, "guided-author-lifecycle");
        var reviewerSubject = new AccessSubject(reviewerId);
        var reviewerActor = new SecurityActorContext(reviewerId, reviewerIdentity, "guided-review-lifecycle");

        // Owning a draft only requires authoring permission. The author can see
        // the review state without receiving access to the reviewer queue.
        await using (var ownerRead = new WellSiteAutoPilotDbContext(options))
        {
            var repository = new GuidedModuleDraftRepository(ownerRead, clock);
            var owned = await repository.FindOwnedAsync(draftId, author) ??
                throw new InvalidOperationException("The author could not read the submitted draft.");
            if (owned.LatestReview is not { Status: GuidedModuleReviewStatus.InReview, Revision: 1 })
                throw new InvalidOperationException("The owner did not receive the pending review state.");
            await ExpectAsync(() => repository.UpdateOwnedAsync(owned.Edit(1, content), 1, author, authorActor),
                "GUIDED_DRAFT_IN_REVIEW");
        }

        const string feedback = "Add a boundary scenario and show the expected hold outcome.";
        // Authoring permission alone cannot decide a review, not even on the author's own submission.
        await using (var authorDecision = new WellSiteAutoPilotDbContext(options))
        {
            await ExpectAuthorizationAsync(() => new GuidedModuleDraftRepository(authorDecision, clock)
                .RequestChangesAsync(draftId, 1, feedback, author, authorActor));
        }

        await using (var reviewWrite = new WellSiteAutoPilotDbContext(options))
        {
            var decision = await new GuidedModuleDraftRepository(reviewWrite, clock)
                .RequestChangesAsync(draftId, 1, feedback, reviewerSubject, reviewerActor);
            if (decision.Status != GuidedModuleReviewStatus.ChangesRequested || decision.Reason != feedback)
                throw new InvalidOperationException("The change request did not return its durable decision.");
        }

        // The decision restores editing. Saving creates revision 2, while the
        // immutable revision-1 package and feedback remain review history.
        await using (var authorWrite = new WellSiteAutoPilotDbContext(options))
        {
            var repository = new GuidedModuleDraftRepository(authorWrite, clock);
            var returned = await repository.FindOwnedAsync(draftId, author) ??
                throw new InvalidOperationException("The returned draft was not visible to its author.");
            if (returned.LatestReview is not { Status: GuidedModuleReviewStatus.ChangesRequested, Reason: feedback })
                throw new InvalidOperationException("The author did not receive the review feedback.");
            await repository.UpdateOwnedAsync(returned.Edit(1, content), 1, author, authorActor);
        }

        await using (var resubmit = new WellSiteAutoPilotDbContext(options))
        {
            var secondHash = UniqueHash();
            resubmit.GuidedModuleSubmissions.Add(new GuidedModuleSubmissionEntity
            {
                DraftId = draftId, Revision = 2, PackageSha256 = secondHash,
                PackageBytes = [2], EvidenceJson = "{}", SubmittedAtUtc = now.AddMinutes(1)
            });
            await resubmit.SaveChangesAsync();
            var repository = new GuidedModuleDraftRepository(resubmit, clock);
            await ExpectAsync(() => repository.RequestChangesAsync(draftId, 1, "Repeat", reviewerSubject, reviewerActor),
                "GUIDED_SUBMISSION_NOT_PENDING");
            var latest = await repository.FindOwnedAsync(draftId, author) ??
                throw new InvalidOperationException("The resubmitted draft was not visible.");
            if (latest.Revision != 2 || latest.LatestReview is not { Revision: 2, Status: GuidedModuleReviewStatus.InReview })
                throw new InvalidOperationException("The new revision did not become the latest pending review.");
            var history = await resubmit.GuidedModuleSubmissions.AsNoTracking()
                .Where(item => item.DraftId == draftId).OrderBy(item => item.Revision).ToArrayAsync();
            if (history.Length != 2 || history[0].DecisionReason != feedback ||
                history[0].ReviewDecision != GuidedModuleReview.ChangesRequestedDecision ||
                history[1].ReviewDecision != GuidedModuleReview.PendingDecision)
                throw new InvalidOperationException("Resubmission rewrote or lost the earlier review evidence.");
            if (await resubmit.AuditEvents.CountAsync(item => item.Action == "guided-submission.changes-requested" &&
                    item.TargetId == $"{draftId:D}/1") != 1)
                throw new InvalidOperationException("The change request did not have exactly one audit record.");
        }

        await ConcurrentDecisionAsync(options, principals, clock, content, now);
        Console.WriteLine("Guided review return-to-author, immutable resubmission history, owner visibility, audit, and decision concurrency passed.");
    }

    private static async Task ConcurrentDecisionAsync(DbContextOptions<WellSiteAutoPilotDbContext> options,
        List<Guid> principals, TimeProvider clock, GuidedModuleDraftContent content, DateTimeOffset now)
    {
        // One principal may both request changes and approve, so the race is decided by the data, not by authority.
        var (deciderId, deciderIdentity) = await CreatePrincipalAsync(options, principals, now, "guided-decider",
            WellSitePermissions.GuidedDraftReview, WellSitePermissions.LogicManage);
        var draftId = Guid.NewGuid();
        var hash = UniqueHash();
        var moduleId = "guided-review-race-" + Guid.NewGuid().ToString("N");
        const string version = "1.0.0";
        await using (var setup = new WellSiteAutoPilotDbContext(options))
        {
            setup.GuidedModuleDrafts.Add(new GuidedModuleDraftEntity
            {
                Id = draftId, OwnerUserId = deciderId, Revision = 1,
                ContentJson = JsonSerializer.Serialize(content, Json), UpdatedAtUtc = now
            });
            setup.GuidedModuleSubmissions.Add(new GuidedModuleSubmissionEntity
            {
                DraftId = draftId, Revision = 1, PackageSha256 = hash,
                PackageBytes = [3], EvidenceJson = "{}", SubmittedAtUtc = now
            });
            setup.LogicModules.Add(new LogicModuleCatalogEntity
            {
                Id = Guid.NewGuid(), ModuleId = moduleId, Version = version, DisplayName = "Guided review race",
                Publisher = "Test", Runtime = content.Manifest.Runtime.ToString(),
                ExecutionProfile = content.Manifest.ExecutionProfile.ToString(), ManifestJson = "{}",
                PackageSha256 = hash, TrustStatus = LogicModuleTrustStatus.Untrusted.ToString(),
                IsEnabled = false, InstalledAtUtc = now
            });
            await setup.SaveChangesAsync();
        }

        var subject = new AccessSubject(deciderId);
        var actor = new SecurityActorContext(deciderId, deciderIdentity, "guided-review-race");
        var outcomes = await Task.WhenAll(RequestAsync(), ApproveAsync());
        if (outcomes.Count(result => result) != 1)
            throw new InvalidOperationException("Approve and request-changes did not produce exactly one winner.");

        await using var verify = new WellSiteAutoPilotDbContext(options);
        var submission = await verify.GuidedModuleSubmissions.AsNoTracking()
            .SingleAsync(item => item.DraftId == draftId && item.Revision == 1);
        var module = await verify.LogicModules.AsNoTracking().SingleAsync(item => item.ModuleId == moduleId);
        var changesWon = submission.ReviewDecision == GuidedModuleReview.ChangesRequestedDecision;
        var approvalWon = module.TrustStatus == LogicModuleTrustStatus.CustomerApproved.ToString() && module.IsEnabled;
        if (changesWon == approvalWon)
            throw new InvalidOperationException("The concurrent review decisions left an inconsistent final state.");

        async Task<bool> RequestAsync()
        {
            await using var writer = new WellSiteAutoPilotDbContext(options);
            try
            {
                await new GuidedModuleDraftRepository(writer, clock)
                    .RequestChangesAsync(draftId, 1, "Revise the boundary case.", subject, actor);
                return true;
            }
            catch (WellSiteAutoPilotException exception) when (exception.Kind == FailureKind.Conflict) { return false; }
        }

        async Task<bool> ApproveAsync()
        {
            await using var writer = new WellSiteAutoPilotDbContext(options);
            try
            {
                await new LogicModuleCatalogRepository(writer, clock).ChangeApprovalAuthorizedAsync(moduleId, version,
                    LogicModuleApprovalAction.Approve, "Reviewed", subject, actor);
                return true;
            }
            catch (WellSiteAutoPilotException exception) when (exception.Kind == FailureKind.Conflict) { return false; }
        }
    }

    private static async Task ExpectAsync(Func<Task> action, string code)
    {
        try { await action(); }
        catch (WellSiteAutoPilotException exception) when (exception.Code == code) { return; }
        throw new InvalidOperationException($"Expected guided review refusal {code}.");
    }

    private static async Task<(Guid Id, string Identity)> CreatePrincipalAsync(
        DbContextOptions<WellSiteAutoPilotDbContext> options, List<Guid> principals, DateTimeOffset now, string label,
        params string[] permissions)
    {
        var userId = Guid.NewGuid();
        principals.Add(userId);
        var roleId = Guid.NewGuid();
        var identity = label + "-" + userId.ToString("N");
        await using var setup = new WellSiteAutoPilotDbContext(options);
        setup.Users.Add(new UserEntity
        {
            Id = userId, IdentityKey = identity, IdentityName = identity,
            NormalizedIdentityName = identity.ToUpperInvariant(), IsActive = true,
            CreatedAtUtc = now, LastSeenAtUtc = now
        });
        setup.RoleDefinitions.Add(new RoleDefinitionEntity
        {
            Id = roleId, Key = identity, Name = identity, NormalizedName = identity.ToUpperInvariant(),
            IsActive = true, Revision = 1, CreatedAtUtc = now, UpdatedAtUtc = now
        });
        foreach (var permission in permissions)
            setup.RolePermissions.Add(new RolePermissionEntity { RoleId = roleId, Permission = permission });
        setup.AccessGrants.Add(new AccessGrantEntity
        {
            Id = Guid.NewGuid(), UserId = userId, RoleId = roleId, ScopeKind = "DeploymentWide",
            IsActive = true, Revision = 1, CreatedAtUtc = now, UpdatedAtUtc = now
        });
        await setup.SaveChangesAsync();
        return (userId, identity);
    }

    private static async Task RetirePrincipalsAsync(DbContextOptions<WellSiteAutoPilotDbContext> options,
        List<Guid> principals)
    {
        if (principals.Count == 0) return;
        await using var cleanup = new WellSiteAutoPilotDbContext(options);
        await cleanup.AccessGrants.Where(item => item.UserId != null && principals.Contains(item.UserId.Value))
            .ExecuteUpdateAsync(set => set.SetProperty(item => item.IsActive, false));
        await cleanup.Users.Where(item => principals.Contains(item.Id))
            .ExecuteUpdateAsync(set => set.SetProperty(item => item.IsActive, false));
    }

    private static async Task ExpectAuthorizationAsync(Func<Task> action)
    {
        try { await action(); }
        catch (WellSiteAutoPilotException exception) when (exception.Kind == FailureKind.Authorization) { return; }
        throw new InvalidOperationException("Expected an authorization refusal.");
    }

    private static string UniqueHash() => Guid.NewGuid().ToString("N") + Guid.NewGuid().ToString("N");
}
