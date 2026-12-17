using Microsoft.EntityFrameworkCore;
using WellSiteAutoPilot.Application.ConfiguredLogic;
using WellSiteAutoPilot.Application.Logic;
using WellSiteAutoPilot.Application.Security;
using WellSiteAutoPilot.Domain.ConfiguredLogic;
using WellSiteAutoPilot.Failures;
using WellSiteAutoPilot.Persistence;
using WellSiteAutoPilot.Persistence.Assets;
using WellSiteAutoPilot.Persistence.ConfiguredLogic;
using WellSiteAutoPilot.Persistence.Logic;
using WellSiteAutoPilot.Persistence.Security;
using WellSiteAutoPilot.Tests.Shared;

/// <summary>
/// Exercises deleting Draft Configured Logic revisions: refusing non-Draft, stale and
/// unauthorized attempts, removing a single non-sole Draft revision, and removing the whole
/// never-activated definition when its only revision is deleted - all audited atomically.
/// </summary>
internal static class AuthorizedConfigurationDeleteChecks
{
    public static async Task<int> RunAsync(DbContextOptions<WellSiteAutoPilotDbContext> options, Guid configId,
        Guid activatedDefinitionId, AccessSubject subject, SecurityActorContext actor, Guid manageGrant, Guid readGrant)
    {
        // Earlier checks in this draft run take long enough that a Windows-group proof
        // captured at the start can exceed its one-minute freshness window by now; a real
        // caller re-verifies membership on every request, so refresh it the same way here.
        subject = subject.Groups is null ? subject
            : new AccessSubject(subject.UserId,
                new VerifiedWindowsGroupMembership(subject.UserId, subject.Groups.GroupIds, DateTimeOffset.UtcNow));
        var baseline = await AuditCountAsync();

        // Only Draft revisions can be deleted.
        var activated = await ReadAsync(activatedDefinitionId);
        var nonDraft = activated.Revisions.First(item => item.Status != ConfiguredLogicRevisionStatus.Draft);
        await ExpectAsync(() => ServiceAsync(service => service.DeleteRevisionAuthorizedAsync(
            activatedDefinitionId, nonDraft.Id, nonDraft.DraftVersion, subject, actor)), FailureKind.Conflict);

        var config = await ReadAsync(configId);
        var second = config.Revisions.Single(item => item.RevisionNumber == 2);

        // A stale draft version is refused.
        await ExpectAsync(() => ServiceAsync(service => service.DeleteRevisionAuthorizedAsync(
            configId, second.Id, second.DraftVersion + 1, subject, actor)), FailureKind.Conflict);

        // Revoking the write (Manage) grant refuses with Authorization while the record
        // remains visible via the still-active read grant; revoking the only grant that
        // carries Read makes the record itself invisible, so the refusal is NotFound - the
        // same "don't disclose existence" behavior every other authorized read path uses.
        await SetGrantAsync(manageGrant, false);
        try
        {
            await ExpectAsync(() => ServiceAsync(service => service.DeleteRevisionAuthorizedAsync(
                configId, second.Id, second.DraftVersion, subject, actor)), FailureKind.Authorization);
        }
        finally { await SetGrantAsync(manageGrant, true); }

        await SetGrantAsync(readGrant, false);
        try
        {
            await ExpectAsync(() => ServiceAsync(service => service.DeleteRevisionAuthorizedAsync(
                configId, second.Id, second.DraftVersion, subject, actor)), FailureKind.NotFound);
        }
        finally { await SetGrantAsync(readGrant, true); }

        if (await CountRevisionsAsync(configId) != 3 || await AuditCountAsync() != baseline)
            throw new InvalidOperationException("A denied delete changed persisted configuration or audit state.");

        // Deleting a non-sole Draft revision removes exactly that revision.
        await ServiceAsync(service => service.DeleteRevisionAuthorizedAsync(configId, second.Id, second.DraftVersion, subject, actor));
        config = await ReadAsync(configId);
        if (config.Revisions.Count != 2 || config.Revisions.Any(item => item.Id == second.Id) ||
            await AuditCountAsync() != baseline + 1)
            throw new InvalidOperationException("Deleting a non-sole Draft revision did not remove exactly that revision.");

        var first = config.Revisions.Single(item => item.RevisionNumber == 1);
        await ServiceAsync(service => service.DeleteRevisionAuthorizedAsync(configId, first.Id, first.DraftVersion, subject, actor));
        config = await ReadAsync(configId);
        if (config.Revisions.Count != 1 || await AuditCountAsync() != baseline + 2)
            throw new InvalidOperationException("Deleting a non-sole Draft revision did not remove exactly that revision.");

        // Deleting the sole remaining Draft revision removes the whole never-activated definition.
        var last = config.Revisions.Single();
        await ServiceAsync(service => service.DeleteRevisionAuthorizedAsync(configId, last.Id, last.DraftVersion, subject, actor));
        await using (var verify = new WellSiteAutoPilotDbContext(options))
        {
            if (await new ConfiguredLogicRepository(verify, readRules: FixedReadRuleSource.Shipped).GetAuthorizedAsync(subject, configId) is not null ||
                await verify.ConfiguredLogicRevisions.AnyAsync(item => item.ConfiguredLogicId == configId))
                throw new InvalidOperationException("Deleting the only Draft revision did not remove the whole definition.");
        }
        if (await AuditCountAsync() != baseline + 3)
            throw new InvalidOperationException("Deleting the sole Draft revision did not audit atomically.");

        Console.WriteLine("Authorized delete removes a non-sole Draft revision and the whole never-activated " +
            "definition when it was the only revision, refusing non-Draft, stale and unauthorized attempts atomically.");
        return 3;

        Task<int> AuditCountAsync() => CountAsync(db => db.AuditEvents.CountAsync(
            item => item.ActorUserId == subject.UserId && item.CorrelationId == actor.CorrelationId));
        Task<int> CountRevisionsAsync(Guid id) => CountAsync(db => db.ConfiguredLogicRevisions.CountAsync(item => item.ConfiguredLogicId == id));
        Task<int> SetGrantAsync(Guid grant, bool active) => CountAsync(db =>
            db.AccessGrants.Where(item => item.Id == grant).ExecuteUpdateAsync(set => set.SetProperty(item => item.IsActive, active)));
        async Task<int> CountAsync(Func<WellSiteAutoPilotDbContext, Task<int>> read)
        {
            await using var db = new WellSiteAutoPilotDbContext(options);
            return await read(db);
        }
        async Task<ConfiguredLogicDefinition> ReadAsync(Guid id)
        {
            await using var db = new WellSiteAutoPilotDbContext(options);
            return await new ConfiguredLogicRepository(db, readRules: FixedReadRuleSource.Shipped).GetAuthorizedAsync(subject, id) ?? throw new InvalidOperationException();
        }
        async Task ServiceAsync(Func<ConfiguredLogicService, Task> operation)
        {
            await using var db = new WellSiteAutoPilotDbContext(options);
            await operation(new ConfiguredLogicService(new ConfiguredLogicRepository(db, readRules: FixedReadRuleSource.Shipped), new AssetRepository(db), new LogicModuleCatalogRepository(db), TimeProvider.System));
        }
    }

    private static async Task ExpectAsync(Func<Task> operation, FailureKind kind)
    {
        try { await operation(); }
        catch (WellSiteAutoPilotException exception) when (exception.Kind == kind) { return; }
        throw new InvalidOperationException($"Expected delete refusal: {kind}.");
    }
}
