using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using WellSiteAutoPilot.Application.Executions;
using WellSiteAutoPilot.Application.Security;
using WellSiteAutoPilot.Domain.Executions;
using WellSiteAutoPilot.Failures;
using WellSiteAutoPilot.Integration.Contracts.Providers;
using WellSiteAutoPilot.Messaging.Contracts.Execution;
using WellSiteAutoPilot.Persistence.Security;

namespace WellSiteAutoPilot.Persistence.Executions;

public sealed partial class ExecutionRepository
{
    // Read before a dispatch opens its transaction, so the Gateway is never asked while source rows are locked. A run of the legacy
    // simulator, or an input with no owning connection, needs no rule, so it goes on when the rules cannot be read. With no source (a host or test that has no
    // Gateway) no adapter has a rule: an input of a provider asset is then pinned only through its owning connection and refused
    // there, and any other input stays unpinned, which the worker refuses (EXECUTION_READ_PLAN_REQUIRED) before any read.
    private Task<AdapterReadRuleSet> ReadRulesAsync(CancellationToken ct) =>
        readRules?.GetAsync(ct) ?? Task.FromResult(AdapterReadRuleSet.Empty);

    private async Task<ExecutionInputBindingV2[]> PinReadSourcesAsync(ConfiguredShadowExecutionCommand command,
        AccessSubject? subject, bool requireGrant, AdapterReadRuleSet rules, CancellationToken ct)
    {
        var result = new List<ExecutionInputBindingV2>();
        foreach (var input in command.Inputs)
        {
            ExecutionReadSourceV3? source = null;
            // Simulator remains an explicit legacy path, never a fallback for imported Assets.
            var asset = await dbContext.Assets.AsNoTracking().SingleOrDefaultAsync(a => a.Id == input.AssetId, ct);
            var simulatorOwned = asset?.OwnerConnectionId is { } ownerId && await dbContext.Connections.AsNoTracking()
                .AnyAsync(c => c.Id == ownerId && c.AdapterKey == "simulator", ct);
            // A simulator asset without a source binding is the legacy path; a bound one is read like any provider.
            var legacySimulator = input.ProviderId == "simulator" && (asset is null || asset.OwnerConnectionId is null || simulatorOwned &&
                !await dbContext.SourceBindings.AsNoTracking().AnyAsync(b => b.AssetId == input.AssetId, ct));
            // An asset a connection owns is always pinned through that connection, whose adapter's rule is then required (a
            // Gateway that cannot be read fails here with its reason). Any other input is pinned only for a provider known to
            // read; when the rules cannot be read it stays unpinned, which the worker refuses before any read.
            if (!legacySimulator && (rules.KnownToRead(input.ProviderId) ||
                asset?.OwnerConnectionId is not null && !simulatorOwned))
            {
                // Gateway mode (requireGrant == false) runs the read under the Integration Gateway's own account:
                // no subject is resolved and the per-asset grant check below is skipped. Every structural check
                // below it (Asset/connection identity, binding, enabled state, quantity/mapping support) still
                // applies unconditionally.
                if (requireGrant && subject is null) throw ReadFailure("EXECUTION_READ_AUTHORITY_REQUIRED");
                if (asset is null || !asset.IsActive || asset.OwnerConnectionId is not { } connectionId)
                    throw ReadFailure("EXECUTION_READ_SOURCE_INVALID");
                var connection = await dbContext.Connections.FromSqlInterpolated($"""
                    SELECT c.* FROM integration.connections AS c WHERE c."Id" = {connectionId} FOR SHARE OF c
                    """).AsNoTracking().SingleOrDefaultAsync(ct);
                if (connection is null || !connection.IsEnabled) throw ReadFailure("EXECUTION_CONNECTION_DISABLED");
                if (rules.For(connection.AdapterKey) is null || !string.Equals(input.ProviderId, connection.AdapterKey, StringComparison.OrdinalIgnoreCase))
                    throw ReadFailure("EXECUTION_READ_PROVIDER_UNSUPPORTED");
                var bindings = await dbContext.SourceBindings.FromSqlInterpolated($"""
                    SELECT b.* FROM integration.source_bindings AS b WHERE b."AssetId" = {input.AssetId}
                    ORDER BY b."Id" FOR SHARE OF b
                    """).AsNoTracking().ToArrayAsync(ct);
                // The asset's source object is of one of the adapter's asset types; that type's rule judges the read.
                if (bindings.Length != 1 || bindings[0].ConnectionId != connectionId ||
                    rules.For(connection.AdapterKey, bindings[0].ResourceKind) is not { } rule ||
                    bindings[0].ExternalId != input.ProviderAssetExternalId)
                    throw ReadFailure("EXECUTION_READ_SOURCE_INVALID");
                if (!(input.Access == "Current" && rule.AllowsCurrentRead(input.Quantity, input.RequiredCapability, input.SchemaId) ||
                    input.Access == "History" && input.RequiredCapability is null && input.SchemaId is null &&
                    rule.AllowsHistoryRead(input.Quantity) && WellSiteAutoPilot.Application.Logic.HistoryAggregation.IsValidDeclaration(
                        input.WindowMinutes, input.Aggregation, input.MinimumSamples, input.MinimumCoveragePercent, null, input.Where)))
                    throw ReadFailure("EXECUTION_READ_QUANTITY_UNSUPPORTED");
                using var mapping = JsonDocument.Parse(input.ProviderMappingJson);
                if (mapping.RootElement.ValueKind != JsonValueKind.Object || mapping.RootElement.EnumerateObject().Any())
                    throw ReadFailure("EXECUTION_READ_MAPPING_UNSUPPORTED");
                if (requireGrant)
                {
                    await GrantWriteGuard.RequireAssetsAsync(dbContext, subject!, WellSitePermissions.ExecutionsRequest,
                        [input.AssetId], clock ?? TimeProvider.System, ct);
                    await GrantWriteGuard.RequireAssetsAsync(dbContext, subject!, WellSitePermissions.ConfiguredLogicRead,
                        [input.AssetId], clock ?? TimeProvider.System, ct);
                }
                source = new(Guid.NewGuid(), connectionId, connection.Revision, bindings[0].Id, bindings[0].ResourceKind);
            }
            result.Add(new(input.RequirementId, input.AssetId, input.ProviderId, input.ProviderAssetExternalId,
                input.Quantity, input.Access, input.CanonicalUnit, input.MaximumAgeSeconds, input.AllowUncertainQuality,
                input.ProviderMappingJson, source, input.RequiredCapability, input.SchemaId,
                input.WindowMinutes, input.Aggregation, input.MinimumSamples, input.MinimumCoveragePercent, input.Where));
        }
        return result.ToArray();
    }

    public async Task<AuthorizedExecutionRead> ResolveReadAsync(Guid executionId, Guid readPlanId, CancellationToken cancellationToken = default)
    {
        if (executionId == Guid.Empty || readPlanId == Guid.Empty) throw ReadFailure("EXECUTION_READ_PLAN_INVALID");
        // No Gateway-local plan cache: restart, replay and multiple Gateways all consult this durable snapshot.
        await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken);
        var execution = await dbContext.Executions.FromSqlInterpolated($"""
            SELECT e.* FROM operations.executions AS e WHERE e."Id" = {executionId} FOR SHARE OF e
            """).AsNoTracking().SingleOrDefaultAsync(cancellationToken);
        var now = (clock ?? TimeProvider.System).GetUtcNow();
        if (execution is null || execution.RequestContractVersion != 3 || !ExecutionModePolicy.IsSupported(execution.Mode) ||
            !ActiveExecutionStatuses.Contains(execution.Status) || execution.RequestPayloadJson is null || execution.ReadAuthorityJson is null)
            throw ReadFailure("EXECUTION_READ_PLAN_INVALID");
        var request = JsonSerializer.Deserialize<ExecutionRequestedV3>(execution.RequestPayloadJson, SerializerOptions)
            ?? throw ReadFailure("EXECUTION_READ_PLAN_INVALID");
        var inputs = request.Execution.Inputs.Where(i => i.Source?.ReadPlanId == readPlanId).ToArray();
        if (inputs.Length != 1) throw ReadFailure("EXECUTION_READ_PLAN_INVALID");
        var input = inputs[0];
        var source = input.Source!;
        var authority = JsonSerializer.Deserialize<ReadAuthority>(execution.ReadAuthorityJson, SerializerOptions)
            ?? throw ReadFailure("EXECUTION_READ_AUTHORITY_REQUIRED");
        if (now < authority.CreatedAtUtc || now >= authority.ExpiresAtUtc) throw ReadFailure("EXECUTION_READ_PLAN_EXPIRED");
        var subject = authority.ToSubject();
        var targets = await dbContext.ExecutionAssetScopes.AsNoTracking().Where(s => s.ExecutionId == executionId)
            .Select(s => s.AssetId).ToArrayAsync(cancellationToken);
        if (targets.Length == 0 || !targets.Contains(input.AssetId)) throw ReadFailure("EXECUTION_READ_PLAN_INVALID");
        if (authority.RequiresGrantCheck)
        {
            await GrantWriteGuard.RequireAssetsAsync(dbContext, subject!, WellSitePermissions.ExecutionsRequest,
                targets, clock ?? TimeProvider.System, cancellationToken);
            await GrantWriteGuard.RequireAssetsAsync(dbContext, subject!, WellSitePermissions.ConfiguredLogicRead,
                targets, clock ?? TimeProvider.System, cancellationToken);
        }
        var configurations = await dbContext.ConfiguredLogicDefinitions.FromSqlInterpolated($"""
            SELECT c.* FROM logic.configured_logic AS c WHERE c."Id" = {execution.LogicInstanceId} FOR SHARE OF c
            """).AsNoTracking().ToArrayAsync(cancellationToken);
        if (configurations.Length != 1 || configurations[0].ActiveRevisionId != execution.ConfigurationRevisionId) throw ReadFailure("EXECUTION_READ_CONFIGURATION_CHANGED");
        var asset = await dbContext.Assets.AsNoTracking().SingleOrDefaultAsync(a => a.Id == input.AssetId, cancellationToken);
        var binding = await dbContext.SourceBindings.FromSqlInterpolated($"""
            SELECT b.* FROM integration.source_bindings AS b WHERE b."Id" = {source.SourceBindingId} FOR SHARE OF b
            """).AsNoTracking().SingleOrDefaultAsync(cancellationToken);
        var connection = await dbContext.Connections.FromSqlInterpolated($"""
            SELECT c.* FROM integration.connections AS c WHERE c."Id" = {source.ConnectionId} FOR SHARE OF c
            """).AsNoTracking().SingleOrDefaultAsync(cancellationToken);
        if (asset is null || !asset.IsActive || asset.OwnerConnectionId != source.ConnectionId || binding is null ||
            binding.AssetId != input.AssetId || binding.ConnectionId != source.ConnectionId ||
            binding.ResourceKind != source.ResourceKind || binding.ExternalId != input.ProviderAssetExternalId)
            throw ReadFailure("EXECUTION_READ_SOURCE_CHANGED");
        if (connection is null || !connection.IsEnabled) throw ReadFailure("EXECUTION_CONNECTION_DISABLED");
        if (connection.Revision != source.ConnectionRevision || connection.AdapterKey != input.ProviderId)
            throw ReadFailure("EXECUTION_READ_CONNECTION_CHANGED");
        var settings = JsonSerializer.Deserialize<Dictionary<string, string?>>(connection.SettingsJson, SerializerOptions)
            ?? throw ReadFailure("EXECUTION_READ_CONNECTION_INVALID");
        now = (clock ?? TimeProvider.System).GetUtcNow();
        if (now >= authority.ExpiresAtUtc) throw ReadFailure("EXECUTION_READ_PLAN_EXPIRED");
        if (authority.RequiresGrantCheck)
        {
            await GrantWriteGuard.RequireAssetsAsync(dbContext, subject!, WellSitePermissions.ExecutionsRequest,
                targets, clock ?? TimeProvider.System, cancellationToken);
            await GrantWriteGuard.RequireAssetsAsync(dbContext, subject!, WellSitePermissions.ConfiguredLogicRead,
                targets, clock ?? TimeProvider.System, cancellationToken);
        }
        await transaction.CommitAsync(cancellationToken);
        // The window ends at the request time, not at each read, so a retry or replay of the run reads the same window.
        return new(connection.AdapterKey, connection.Id, connection.Revision, binding.ExternalId, input.Quantity, settings, input.RequiredCapability,
            input.WindowMinutes, input.Aggregation, input.MinimumSamples, input.MinimumCoveragePercent, input.Where,
            request.Execution.RequestedAtUtc, input.CanonicalUnit);
    }

    // Persisted only on the execution row, never in transport/public projections or module input. RequiresGrantCheck
    // is pinned at request time (not re-read from live configuration at resolve time) so a mid-flight mode change
    // can never silently change how an already-dispatched execution is authorized (no silent fallback, P235).
    private sealed record ReadAuthority(bool RequiresGrantCheck, Guid? UserId, string? DirectoryId, string[]? GroupIds,
        DateTimeOffset? ObservedAtUtc, DateTimeOffset CreatedAtUtc, DateTimeOffset ExpiresAtUtc)
    {
        public static ReadAuthority Create(AccessSubject? subject, bool requiresGrantCheck, DateTimeOffset now) => new(
            requiresGrantCheck, subject?.UserId, subject?.Groups?.DirectoryId, subject?.Groups?.GroupIds.ToArray(),
            subject?.Groups?.ObservedAtUtc, now,
            subject?.Groups is { } groups ? groups.ObservedAtUtc + VerifiedGroupMembership.MaximumAge : now.AddMinutes(5));
        // Null only in Gateway mode (no principal was resolved); callers must branch on RequiresGrantCheck first.
        public AccessSubject? ToSubject() => UserId is not { } userId ? null : new AccessSubject(userId,
            DirectoryId is not null && GroupIds is not null && ObservedAtUtc is { } observed
                ? new VerifiedGroupMembership(userId, GroupIds, observed, DirectoryId) : null);
    }

    private static WellSiteAutoPilotException ReadFailure(string code) => new(code, FailureKind.Authorization,
        "The execution is not authorized to read this source. Refresh the configuration and request a new Shadow run.");
}
