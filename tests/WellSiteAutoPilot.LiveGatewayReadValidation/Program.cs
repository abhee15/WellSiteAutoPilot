// Live validation for Gap P235 (Gateway-mode scheduled read authority): proves a scheduled live read against a
// real CygNet well completes successfully under the default Gateway mode, with no service principal configured
// at all, and that the use is audited with the explicit "system:scheduler" actor. Exercises the real
// ScheduledShadowSchedulerService -> ExecutionService -> ExecutionRepository.PinReadSourcesAsync/ResolveReadAsync
// path against real Postgres, then reads the live current value directly through the same CygNet adapter the
// Integration Gateway uses (bypassing only the NATS/Gateway network hop, same approach as
// WellSiteAutoPilot.LiveMaFanoutValidation). Cleans up every row it creates, success or failure.
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using WellSiteAutoPilot.Application.Assets;
using WellSiteAutoPilot.Application.ConfiguredLogic;
using WellSiteAutoPilot.Application.Executions;
using WellSiteAutoPilot.Application.Logic;
using WellSiteAutoPilot.Application.Scheduling;
using WellSiteAutoPilot.Domain.ConfiguredLogic;
using WellSiteAutoPilot.Domain.Logic;
using WellSiteAutoPilot.Integration.Contracts.Providers;
using WellSiteAutoPilot.Integration.CygNet;
using WellSiteAutoPilot.Messaging.Contracts.Execution;
using WellSiteAutoPilot.Persistence;
using WellSiteAutoPilot.Persistence.Assets;
using WellSiteAutoPilot.Persistence.Audit;
using WellSiteAutoPilot.Persistence.ConfiguredLogic;
using WellSiteAutoPilot.Persistence.Connections;
using WellSiteAutoPilot.Persistence.Executions;
using WellSiteAutoPilot.Persistence.Logic;
using WellSiteAutoPilot.Persistence.Scheduling;
using WellSiteAutoPilot.Persistence.Security;
using WellSiteAutoPilot.Tests.Shared;

var connectionString = Environment.GetEnvironmentVariable("WSA_DATABASE_CONNECTION_STRING");
if (string.IsNullOrWhiteSpace(connectionString))
{
    throw new InvalidOperationException("WSA_DATABASE_CONNECTION_STRING is required.");
}

const string facilityTag = "CYG_DEMO.UIS::SAM_0001";
const string quantity = "PumpFillage";
const ushort domain = 27212;

var options = new DbContextOptionsBuilder<WellSiteAutoPilotDbContext>().UseNpgsql(connectionString).Options;
await using var dbContext = new WellSiteAutoPilotDbContext(options);
var clock = TimeProvider.System;

var assetService = new AssetService(new AssetRepository(dbContext), clock);
var moduleRepository = new LogicModuleCatalogRepository(dbContext);
var moduleCatalog = new LogicModuleCatalogService(moduleRepository, clock);
var configuredLogicRepository = new ConfiguredLogicRepository(dbContext, readRules: FixedReadRuleSource.Shipped);
var configuredLogicService = new ConfiguredLogicService(
    configuredLogicRepository, new AssetRepository(dbContext), moduleRepository, clock);
var executionRepository = new ExecutionRepository(dbContext, readRules: FixedReadRuleSource.Shipped);
var executionService = new ExecutionService(executionRepository, clock);
// Mirrors real DI wiring (Program.cs): ScheduledReadAuthorityOptions.Mode defaults to Gateway, and no setting
// override exists for this logic, so this is exactly "nothing configured" for read authority.
var authorityProvider = new ScheduledReadAuthorityProvider(
    new ScheduledReadAuthorityOptions(), new UserAccessRepository(dbContext),
    new DelegatedAuthorityAuditWriter(dbContext), clock);
var scheduler = new ScheduledShadowSchedulerService(
    configuredLogicRepository, new ConfiguredLogicScheduleRepository(dbContext), moduleRepository,
    executionRepository, executionService, clock, authorityProvider);

var createdAssetTypeId = Guid.Empty;
var createdWellId = Guid.Empty;
var createdConnectionId = Guid.Empty;
var createdLogicId = Guid.Empty;
var createdModuleId = Guid.Empty;
var createdPackageSha256 = (string?)null;

// Best-effort cleanup of a single statement. Used both for final teardown and for idempotent pre-cleanup of
// anything a prior interrupted run left behind, so one unexpected failure never blocks the rest.
async Task CleanupAsync(string sql)
{
    try { await dbContext.Database.ExecuteSqlRawAsync(sql); }
    catch (Exception ex) { Console.Error.WriteLine($"Cleanup step failed (continuing): {ex.Message}"); }
}

// Full teardown cascade for one configured-logic fixture this harness created (or a stale one left by a prior
// run), in FK-safe order.
async Task CleanupLogicAsync(Guid logicId)
{
    await CleanupAsync($"""DELETE FROM operations.execution_asset_scopes WHERE "LogicInstanceId" = '{logicId}'""");
    await CleanupAsync($"""DELETE FROM operations.executions WHERE "LogicInstanceId" = '{logicId}'""");
    await CleanupAsync($"""DELETE FROM audit.audit_events WHERE "TargetId" = '{logicId}'""");
    await CleanupAsync($"""
        DELETE FROM logic.configured_logic_asset_bindings
        WHERE "RevisionId" IN (SELECT "Id" FROM logic.configured_logic_revisions WHERE "ConfiguredLogicId" = '{logicId}')
        """);
    await CleanupAsync($"""
        DELETE FROM logic.configured_logic_data_bindings
        WHERE "RevisionId" IN (SELECT "Id" FROM logic.configured_logic_revisions WHERE "ConfiguredLogicId" = '{logicId}')
        """);
    await CleanupAsync($"""DELETE FROM logic.configured_logic_schedule_states WHERE "ConfiguredLogicId" = '{logicId}'""");
    await CleanupAsync($"""DELETE FROM logic.configured_logic_schedule_changes WHERE "ConfiguredLogicId" = '{logicId}'""");
    await CleanupAsync($"""UPDATE logic.configured_logic SET "ActiveRevisionId" = NULL WHERE "Id" = '{logicId}'""");
    await CleanupAsync($"""DELETE FROM logic.configured_logic_revisions WHERE "ConfiguredLogicId" = '{logicId}'""");
    await CleanupAsync($"""DELETE FROM logic.configured_logic WHERE "Id" = '{logicId}'""");
}

try
{
    // Idempotent pre-cleanup: a prior interrupted run may have left rows behind (e.g. if an earlier run's own
    // cleanup failed partway through). These are all harness-specific, deterministically-named fixtures, so it's
    // safe to remove any stragglers - in FK-safe order - before creating fresh ones.
    var staleLogicIds = await dbContext.ConfiguredLogicDefinitions.AsNoTracking()
        .Where(item => item.Name.StartsWith("Live Gateway Mode Validation "))
        .Select(item => item.Id).ToArrayAsync();
    foreach (var staleLogicId in staleLogicIds) await CleanupLogicAsync(staleLogicId);
    await CleanupAsync("""DELETE FROM logic.module_packages WHERE "Sha256" = repeat('b', 64)""");
    await CleanupAsync("""
        DELETE FROM audit.audit_events WHERE "TargetId" IN (SELECT "Id"::text FROM logic.logic_modules WHERE "ModuleId" = 'weatherford.live-gateway-mode-validation')
        """);
    await CleanupAsync("""DELETE FROM logic.logic_modules WHERE "ModuleId" = 'weatherford.live-gateway-mode-validation'""");
    await CleanupAsync("""
        DELETE FROM integration.source_bindings WHERE "ConnectionId" IN (SELECT "Id" FROM integration.connections WHERE "NormalizedName" = 'LIVE P235 CYGNET VALIDATION')
        """);
    await CleanupAsync("""
        DELETE FROM assets.assets WHERE "OwnerConnectionId" IN (SELECT "Id" FROM integration.connections WHERE "NormalizedName" = 'LIVE P235 CYGNET VALIDATION')
        """);
    await CleanupAsync("""DELETE FROM integration.connections WHERE "NormalizedName" = 'LIVE P235 CYGNET VALIDATION'""");
    await CleanupAsync("""DELETE FROM assets.asset_types WHERE "Key" LIKE 'live-gateway-mode-well-%'""");

    var wellType = await assetService.CreateAssetTypeAsync(new CreateAssetTypeCommand(
        $"live-gateway-mode-well-{Guid.NewGuid():N}", "Live Gateway Mode Well", """{"type":"object"}"""));
    createdAssetTypeId = wellType.Id;

    var now = DateTimeOffset.UtcNow;
    createdConnectionId = Guid.NewGuid();
    dbContext.Connections.Add(new ConnectionEntity
    {
        Id = createdConnectionId, Name = "Live P235 CygNet validation", NormalizedName = "LIVE P235 CYGNET VALIDATION",
        AdapterKey = AdapterReadRules.CygNetKey, SettingsVersion = 1, SettingsJson = $$"""{"Domain":"{{domain}}"}""",
        IsEnabled = true, Revision = 1, CreatedAtUtc = now, UpdatedAtUtc = now,
    });
    await dbContext.SaveChangesAsync();

    // AssetService.CreateAssetAsync's third parameter is a parent asset id, not a connection id, and offers no
    // way to set OwnerConnectionId (an import-time, init-only field). Insert the asset entity directly so the
    // dispatched execution's source binding resolves against a real, owned CygNet connection.
    createdWellId = Guid.NewGuid();
    dbContext.Assets.Add(new AssetEntity
    {
        Id = createdWellId, AssetTypeId = wellType.Id, Name = "Live Gateway Mode Well", AttributeValuesJson = "{}",
        IsActive = true, CreatedAtUtc = now, OwnerConnectionId = createdConnectionId,
    });
    await dbContext.SaveChangesAsync();

    dbContext.SourceBindings.Add(new SourceBindingEntity
    {
        Id = Guid.NewGuid(), ConnectionId = createdConnectionId, ResourceKind = AdapterReadRules.CygNetResourceKind,
        ExternalId = facilityTag, AssetId = createdWellId, CreatedAtUtc = now,
    });
    await dbContext.SaveChangesAsync();

    var manifest = $$"""
    {
      "manifestVersion": 1,
      "moduleId": "weatherford.live-gateway-mode-validation",
      "version": "1.0.0",
      "displayName": "Live Gateway Mode Validation",
      "publisher": "Weatherford",
      "runtime": "DotNet",
      "executionProfile": "ScheduledOneShot",
      "entryPoint": "Weatherford.LiveGatewayModeValidation.EntryPoint",
      "minimumSdkVersion": "1.0.0",
      "assetRequirements": [
        { "role": "well", "minimumCount": 1, "maximumCount": 1, "requiredAssetTypeKey": "{{wellType.Key}}", "requiredTraits": [] }
      ],
      "dataRequirements": [
        { "id": "pump-fillage", "assetRole": "well", "quantity": "{{quantity}}", "access": "Current", "canonicalUnit": "%",
          "maximumAgeSeconds": 600, "allowUncertainQuality": true }
      ],
      "commandRequirements": []
    }
    """;
    var packageSha256 = new string('b', 64);
    createdPackageSha256 = packageSha256;
    var installedModule = await moduleCatalog.RegisterAsync(new RegisterLogicModuleCommand(manifest, packageSha256, LogicModuleTrustStatus.TrustedPublisher));
    createdModuleId = installedModule.Id;
    // Reads can only be pinned onto the V3 (hosted package) request contract (PinModulePackageAsync), so this
    // harness must look like a fully published hosted module, not just a metadata-only registration. The real
    // publication pipeline (upload -> approve -> outbox-driven publish) is exercised elsewhere; here we only need
    // its two end states: package bytes present, and the "published" audit marker PinModulePackageAsync checks for.
    dbContext.LogicModulePackages.Add(new LogicModulePackageEntity
    {
        Sha256 = packageSha256, Content = [1, 2, 3], UploadedAtUtc = now, UploadedByUserId = Guid.Empty,
    });
    dbContext.AuditEvents.Add(new AuditEventEntity
    {
        Id = Guid.NewGuid(), OccurredAtUtc = now, ActorIdentity = "system:live-gateway-read-validation",
        Action = "logic-module.package-published", TargetType = "logic-module", TargetId = installedModule.Id.ToString("D"),
        DetailsJson = "{}",
    });
    await dbContext.SaveChangesAsync();

    var scheduleStart = DateTimeOffset.UtcNow.AddMinutes(-5);
    var configuredLogic = await configuredLogicService.CreateAsync(new CreateConfiguredLogicCommand(
        $"Live Gateway Mode Validation {Guid.NewGuid():N}", manifest, "{}",
        [new ConfiguredLogicAssetBindingCommand("well", createdWellId, "{}")],
        [new ConfiguredLogicDataBindingCommand("pump-fillage", createdWellId, AdapterReadRules.CygNetKey, facilityTag, "{}")],
        new ConfiguredLogicScheduleCommand(true, 60, scheduleStart, "UTC")));
    createdLogicId = configuredLogic.Id;
    var revision = configuredLogic.Revisions.Single();
    await configuredLogicService.ValidateRevisionAsync(configuredLogic.Id, revision.Id);
    await configuredLogicService.ActivateRevisionAsync(configuredLogic.Id, revision.Id);

    Console.WriteLine("=== P235 live validation: Gateway mode, no service principal configured, real CygNet well ===");
    var sweep = await scheduler.DispatchDueAsync(100);
    var decision = sweep.Decisions.Single(item => item.ConfiguredLogicId == configuredLogic.Id);
    Console.WriteLine($"Dispatch outcome: {decision.Outcome} (reason: {decision.ReasonCode ?? "(none)"})");
    if (decision.Outcome != ScheduledShadowDispatchOutcome.Dispatched || decision.ExecutionId is not { } executionId)
    {
        throw new InvalidOperationException(
            $"Expected the scheduled occurrence to dispatch under Gateway mode with no principal configured; got {decision.Outcome}/{decision.ReasonCode}.");
    }

    var execution = await dbContext.Executions.AsNoTracking().SingleAsync(item => item.Id == executionId);
    var request = JsonSerializer.Deserialize<ExecutionRequestedV3>(execution.RequestPayloadJson!, new JsonSerializerOptions(JsonSerializerDefaults.Web))
        ?? throw new InvalidOperationException("Dispatched execution did not persist a V3 request payload.");
    var input = request.Execution.Inputs.Single();
    var readPlanId = input.Source?.ReadPlanId ?? throw new InvalidOperationException("Dispatched execution did not pin a read plan (Gateway mode should still pin one).");

    var resolved = await executionRepository.ResolveReadAsync(executionId, readPlanId);
    Console.WriteLine($"ResolveReadAsync: adapter={resolved.AdapterKey} externalId={resolved.ExternalId} quantity={resolved.Quantity}");
    if (resolved.AdapterKey != AdapterReadRules.CygNetKey || resolved.ExternalId != facilityTag)
    {
        throw new InvalidOperationException("Resolved read authority did not pin the real CygNet connection/source.");
    }

    var provider = new CygNetCurrentDataProvider(new CygNetProviderOptions(domain, CygNetProviderOptions.DefaultQuantities));
    var value = await provider.GetCurrentAsync(resolved.ExternalId, resolved.Quantity);
    Console.WriteLine($"Live CygNet read: {value.Value?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? value.Text ?? "(none)"} " +
        $"{value.Unit} [{value.Quality}] at {value.TimestampUtc:O}");

    var audit = await dbContext.AuditEvents.AsNoTracking()
        .Where(item => item.Action == "scheduler.delegation.used" && item.TargetId == configuredLogic.Id.ToString())
        .OrderByDescending(item => item.OccurredAtUtc).FirstOrDefaultAsync();
    Console.WriteLine($"Audit actor: {audit?.ActorIdentity ?? "(none)"}");
    if (audit?.ActorIdentity != DelegatedReadAuthority.GatewayActorIdentity)
    {
        throw new InvalidOperationException($"Expected the scheduler.delegation.used audit actor to be '{DelegatedReadAuthority.GatewayActorIdentity}'.");
    }

    Console.WriteLine();
    Console.WriteLine("PASSED: Gateway-mode scheduled read, with no service principal configured, read a real CygNet " +
        "value end-to-end through the real dispatch/pin/resolve path and audited the Gateway actor.");
    return 0;
}
finally
{
    // Best-effort cleanup of everything this harness created, in dependency order. Each statement is isolated so
    // one unexpected failure (e.g. an FK this harness didn't anticipate) doesn't abort the rest of cleanup and
    // leave later-order rows behind for the next run to collide with.
    if (createdLogicId != Guid.Empty) await CleanupLogicAsync(createdLogicId);
    if (createdWellId != Guid.Empty)
    {
        await CleanupAsync($"""DELETE FROM integration.source_bindings WHERE "AssetId" = '{createdWellId}'""");
        await CleanupAsync($"""DELETE FROM assets.assets WHERE "Id" = '{createdWellId}'""");
    }
    if (createdConnectionId != Guid.Empty)
    {
        await CleanupAsync($"""DELETE FROM integration.connections WHERE "Id" = '{createdConnectionId}'""");
    }
    if (createdModuleId != Guid.Empty)
    {
        await CleanupAsync($"""DELETE FROM audit.audit_events WHERE "TargetId" = '{createdModuleId}'""");
        await CleanupAsync($"""DELETE FROM logic.logic_modules WHERE "Id" = '{createdModuleId}'""");
    }
    if (createdPackageSha256 is { } sha)
    {
        await CleanupAsync($"""DELETE FROM logic.module_packages WHERE "Sha256" = '{sha}'""");
    }
    if (createdAssetTypeId != Guid.Empty)
    {
        await CleanupAsync($"""DELETE FROM assets.asset_types WHERE "Id" = '{createdAssetTypeId}'""");
    }
}

