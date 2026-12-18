using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using WellSiteAutoPilot.Application.Assets.Views;
using WellSiteAutoPilot.Application.ConfiguredLogic;
using WellSiteAutoPilot.Application.Connections;
using WellSiteAutoPilot.Integration.Contracts.Providers;
using WellSiteAutoPilot.Application.Logic;
using WellSiteAutoPilot.Domain.Logic;
using WellSiteAutoPilot.Persistence.ConfiguredLogic;
using WellSiteAutoPilot.Persistence.Logic;
using WellSiteAutoPilot.Application.Security;
using WellSiteAutoPilot.Failures;
using WellSiteAutoPilot.Persistence;
using WellSiteAutoPilot.Persistence.Assets;
using WellSiteAutoPilot.Persistence.Assets.Views;
using WellSiteAutoPilot.Persistence.Connections;
using WellSiteAutoPilot.Persistence.Security;
using WellSiteAutoPilot.Tests.Shared;

internal static class AssetViewChecks
{
    public static async Task RunAsync(DbContextOptions<WellSiteAutoPilotDbContext> options, Guid wellTypeId, Guid groupTypeId)
    {
        var now = DateTimeOffset.UtcNow;
        var firstUser = Guid.NewGuid();
        var secondUser = Guid.NewGuid();
        var roleId = Guid.NewGuid();
        var firstConnection = Guid.NewGuid();
        var secondConnection = Guid.NewGuid();
        var legacyId = Guid.NewGuid();
        var wells = Enumerable.Range(0, 10_000).Select(index => new AssetEntity { Id = Guid.NewGuid(), AssetTypeId = wellTypeId,
            Name = $"View Well {index:D5}", OwnerConnectionId = firstConnection, IsActive = true, CreatedAtUtc = now }).ToArray();
        var foreign = new AssetEntity { Id = Guid.NewGuid(), AssetTypeId = wellTypeId, Name = "View Well 00000",
            OwnerConnectionId = secondConnection, IsActive = true, CreatedAtUtc = now };
        var group = new AssetEntity { Id = Guid.NewGuid(), AssetTypeId = groupTypeId, Name = "Navigation group",
            OwnerConnectionId = firstConnection, IsActive = true, CreatedAtUtc = now };
        var ids = wells.Select(well => well.Id).ToArray();
        await using var fixture = new WellSiteAutoPilotDbContext(options);
        try
        {
            foreach (var userId in new[] { firstUser, secondUser })
            {
                var identity = "view-fixture-" + userId.ToString("N");
                fixture.Users.Add(new UserEntity { Id = userId, IdentityKey = identity, IdentityName = identity,
                    NormalizedIdentityName = identity.ToUpperInvariant(), IsActive = true, CreatedAtUtc = now, LastSeenAtUtc = now });
            }
            fixture.RoleDefinitions.Add(new RoleDefinitionEntity { Id = roleId, Key = "view-fixture-" + roleId.ToString("N"),
                Name = roleId.ToString(), NormalizedName = roleId.ToString().ToUpperInvariant(), IsActive = true, Revision = 1,
                CreatedAtUtc = now, UpdatedAtUtc = now });
            foreach (var permission in new[] { WellSitePermissions.AssetsRead, WellSitePermissions.ConnectionsRead,
                WellSitePermissions.AssetViewsCreate, WellSitePermissions.AssetViewsEdit, WellSitePermissions.AssetViewsDelete,
                WellSitePermissions.ConfiguredLogicRead, WellSitePermissions.ConfiguredLogicManage })
                fixture.RolePermissions.Add(new RolePermissionEntity { RoleId = roleId, Permission = permission });
            foreach (var userId in new[] { firstUser, secondUser })
                foreach (var scope in new[] { "DeploymentWide", "AllAssets" })
                    fixture.AccessGrants.Add(new AccessGrantEntity { Id = Guid.NewGuid(), UserId = userId, RoleId = roleId,
                        ScopeKind = scope, IsActive = true, Revision = 1, CreatedAtUtc = now, UpdatedAtUtc = now });
            foreach (var connectionId in new[] { firstConnection, secondConnection })
                fixture.Connections.Add(new ConnectionEntity { Id = connectionId, Name = connectionId.ToString(),
                    NormalizedName = connectionId.ToString().ToUpperInvariant(), AdapterKey = "foresite", SettingsVersion = 1,
                    IsEnabled = true, Revision = 1, CreatedAtUtc = now, UpdatedAtUtc = now });
            fixture.Assets.AddRange(wells);
            fixture.Assets.AddRange(foreign, group);
            fixture.AssetViews.Add(new AssetViewEntity { Id = legacyId, OwnerUserId = firstUser, Name = "Legacy query",
                NormalizedName = "LEGACY QUERY", DefinitionJson = "{\"legacy\":true}", Revision = 1, CreatedAtUtc = now, UpdatedAtUtc = now });
            await fixture.SaveChangesAsync();
            fixture.ChangeTracker.Clear();

            var firstSubject = new AccessSubject(firstUser);
            var secondSubject = new AccessSubject(secondUser);
            var firstActor = new SecurityActorContext(firstUser, "View fixture A", "view-fixture");
            var secondActor = new SecurityActorContext(secondUser, "View fixture B", "view-fixture");
            var created = await UseAsync(repo => repo.CreateAsync(firstSubject, firstActor, firstConnection, "All wells", ids));
            if (created.MemberCount != 10_000 || created.HasUnavailableMembers) throw new InvalidOperationException("Full membership did not persist.");
            var selection = await UseAsync(repo => repo.SelectionAsync(secondSubject, created.Id));
            if (selection.AssetIds.Count != 10_000 || !ids.ToHashSet().SetEquals(selection.AssetIds))
                throw new InvalidOperationException("Connection readers must see the complete selected ID set, independent of creator.");
            var tail = await UseAsync(repo => repo.MembersAsync(secondSubject, created.Id, null, 9_900, 100));
            if (tail.Count != 100 || tail[^1].Id != wells[^1].Id) throw new InvalidOperationException("Member paging lost wells beyond the first page.");
            var found = await UseAsync(repo => repo.MembersAsync(secondSubject, created.Id, "09999", 0, 100));
            if (found.Count != 1 || found[0].Id != wells[^1].Id) throw new InvalidOperationException("Member search must precede paging.");
            if ((await UseAsync(repo => repo.ListAsync(firstSubject))).Any(view => view.Id == legacyId) ||
                (await fixture.AssetViews.AsNoTracking().SingleAsync(view => view.Id == legacyId)).DefinitionJson != "{\"legacy\":true}")
                throw new InvalidOperationException("Legacy definitions must be preserved and excluded from executable Views.");
            await RejectAsync(() => UseAsync(repo => repo.CreateAsync(firstSubject, firstActor, firstConnection, "Invalid", [foreign.Id])));
            await RejectAsync(() => UseAsync(repo => repo.CreateAsync(firstSubject, firstActor, firstConnection, "Invalid", [group.Id])));
            await RejectAsync(() => UseAsync(repo => repo.CreateAsync(firstSubject, firstActor, firstConnection, "Invalid", [ids[0], ids[0]])));
            var updated = await UseAsync(repo => repo.UpdateAsync(secondSubject, secondActor, created.Id, 1, "Subset", ids.Skip(1).ToArray()));
            if (updated.Revision != 2 || updated.MemberCount != 9_999) throw new InvalidOperationException("A permitted non-creator must be able to edit membership.");
            await RejectAsync(() => UseAsync(repo => repo.UpdateAsync(firstSubject, firstActor, created.Id, 1, "Stale", ids)), AssetViewFailureCodes.StaleRevision);
            var deleteRevision = await VerifyAssignmentAsync(created.Id, firstConnection, foreign.Id, ids, firstSubject, firstActor);
            // A broad authorized editor can remove an inactive well; a View must not become permanently uneditable.
            var inactiveWellId = wells[^1].Id;
            await fixture.Assets.Where(asset => asset.Id == inactiveWellId).ExecuteUpdateAsync(set => set.SetProperty(asset => asset.IsActive, false));
            var unavailableView = await UseAsync(repo => repo.FindAsync(firstSubject, created.Id)) ?? throw new InvalidOperationException("Missing View.");
            var maintenance = await UseAsync(repo => repo.SelectionAsync(firstSubject, created.Id));
            if (!unavailableView.HasUnavailableMembers || !unavailableView.CanInspectAllMembers ||
                maintenance.UnavailableMembers.Count != 1 || maintenance.UnavailableMembers[0].Id != wells[^1].Id)
                throw new InvalidOperationException("Inactive members must be identifiable to an authorized editor for removal.");
            var repaired = await UseAsync(repo => repo.UpdateAsync(firstSubject, firstActor, created.Id, deleteRevision, "Repaired selection", ids.Take(ids.Length - 1).ToArray()));
            deleteRevision = repaired.Revision;
            if (repaired.HasUnavailableMembers) throw new InvalidOperationException("Removing inactive membership did not repair the View.");
            await UseAsync(async repo => { await repo.DeleteAsync(secondSubject, secondActor, created.Id, deleteRevision); return true; });
            if ((await UseAsync(repo => repo.ListAsync(firstSubject))).Any(view => view.Id == created.Id))
                throw new InvalidOperationException("View deletion failed.");
        }
        finally
        {
            fixture.ChangeTracker.Clear();
            await fixture.AssetViews.Where(view => view.ConnectionId == firstConnection || view.ConnectionId == secondConnection || view.Id == legacyId).ExecuteDeleteAsync();
            await fixture.Assets.Where(asset => asset.OwnerConnectionId == firstConnection || asset.OwnerConnectionId == secondConnection).ExecuteDeleteAsync();
            await fixture.Connections.Where(connection => connection.Id == firstConnection || connection.Id == secondConnection).ExecuteDeleteAsync();
            await fixture.AccessGrants.Where(grant => grant.RoleId == roleId).ExecuteDeleteAsync();
            await fixture.AuditEvents.Where(audit => audit.ActorUserId == firstUser || audit.ActorUserId == secondUser).ExecuteDeleteAsync();
            await fixture.Users.Where(user => user.Id == firstUser || user.Id == secondUser).ExecuteDeleteAsync();
            await fixture.RolePermissions.Where(permission => permission.RoleId == roleId).ExecuteDeleteAsync();
            await fixture.RoleDefinitions.Where(role => role.Id == roleId).ExecuteDeleteAsync();
        }

        async Task<int> VerifyAssignmentAsync(Guid viewId, Guid connectionId, Guid foreignId, Guid[] originalIds,
            AccessSubject subject, SecurityActorContext actor)
        {
            var moduleId = "weatherford.view-fixture-" + Guid.NewGuid().ToString("N");
            var manifest = $$"""
                { "manifestVersion":1,"moduleId":"{{moduleId}}","version":"1.0.0","displayName":"View fixture",
                  "publisher":"Weatherford","runtime":"DotNet","executionProfile":"ScheduledOneShot",
                  "entryPoint":"ViewFixture.EntryPoint","minimumSdkVersion":"1.0.0","requiredAdapterKey":"foresite",
                  "assetRequirements":[{"role":"well","minimumCount":1,"maximumCount":10000,"requiredAssetTypeKey":"well","requiredTraits":[]},
                    {"role":"reference","minimumCount":0,"maximumCount":1,"requiredAssetTypeKey":"well","requiredTraits":[]}],
                  "dataRequirements":[],"commandRequirements":[] }
                """;
            Guid? configurationId = null;
            var extraConfigurations = new List<Guid>();
            await using var db = new WellSiteAutoPilotDbContext(options);
            try
            {
                var modules = new LogicModuleCatalogService(new LogicModuleCatalogRepository(db), TimeProvider.System);
                await modules.RegisterAsync(new RegisterLogicModuleCommand(manifest, new string('a', 64), LogicModuleTrustStatus.TrustedPublisher));
                var service = new ConfiguredLogicService(new ConfiguredLogicRepository(db, readRules: FixedReadRuleSource.Shipped), new AssetRepository(db),
                    new LogicModuleCatalogRepository(db), TimeProvider.System, new AssetViewRepository(db), new ConnectionRepository(db), new FakeAdapters());
                var command = new CreateConfiguredLogicCommand("View fixture assignment", manifest, "{}", [], [], null,
                    new ConfiguredLogicViewBindingCommand(viewId, 2, "well"));
                await RejectAsync(() => service.CreateAuthorizedAsync(command with { AssetBindings = null! }, subject, actor), FailureCodes.ValidationFailed);
                var configured = await service.CreateAuthorizedAsync(command, subject, actor);
                configurationId = configured.Id;
                var revision = configured.Revisions.Single();
                if (revision.View?.ViewId != viewId || revision.View.Revision != 2 || revision.View.ConnectionId != connectionId ||
                    revision.AssetBindings.Count != 9_999) throw new InvalidOperationException("The complete View snapshot was not bound to the configuration.");
                db.ChangeTracker.Clear();
                var changed = await UseAsync(repo => repo.UpdateAsync(subject, actor, viewId, 2, "After assignment", originalIds));
                var persisted = await new ConfiguredLogicRepository(db, readRules: FixedReadRuleSource.Shipped).GetAsync(configured.Id) ?? throw new InvalidOperationException("Missing configuration.");
                if (persisted.Revisions.Single().AssetBindings.Count != 9_999 || persisted.Revisions.Single().View?.Revision != 2)
                    throw new InvalidOperationException("Editing a View changed a saved configuration snapshot.");
                await RejectAsync(() => service.CreateAuthorizedAsync(command, subject, actor), "ASSET_VIEW_REVISION_STALE");
                await RejectAsync(() => UseAsync(async repo => { await repo.DeleteAsync(subject, actor, viewId, changed.Revision); return true; }), "ASSET_VIEW_REFERENCED");
                // All roles remain in the same Connection, not just the role populated from the View.
                await RejectAsync(() => service.CreateAuthorizedAsync(command with { Name = "Foreign reference", View = command.View! with { ExpectedRevision = 3 },
                    AssetBindings = [new ConfiguredLogicAssetBindingCommand("reference", foreignId, "{}")] }, subject, actor), "CONFIGURED_LOGIC_ASSET_NOT_FOUND");
                var wrongAdapter = manifest.Replace(moduleId, moduleId + "-wrong", StringComparison.Ordinal)
                    .Replace("\"requiredAdapterKey\":\"foresite\"", "\"requiredAdapterKey\":\"petrovisor\"", StringComparison.Ordinal);
                await modules.RegisterAsync(new RegisterLogicModuleCommand(wrongAdapter, new string('b', 64), LogicModuleTrustStatus.TrustedPublisher));
                await RejectAsync(() => service.CreateAuthorizedAsync(command with { Name = "Wrong adapter", ModuleManifestJson = wrongAdapter,
                    View = command.View! with { ExpectedRevision = 3 } }, subject, actor), "CONFIGURED_LOGIC_VIEW_INCOMPATIBLE");
                // A module that needs exactly one well still fans out over a View: the per-well cardinality check
                // does not apply to the View's member count, since each member becomes its own independent run.
                var single = manifest.Replace(moduleId, moduleId + "-single", StringComparison.Ordinal)
                    .Replace("\"maximumCount\":10000", "\"maximumCount\":1", StringComparison.Ordinal);
                await modules.RegisterAsync(new RegisterLogicModuleCommand(single, new string('c', 64), LogicModuleTrustStatus.TrustedPublisher));
                var singleWellFanout = await service.CreateAuthorizedAsync(command with { Name = "Single-well fanout", ModuleManifestJson = single,
                    View = command.View! with { ExpectedRevision = 3 } }, subject, actor);
                extraConfigurations.Add(singleWellFanout.Id);
                if (singleWellFanout.Revisions.Single().AssetBindings.Count != 10_000)
                    throw new InvalidOperationException("A one-well module bound to a View must follow every current member, not a single asset.");
                // Adapter routing and stored source identity are authoritative for View data inputs.
                var sourceView = await UseAsync(repo => repo.CreateAsync(subject, actor, connectionId, "Source identity fixture", [originalIds[0]]));
                db.SourceBindings.Add(new SourceBindingEntity { Id = Guid.NewGuid(), ConnectionId = connectionId, AssetId = originalIds[0],
                    ResourceKind = "foresite.well", ExternalId = "FS-VIEW-0001", CreatedAtUtc = DateTimeOffset.UtcNow, SnapshotJson = "{}" });
                await db.SaveChangesAsync();
                var dataManifest = manifest.Replace(moduleId, moduleId + "-data", StringComparison.Ordinal)
                    .Replace("\"dataRequirements\":[]", "\"dataRequirements\":[{\"id\":\"value\",\"assetRole\":\"well\",\"quantity\":\"PumpFillage\",\"access\":\"Current\",\"allowUncertainQuality\":false}]", StringComparison.Ordinal);
                await modules.RegisterAsync(new RegisterLogicModuleCommand(dataManifest, new string('d', 64), LogicModuleTrustStatus.TrustedPublisher));
                db.SourceBindings.Add(new SourceBindingEntity { Id = Guid.NewGuid(), ConnectionId = connectionId, AssetId = originalIds[1],
                    ResourceKind = "foresite.well", ExternalId = "FS-VIEW-0002", CreatedAtUtc = DateTimeOffset.UtcNow, SnapshotJson = "{}" });
                await db.SaveChangesAsync();
                var batchTargets = originalIds.Take(2).Select(id => new ConfiguredLogicAssetBindingCommand("well", id, "{}")).ToArray();
                var resolution = await service.ResolveInputsAuthorizedAsync(dataManifest, batchTargets, subject);
                var resolved = resolution.DataBindings;
                if (!resolution.IsComplete || resolution.Inputs.Count != 2 ||
                    resolution.Inputs.Any(input => input.Readiness != ConfiguredLogicInputReadiness.Ready || input.ReasonCode is not null) ||
                    resolved.Count != 2 || resolved.Any(binding => binding.ProviderId != "foresite" || binding.RequirementId != "value" || binding.ProviderMappingJson != "{}") ||
                    !resolved.Select(binding => binding.ProviderAssetExternalId).ToHashSet().SetEquals(["FS-VIEW-0001", "FS-VIEW-0002"]))
                    throw new InvalidOperationException("Batch input resolution did not derive each imported source identity.");
                await VerifyOptionalInputWaiverAsync(db, modules, service, dataManifest, batchTargets, originalIds[1], subject);
                await RejectAsync(() => service.ResolveInputsAuthorizedAsync(dataManifest, batchTargets, new AccessSubject(Guid.NewGuid())), "CONFIGURED_LOGIC_ASSET_NOT_FOUND");
                await RejectAsync(() => service.ResolveInputsAuthorizedAsync(dataManifest,
                    [new ConfiguredLogicAssetBindingCommand("well", originalIds[2], "{}")], subject), "CONFIGURED_LOGIC_SOURCE_UNAVAILABLE");
                var dataCommand = command with { Name = "Source fixture", ModuleManifestJson = dataManifest,
                    View = new ConfiguredLogicViewBindingCommand(sourceView.Id, 1, "well"),
                    DataBindings = [new ConfiguredLogicDataBindingCommand("value", originalIds[0], "simulator", "FS-VIEW-0001", "{}")] };
                await RejectAsync(() => service.CreateAuthorizedAsync(dataCommand, subject, actor), "CONFIGURED_LOGIC_VIEW_SOURCE_MISMATCH");
                await RejectAsync(() => service.CreateAuthorizedAsync(dataCommand with { DataBindings =
                    [new ConfiguredLogicDataBindingCommand("value", originalIds[0], "foresite", "OTHER-SOURCE", "{}")] }, subject, actor), "CONFIGURED_LOGIC_VIEW_SOURCE_MISMATCH");
                var validSource = await service.CreateAuthorizedAsync(dataCommand with { DataBindings =
                    [new ConfiguredLogicDataBindingCommand("value", originalIds[0], "foresite", "FS-VIEW-0001", "{}")] }, subject, actor);
                extraConfigurations.Add(validSource.Id);
                var directCommand = dataCommand with { Name = "Direct well fixture", View = null,
                    AssetBindings = [new ConfiguredLogicAssetBindingCommand("well", originalIds[0], "{}")],
                    DataBindings = [new ConfiguredLogicDataBindingCommand("value", originalIds[0], "foresite", "FS-VIEW-0001", "{}")] };
                // Direct selection does not require Connection/View browsing permission.
                await db.RolePermissions.Where(permission => permission.RoleId == roleId && permission.Permission == WellSitePermissions.ConnectionsRead).ExecuteDeleteAsync();
                if ((await service.ResolveInputsAuthorizedAsync(dataManifest, batchTargets, subject)).DataBindings.Count != 2)
                    throw new InvalidOperationException("Input resolution incorrectly required Connection browsing permission.");
                var direct = await service.CreateAuthorizedAsync(directCommand, subject, actor);
                extraConfigurations.Add(direct.Id);
                if (direct.Revisions.Single().View is not null || direct.Revisions.Single().AssetBindings.Single().AssetId != originalIds[0])
                    throw new InvalidOperationException("Direct well setup created or required a View.");
                await service.ValidateRevisionAuthorizedAsync(direct.Id, direct.Revisions.Single().Id, subject, actor);
                await service.ActivateRevisionAuthorizedAsync(direct.Id, direct.Revisions.Single().Id, "none", subject, actor);
                db.RolePermissions.Add(new RolePermissionEntity { RoleId = roleId, Permission = WellSitePermissions.ConnectionsRead });
                await db.SaveChangesAsync();
                await RejectAsync(() => service.CreateAuthorizedAsync(directCommand with { DataBindings =
                    [new ConfiguredLogicDataBindingCommand("value", originalIds[0], "foresite", "FORGED", "{}")] }, subject, actor), "CONFIGURED_LOGIC_DIRECT_SOURCE_INVALID");
                await RejectAsync(() => service.CreateAuthorizedAsync(directCommand with { AssetBindings =
                    [new ConfiguredLogicAssetBindingCommand("well", originalIds[0], "{}"), new ConfiguredLogicAssetBindingCommand("well", originalIds[1], "{}")] }, subject, actor), FailureCodes.ValidationFailed);

                await db.Connections.Where(connection => connection.Id == connectionId).ExecuteUpdateAsync(set => set.SetProperty(connection => connection.IsEnabled, false));
                db.ChangeTracker.Clear();
                await RejectAsync(() => service.ResolveInputsAuthorizedAsync(dataManifest, batchTargets, subject), "CONFIGURED_LOGIC_SOURCE_UNAVAILABLE");
                await RejectAsync(() => service.CreateAuthorizedAsync(command with { Name = "Disabled Connection",
                    View = command.View! with { ExpectedRevision = 3 } }, subject, actor), "CONFIGURED_LOGIC_VIEW_INCOMPATIBLE");
                await db.Connections.Where(connection => connection.Id == connectionId).ExecuteUpdateAsync(set => set.SetProperty(connection => connection.IsEnabled, true));
                // Editing a draft preserves the reviewed membership even after its source View changes.
                var editCommand = new CreateConfiguredLogicRevisionCommand(manifest, "{\"reviewed\":true}",
                    revision.AssetBindings.Select(binding => new ConfiguredLogicAssetBindingCommand(binding.Role, binding.AssetId, binding.ParameterOverridesJson)).ToArray(),
                    [], null, new ConfiguredLogicViewBindingCommand(viewId, 2, "well"));
                var editedDraft = await service.UpdateDraftAuthorizedAsync(configured.Id, revision.Id, editCommand, 0, subject, actor);
                if (editedDraft.View?.Revision != 2 || editedDraft.AssetBindings.Count != 9_999 || editedDraft.DraftVersion != 1)
                    throw new InvalidOperationException("Draft edit refreshed pinned View targets.");
                await RejectAsync(() => service.UpdateDraftAuthorizedAsync(configured.Id, revision.Id,
                    editCommand with { AssetBindings = editCommand.AssetBindings.Skip(1).ToArray() }, 1, subject, actor), FailureCodes.ValidationFailed);
                // Lifecycle operations retain the reviewed snapshot after the source View has changed.
                await service.ValidateRevisionAuthorizedAsync(configured.Id, revision.Id, subject, actor);
                await db.Connections.Where(connection => connection.Id == connectionId).ExecuteUpdateAsync(set => set.SetProperty(connection => connection.IsEnabled, false));
                await RejectAsync(() => service.ActivateRevisionAuthorizedAsync(configured.Id, revision.Id, "none", subject, actor), "CONFIGURED_LOGIC_REVISION_CONFLICT");
                await db.Connections.Where(connection => connection.Id == connectionId).ExecuteUpdateAsync(set => set.SetProperty(connection => connection.IsEnabled, true));
                var active = await service.ActivateRevisionAuthorizedAsync(configured.Id, revision.Id, "none", subject, actor);
                var run = await service.PrepareManualShadowAsync(configured.Id, active.Id);
                if (run.Assets.Count != 9_999 || active.View?.Revision != 2)
                    throw new InvalidOperationException("Lifecycle or execution preparation silently refreshed View membership.");
                // Manual runs of a one-well module over a two-well View fan out to one execution per well. The input
                // check accepts the View's members only when it is told about the View.
                var pairIds = originalIds.Take(2).ToArray();
                var pairView = await UseAsync(repo => repo.CreateAsync(subject, actor, connectionId, "Fan-out pair", pairIds));
                var pairTargets = pairIds.Select(id => new ConfiguredLogicAssetBindingCommand("well", id, "{}")).ToArray();
                var pairBinding = new ConfiguredLogicViewBindingCommand(pairView.Id, pairView.Revision, "well");
                await RejectAsync(() => service.ResolveInputsAuthorizedAsync(single, pairTargets, subject), "CONFIGURED_LOGIC_ASSET_CARDINALITY_INVALID");
                var pairResolution = await service.ResolveInputsAuthorizedAsync(single, pairTargets, subject, pairBinding);
                if (pairResolution.DataBindings.Count != 0 || pairResolution.Inputs.Count != 0)
                    throw new InvalidOperationException("A module without data requirements resolved inputs.");
                // Each fanned-out run carries one well, so the module's other roles can't hold wells alongside the View.
                await RejectAsync(() => service.CreateAuthorizedAsync(new CreateConfiguredLogicCommand("Shared reference", single, "{}",
                    [new ConfiguredLogicAssetBindingCommand("reference", originalIds[2], "{}")], [], null, pairBinding), subject, actor),
                    "CONFIGURED_LOGIC_VIEW_FANOUT_ROLE_CONFLICT");
                var fanOut = await service.CreateAuthorizedAsync(new CreateConfiguredLogicCommand("Manual fan-out", single, "{}", [], [], null,
                    pairBinding), subject, actor);
                extraConfigurations.Add(fanOut.Id);
                var fanOutRevision = fanOut.Revisions.Single().Id;
                await service.ValidateRevisionAuthorizedAsync(fanOut.Id, fanOutRevision, subject, actor);
                await service.ActivateRevisionAuthorizedAsync(fanOut.Id, fanOutRevision, "none", subject, actor);
                await ViewFanOutManualRequestChecks.RunAsync(options, service, roleId, fanOut.Id, fanOutRevision, pairIds, subject, actor,
                    moduleId + "-single");
                return changed.Revision;
            }
            finally
            {
                db.ChangeTracker.Clear();
                await db.ConfiguredLogicDefinitions.Where(item => item.Id == configurationId || extraConfigurations.Contains(item.Id)).ExecuteDeleteAsync();
                await db.SourceBindings.Where(binding => binding.ConnectionId == connectionId && (binding.ExternalId == "FS-VIEW-0001" || binding.ExternalId == "FS-VIEW-0002")).ExecuteDeleteAsync();
                await db.LogicModules.Where(module => module.ModuleId == moduleId || module.ModuleId == moduleId + "-wrong" ||
                    module.ModuleId == moduleId + "-single" || module.ModuleId == moduleId + "-data").ExecuteDeleteAsync();
                await db.Connections.Where(connection => connection.Id == connectionId).ExecuteUpdateAsync(set => set.SetProperty(connection => connection.IsEnabled, true));
            }
        }

        async Task<T> UseAsync<T>(Func<AssetViewRepository, Task<T>> action)
        {
            await using var db = new WellSiteAutoPilotDbContext(options);
            return await action(new AssetViewRepository(db));
        }
    }

    /// <summary>
    /// P241: a well type that never reports an input waives only an optional input of a runtime that skips missing
    /// optional inputs (a rules module). The waived input stays bound so the saved configuration still reads it where
    /// it exists; a required input, or an optional input of any other runtime, is reported Unsupported with no binding.
    /// </summary>
    private static async Task VerifyOptionalInputWaiverAsync(WellSiteAutoPilotDbContext db, LogicModuleCatalogService modules, ConfiguredLogicService service,
        string dataManifest, ConfiguredLogicAssetBindingCommand[] targets, Guid espWell, AccessSubject subject)
    {
        var original = await db.Assets.AsNoTracking().Where(asset => asset.Id == espWell).Select(asset => asset.AttributeValuesJson).SingleAsync();
        await db.Assets.Where(asset => asset.Id == espWell)
            .ExecuteUpdateAsync(set => set.SetProperty(asset => asset.AttributeValuesJson, "{\"wellType\":\"ESP\"}"));
        db.ChangeTracker.Clear();
        try
        {
            var required = await service.ResolveInputsAuthorizedAsync(dataManifest, targets, subject);
            var blocked = required.Inputs.Single(input => input.AssetId == espWell);
            if (required.IsComplete || blocked.Readiness != ConfiguredLogicInputReadiness.Unsupported ||
                blocked.RequirementId != "value" || blocked.ReasonCode != GuidedInputSupport.AssetClassUnsupported ||
                required.DataBindings.Any(binding => binding.AssetId == espWell) || required.DataBindings.Count != 1 ||
                required.Inputs.Single(input => input.AssetId != espWell).Readiness != ConfiguredLogicInputReadiness.Ready)
                throw new InvalidOperationException("A required input the well type never reports was not reported Unsupported by name.");

            var optionalInput = "\"access\":\"Current\",\"allowUncertainQuality\":false}";
            var optionalThreshold = dataManifest.Replace(optionalInput, "\"access\":\"Current\",\"allowUncertainQuality\":false,\"required\":false}", StringComparison.Ordinal);
            var moduleId = JsonDocument.Parse(dataManifest).RootElement.GetProperty("moduleId").GetString()!;
            optionalThreshold = optionalThreshold.Replace(moduleId, moduleId + "-optional", StringComparison.Ordinal);
            if (optionalThreshold == dataManifest) throw new InvalidOperationException("The optional fixture manifest was not derived.");
            var optionalModule = await modules.RegisterAsync(
                new RegisterLogicModuleCommand(optionalThreshold, new string('e', 64), LogicModuleTrustStatus.TrustedPublisher));
            var notHonoured = await service.ResolveInputsAuthorizedAsync(optionalThreshold, targets, subject);
            if (notHonoured.IsComplete || notHonoured.Inputs.Single(input => input.AssetId == espWell).Readiness != ConfiguredLogicInputReadiness.Unsupported)
                throw new InvalidOperationException("An optional input was waived for a runtime that needs every input.");

            var optionalRules = optionalThreshold.Replace(moduleId + "-optional", moduleId + "-rules", StringComparison.Ordinal)
                .Replace("\"entryPoint\":\"ViewFixture.EntryPoint\"", "\"entryPoint\":\"wsa.declarative.rules.v1\"", StringComparison.Ordinal);
            // Rules modules only install through their reviewed definition package, which this check is not about: it seeds
            // the catalog row that upload leaves behind, so resolve-inputs sees a real installed rules module.
            await new LogicModuleCatalogRepository(db).AddAsync(optionalModule with
            {
                Id = Guid.NewGuid(), ModuleId = moduleId + "-rules", ManifestJson = optionalRules, PackageSha256 = new string('f', 64),
            });
            db.ChangeTracker.Clear();
            var waived = await service.ResolveInputsAuthorizedAsync(optionalRules, targets, subject);
            var note = waived.Inputs.Single(input => input.AssetId == espWell);
            if (!waived.IsComplete || note.Readiness != ConfiguredLogicInputReadiness.NotReported ||
                note.ReasonCode != GuidedInputSupport.AssetClassUnsupported || waived.DataBindings.Count != 2 ||
                !waived.DataBindings.Any(binding => binding.AssetId == espWell && binding.RequirementId == "value"))
                throw new InvalidOperationException("An optional rules input the well type never reports did not stay bound as NotReported.");
        }
        finally
        {
            await db.Assets.Where(asset => asset.Id == espWell)
                .ExecuteUpdateAsync(set => set.SetProperty(asset => asset.AttributeValuesJson, original));
            db.ChangeTracker.Clear();
        }
    }

    private sealed class FakeAdapters : IGatewayAdapters
    {
        // Like the real ForeSite descriptor, the well type is the classification of a ForeSite well and pump fillage applies to the
        // well types ForeSite lists for it, so an ESP well is judged from the description rather than from the adapter's key.
        private static readonly AdapterDescriptor ForeSite = new("foresite", "ForeSite", "Test adapter.", 1, [],
            [new ProviderCapability(ProviderCapabilityKind.CurrentData, "Current")],
            GroupingFields: [new DiscoveryField(ForeSiteWellTypes.AttributeKey, ForeSiteWellTypes.Classification.Label, "Unknown type")],
            Operations: [EngineeringOperationSchemas.Current("current.pumpfillage", "Pump fillage", "Test read.", "PumpFillage",
                "foresite.well", "%", "UTC", "Source", 6) with { AppliesTo = ForeSiteSurveillanceCatalogue.Find("PumpFillage")!.WellTypes }],
            AssetTypes: [new AdapterAssetType("foresite.well", AdapterAssetNoun.Well, ForeSiteWellTypes.Classification)]);

        public Task<IReadOnlyList<AdapterDescriptor>> ListAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<AdapterDescriptor>>([ForeSite]);

        public Task<IReadOnlyList<AdapterSettingProblem>?> ValidateAsync(string adapterKey,
            IReadOnlyDictionary<string, string?> settings, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<AdapterTestResult?> TestAsync(string adapterKey, IReadOnlyDictionary<string, string?> settings,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<DiscoveryResult?> DiscoverAsync(string adapterKey, IReadOnlyDictionary<string, string?> settings,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    private static async Task RejectAsync(Func<Task> operation, string? code = null)
    {
        try { await operation(); }
        catch (WellSiteAutoPilotException exception) when (code is null || exception.Code == code) { return; }
        throw new InvalidOperationException("Expected View validation or conflict failure.");
    }
}
