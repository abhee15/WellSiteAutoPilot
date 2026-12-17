using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using System.Data;
using WellSiteAutoPilot.Application.Executions;
using WellSiteAutoPilot.Application.Logic;
using WellSiteAutoPilot.Application.Security;
using WellSiteAutoPilot.Domain.ConfiguredLogic;
using WellSiteAutoPilot.Domain.Executions;
using WellSiteAutoPilot.Domain.Logic;
using WellSiteAutoPilot.Failures;
using WellSiteAutoPilot.Persistence.Security;
using WellSiteAutoPilot.Integration.Contracts.Providers;

namespace WellSiteAutoPilot.Persistence.ConfiguredLogic;

public sealed partial class ConfiguredLogicRepository
{
    private static readonly JsonSerializerOptions LifecycleManifestOptions = CreateLifecycleManifestOptions();

    internal async Task<ConfiguredLogicDefinition> LockForManualRequestAsync(Guid id, AccessSubject subject,
        CancellationToken cancellationToken)
    {
        if (dbContext.Database.CurrentTransaction?.GetDbTransaction().IsolationLevel != IsolationLevel.Serializable)
            throw new InvalidOperationException("Manual request preparation requires a serializable transaction.");
        var definition = await LockConfigurationAsync(id, cancellationToken);
        await GrantWriteGuard.RequireAssetsAsync(dbContext, subject, WellSitePermissions.ConfiguredLogicRead,
            definition.Revisions.SelectMany(DraftAssets).Distinct().Order().ToArray(), clock ?? TimeProvider.System, cancellationToken);
        return definition;
    }

    /// <summary>
    /// One command per well the manual "Run now" click covers: the revision's single resolved asset for a
    /// direct (non-View) assignment, or every View member that currently has resolved inputs for a View
    /// assignment. A member the View gained since the configuration was last saved is reported, not silently
    /// skipped; the caller decides how to surface it (see <see cref="ConfiguredExecutionSnapshot.GetPendingViewMembers"/>).
    /// This is deliberately a read-only, in-memory projection: it does not hold the module/connection/asset-type
    /// dependencies, so a caller can use it to find which wells already have a persisted (replayable) execution
    /// before paying for that hold. A well whose execution already exists must stay replayable after its module
    /// is later disabled or its manifest is retired; only a well that still needs a *new* execution should be
    /// blocked by a stale dependency. Call <see cref="ValidateManualRequestDependenciesAsync"/> before creating
    /// any execution this method's commands describe.
    /// </summary>
    internal static ConfiguredLogicRevision ResolveManualRequestRevision(ConfiguredLogicDefinition definition, Guid revisionId)
    {
        var revision = definition.Revisions.SingleOrDefault(item => item.Id == revisionId);
        if (revision is null || definition.ActiveRevisionId != revisionId ||
            revision.Status != ConfiguredLogicRevisionStatus.Active || !ExecutionModePolicy.AllowsManualRun(revision.Mode)) throw Conflict();
        return revision;
    }

    internal async Task<IReadOnlyList<ConfiguredShadowExecutionCommand>> ResolveManualRequestCandidatesAsync(
        ConfiguredLogicDefinition definition, ConfiguredLogicRevision revision, CancellationToken cancellationToken)
    {
        // A View-bound role follows the View's current membership rather than the Asset IDs frozen into the
        // revision at its last save, so a well added or removed is picked up without re-saving the configuration.
        IReadOnlyList<Guid>? liveViewMemberAssetIds = revision.View is { } source
            ? await GetViewMemberAssetIdsAsync(source.ViewId, cancellationToken)
            : null;
        return ConfiguredExecutionSnapshot.Create(definition, revision, ExecutionTriggerKind.Manual, null, liveViewMemberAssetIds);
    }

    /// <summary>
    /// Holds the module/connection/asset-type dependencies a *new* execution needs. Call this only once at
    /// least one well in the manual request's batch has no persisted execution yet; a well that is only being
    /// replayed from an existing execution never needs this (see <see cref="ResolveManualRequestCandidatesAsync"/>).
    /// </summary>
    internal async Task ValidateManualRequestDependenciesAsync(ConfiguredLogicDefinition definition, ConfiguredLogicRevision revision,
        AccessSubject subject, IReadOnlyList<Guid> freshTargets, AdapterReadRuleSet rules, CancellationToken cancellationToken)
    {
        if (dbContext.Database.CurrentTransaction?.GetDbTransaction().IsolationLevel != IsolationLevel.Serializable)
            throw new InvalidOperationException("Manual request preparation requires a serializable transaction.");
        var time = clock ?? TimeProvider.System;
        await GrantWriteGuard.RequireAssetsAsync(dbContext, subject, WellSitePermissions.ExecutionsRequest,
            freshTargets, time, cancellationToken);
        await HoldRevisionDependenciesAsync(revision, rules, cancellationToken);
        await GrantWriteGuard.RequireAssetsAsync(dbContext, subject, WellSitePermissions.ConfiguredLogicRead,
            definition.Revisions.SelectMany(DraftAssets).Distinct().Order().ToArray(), time, cancellationToken);
        await GrantWriteGuard.RequireAssetsAsync(dbContext, subject, WellSitePermissions.ExecutionsRequest,
            freshTargets, time, cancellationToken);
    }

    public Task SetRevisionValidatedAuthorizedAsync(ConfiguredLogicRevision reviewedRevision, AccessSubject subject,
        SecurityActorContext actor, CancellationToken cancellationToken = default) =>
        ChangeRevisionAuthorizedAsync(reviewedRevision, null, false, subject, actor, cancellationToken);

    public Task ActivateRevisionAuthorizedAsync(ConfiguredLogicRevision reviewedRevision, Guid? expectedActiveRevisionId,
        AccessSubject subject, SecurityActorContext actor, CancellationToken cancellationToken = default) =>
        ChangeRevisionAuthorizedAsync(reviewedRevision, expectedActiveRevisionId, true, subject, actor, cancellationToken);

    private Task ChangeRevisionAuthorizedAsync(ConfiguredLogicRevision reviewed, Guid? expectedActiveRevisionId,
        bool activate, AccessSubject subject, SecurityActorContext actor, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(reviewed);
        var expectedStatus = activate ? ConfiguredLogicRevisionStatus.Validated : ConfiguredLogicRevisionStatus.Draft;
        if (reviewed.Id == Guid.Empty || reviewed.ConfiguredLogicId == Guid.Empty ||
            !ExecutionModePolicy.IsSupported(reviewed.Mode) || reviewed.Status != expectedStatus) throw Conflict();
        return WriteConfigurationAuthorizedAsync(subject, actor, reviewed, async rules =>
        {
            var definition = await LockConfigurationAsync(reviewed.ConfiguredLogicId, cancellationToken);
            var targets = definition.Revisions.SelectMany(DraftAssets).Distinct().Order().ToArray();
            await RequireConfigurationAssetsAsync(subject, targets, cancellationToken);
            var current = definition.Revisions.SingleOrDefault(item => item.Id == reviewed.Id);
            if (current is null || RevisionSnapshot(current) != RevisionSnapshot(reviewed) ||
                (activate && definition.ActiveRevisionId != expectedActiveRevisionId)) throw Conflict();

            await HoldRevisionDependenciesAsync(current, rules, cancellationToken);
            // Dependency locks can wait. Check proof freshness again after all
            // mutable prerequisites have been retained through the commit.
            await RequireConfigurationAssetsAsync(subject, targets, cancellationToken);
            var now = (clock ?? TimeProvider.System).GetUtcNow();
            int changed;
            if (activate)
            {
                await EnsureNoActiveModuleAssetOverlapAsync(definition.Id, current.ModuleId, current.Mode.ToString(),
                    current.AssetBindings.Select(item => item.AssetId).Distinct().ToArray(), cancellationToken);
                await dbContext.ConfiguredLogicRevisions
                    .Where(item => item.ConfiguredLogicId == definition.Id && item.Status == nameof(ConfiguredLogicRevisionStatus.Active))
                    .ExecuteUpdateAsync(set => set.SetProperty(item => item.Status, nameof(ConfiguredLogicRevisionStatus.Superseded)), cancellationToken);
                changed = await dbContext.ConfiguredLogicRevisions
                    .Where(item => item.Id == current.Id && item.Status == nameof(ConfiguredLogicRevisionStatus.Validated))
                    .ExecuteUpdateAsync(set => set.SetProperty(item => item.Status, nameof(ConfiguredLogicRevisionStatus.Active))
                        .SetProperty(item => item.ActivatedAtUtc, now), cancellationToken);
                await dbContext.ConfiguredLogicDefinitions.Where(item => item.Id == definition.Id)
                    .ExecuteUpdateAsync(set => set.SetProperty(item => item.ActiveRevisionId, current.Id), cancellationToken);
                await ConfiguredLogicScheduleWriter.ResetOnActivationAsync(
                    dbContext, definition.Id, current.Id, current.Schedule, actor.IdentityName, now, cancellationToken);
            }
            else
            {
                changed = await dbContext.ConfiguredLogicRevisions
                    .Where(item => item.Id == current.Id && item.Status == nameof(ConfiguredLogicRevisionStatus.Draft))
                    .ExecuteUpdateAsync(set => set.SetProperty(item => item.Status, nameof(ConfiguredLogicRevisionStatus.Validated))
                        .SetProperty(item => item.ValidatedAtUtc, now), cancellationToken);
            }
            if (changed != 1) throw Conflict();
            Audit(current, activate ? "CONFIGURED_LOGIC_REVISION_ACTIVATED" : "CONFIGURED_LOGIC_REVISION_VALIDATED", actor, now);
        }, cancellationToken);
    }

    private async Task HoldRevisionDependenciesAsync(ConfiguredLogicRevision revision, AdapterReadRuleSet rules, CancellationToken cancellationToken)
    {
        var modules = await dbContext.LogicModules.FromSqlInterpolated($"""
            SELECT m.* FROM logic.logic_modules AS m
            WHERE m."ModuleId" = {revision.ModuleId} AND m."Version" = {revision.ModuleVersion} FOR SHARE OF m
            """).AsNoTracking().ToArrayAsync(cancellationToken);
        if (modules.Length != 1 || !modules[0].IsEnabled ||
            NormalizeManifest(modules[0].ManifestJson) != NormalizeManifest(revision.ModuleManifestJson)) throw DependencyConflict();
        var manifest = JsonSerializer.Deserialize<LogicModuleManifest>(modules[0].ManifestJson, LifecycleManifestOptions) ?? throw DependencyConflict();
        LogicModuleManifestValidator.Validate(manifest);
        if (revision.View is { } source)
        {
            var connections = await dbContext.Connections.FromSqlInterpolated($"""
                SELECT c.* FROM integration.connections AS c WHERE c."Id" = {source.ConnectionId} FOR SHARE OF c
                """).AsNoTracking().ToArrayAsync(cancellationToken);
            if (connections.Length != 1 || !connections[0].IsEnabled || (manifest.RequiredAdapterKey is { } adapter &&
                !string.Equals(adapter, connections[0].AdapterKey, StringComparison.OrdinalIgnoreCase))) throw DependencyConflict();
        }
        else if (manifest.RequiredAdapterKey is not null)
            await RequireDirectSourceSnapshotAsync(revision, rules, cancellationToken);

        if (manifest.ModuleId != revision.ModuleId || manifest.Version != revision.ModuleVersion) throw DependencyConflict();

        // The grant fence already retains these Asset rows. Retain their type
        // records too: a type can be retired or renamed after service validation.
        var targets = DraftAssets(revision);
        var assets = await dbContext.Assets.AsNoTracking().Where(item => targets.Contains(item.Id)).ToArrayAsync(cancellationToken);
        var typeIds = assets.Select(item => item.AssetTypeId).Distinct().Order().ToArray();
        var types = await dbContext.AssetTypes.FromSqlInterpolated($"""
            SELECT t.* FROM assets.asset_types AS t WHERE t."Id" = ANY({typeIds}) ORDER BY t."Id" FOR SHARE OF t
            """).AsNoTracking().ToArrayAsync(cancellationToken);
        var assetsById = assets.ToDictionary(asset => asset.Id);
        foreach (var binding in revision.AssetBindings)
        {
            var requirement = manifest.AssetRequirements.SingleOrDefault(item => string.Equals(item.Role, binding.Role, StringComparison.OrdinalIgnoreCase));
            var asset = assetsById.GetValueOrDefault(binding.AssetId);
            if (requirement is null || asset is null || !asset.IsActive ||
                (revision.View is { } view && asset.OwnerConnectionId != view.ConnectionId)) throw DependencyConflict();
            if (!string.IsNullOrWhiteSpace(requirement.RequiredAssetTypeKey) &&
                !types.Any(item => item.Id == asset.AssetTypeId && item.IsActive &&
                    string.Equals(item.Key, requirement.RequiredAssetTypeKey, StringComparison.OrdinalIgnoreCase))) throw DependencyConflict();
        }
    }

    private static string RevisionSnapshot(ConfiguredLogicRevision revision) => JsonSerializer.Serialize(revision with
    {
        AssetBindings = revision.AssetBindings.OrderBy(item => item.Role, StringComparer.Ordinal).ThenBy(item => item.AssetId).ToArray(),
        DataBindings = revision.DataBindings.OrderBy(item => item.RequirementId, StringComparer.Ordinal).ThenBy(item => item.AssetId).ToArray()
    });

    private static string NormalizeManifest(string json)
    {
        using var document = JsonDocument.Parse(json);
        return JsonSerializer.Serialize(document.RootElement);
    }

    private static WellSiteAutoPilotException DependencyConflict() => new("CONFIGURED_LOGIC_REVISION_CONFLICT", FailureKind.Conflict,
        "Configuration dependencies changed. Refresh and validate before retrying.");

    private static JsonSerializerOptions CreateLifecycleManifestOptions()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        options.Converters.Add(new JsonStringEnumConverter());
        return options;
    }
}
