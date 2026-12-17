using Microsoft.EntityFrameworkCore;
using WellSiteAutoPilot.Application.ConfiguredLogic;
using WellSiteAutoPilot.Application.Executions;
using WellSiteAutoPilot.Application.Security;
using WellSiteAutoPilot.Failures;
using WellSiteAutoPilot.Persistence;
using WellSiteAutoPilot.Persistence.Assets;
using WellSiteAutoPilot.Persistence.ConfiguredLogic;
using WellSiteAutoPilot.Persistence.Executions;
using WellSiteAutoPilot.Persistence.Logic;
using WellSiteAutoPilot.Persistence.Security;
using WellSiteAutoPilot.Tests.Shared;

// A manual "Run now" on a one-well module bound to a View starts one execution per current member, against real
// PostgreSQL: per-well receipts with stable ids, one outbox message and audit event per well, idempotent replay,
// refusal while those wells are still running, and replay of the original receipts after a newer revision.
internal static class ViewFanOutManualRequestChecks
{
    public static async Task RunAsync(DbContextOptions<WellSiteAutoPilotDbContext> options, ConfiguredLogicService service,
        Guid roleId, Guid configurationId, Guid revisionId, Guid[] wellIds, AccessSubject subject, SecurityActorContext actor,
        string moduleId)
    {
        await using var db = new WellSiteAutoPilotDbContext(options);
        await db.LogicModules.Where(item => item.ModuleId == moduleId).ExecuteUpdateAsync(set => set.SetProperty(item => item.IsEnabled, true));
        db.RolePermissions.Add(new RolePermissionEntity { RoleId = roleId, Permission = WellSitePermissions.ExecutionsRequest });
        await db.SaveChangesAsync();
        try
        {
            var key = Guid.NewGuid();
            var expected = wellIds.Select(wellId => ManualShadowRequestService.DeriveExecutionId(subject.UserId, key, wellId)).Order().ToArray();
            var first = await RequestAsync(revisionId, key);
            if (!first.Select(receipt => receipt.ExecutionId).Order().SequenceEqual(expected) ||
                first.Any(receipt => receipt.ConfiguredLogicId != configurationId || receipt.ConfigurationRevisionId != revisionId))
                throw new InvalidOperationException("A View-bound manual run did not start exactly one execution per well with per-well ids.");
            var scopes = await db.ExecutionAssetScopes.AsNoTracking().Where(scope => expected.Contains(scope.ExecutionId)).ToArrayAsync();
            if (!wellIds.All(wellId => scopes.Any(scope => scope.AssetId == wellId && scope.ExecutionId ==
                    ManualShadowRequestService.DeriveExecutionId(subject.UserId, key, wellId))) ||
                scopes.Any(scope => scope.LogicInstanceId != configurationId))
                throw new InvalidOperationException("Each fan-out execution must be scoped to its own well.");
            var ids = expected.Select(id => id.ToString("D")).ToArray();
            if (await db.AuditEvents.CountAsync(audit => audit.Action == "EXECUTION_SHADOW_REQUESTED" && ids.Contains(audit.TargetId)) != expected.Length ||
                (await db.OutboxMessages.AsNoTracking().Select(message => message.Payload).ToArrayAsync())
                    .Count(payload => ids.Any(id => payload.Contains(id, StringComparison.Ordinal))) != expected.Length)
                throw new InvalidOperationException("Fan-out must write one audit event and one outbox message per well.");

            if (!(await RequestAsync(revisionId, key)).Select(receipt => receipt.ExecutionId).Order().SequenceEqual(expected))
                throw new InvalidOperationException("Replaying a fan-out request changed its receipts.");
            await RejectAsync(() => RequestAsync(revisionId, Guid.NewGuid()), "EXECUTION_ASSET_OVERLAP");

            // Activating a newer revision refuses new runs of the old one, but a click already persisted keeps
            // returning its original receipts.
            var current = (await new ConfiguredLogicRepository(db, readRules: FixedReadRuleSource.Shipped).GetAuthorizedAsync(subject, configurationId))!.Revisions.Single(item => item.Id == revisionId);
            var next = await service.CreateRevisionAuthorizedAsync(configurationId, new CreateConfiguredLogicRevisionCommand(
                current.ModuleManifestJson, "{\"next\":true}", [], current.DataBindings.Select(binding => new ConfiguredLogicDataBindingCommand(
                    binding.RequirementId, binding.AssetId, binding.ProviderId, binding.ProviderAssetExternalId, binding.ProviderMappingJson)).ToArray(),
                null, new ConfiguredLogicViewBindingCommand(current.View!.ViewId, current.View.Revision, current.View.Role)), subject, actor);
            await service.ValidateRevisionAuthorizedAsync(configurationId, next.Id, subject, actor);
            await service.ActivateRevisionAuthorizedAsync(configurationId, next.Id, revisionId.ToString(), subject, actor);
            if (!(await RequestAsync(revisionId, key)).Select(receipt => receipt.ExecutionId).Order().SequenceEqual(expected))
                throw new InvalidOperationException("A fan-out request was not replayable after a newer revision was activated.");
            await RejectAsync(() => RequestAsync(revisionId, Guid.NewGuid()), "CONFIGURED_LOGIC_REVISION_CONFLICT");
            Console.WriteLine("View fan-out manual runs: one execution, audit and outbox message per well, replay before and after revision change passed.");
        }
        finally
        {
            db.ChangeTracker.Clear();
            await db.Executions.Where(item => item.LogicInstanceId == configurationId).ExecuteDeleteAsync();
            await db.RolePermissions.Where(item => item.RoleId == roleId && item.Permission == WellSitePermissions.ExecutionsRequest).ExecuteDeleteAsync();
        }

        async Task<IReadOnlyList<ManualShadowRequestReceipt>> RequestAsync(Guid targetRevision, Guid requestId)
        {
            await using var requestDb = new WellSiteAutoPilotDbContext(options);
            var configurations = new ConfiguredLogicService(new ConfiguredLogicRepository(requestDb, readRules: FixedReadRuleSource.Shipped), new AssetRepository(requestDb),
                new LogicModuleCatalogRepository(requestDb), TimeProvider.System);
            return await new ManualShadowRequestService(new ExecutionRepository(requestDb, readRules: FixedReadRuleSource.Shipped), configurations, TimeProvider.System)
                .RequestAuthorizedAsync(configurationId, targetRevision, requestId, subject, actor);
        }
    }

    private static async Task RejectAsync(Func<Task> operation, string code)
    {
        try { await operation(); }
        catch (WellSiteAutoPilotException exception) when (exception.Code == code) { return; }
        throw new InvalidOperationException($"Expected manual-request refusal {code}.");
    }
}
