using Microsoft.EntityFrameworkCore;
using WellSiteAutoPilot.Application.Assets;
using WellSiteAutoPilot.Application.ConfiguredLogic;
using WellSiteAutoPilot.Application.Executions;
using WellSiteAutoPilot.Application.Logic;
using WellSiteAutoPilot.Application.Scheduling;
using WellSiteAutoPilot.Application.Security;
using WellSiteAutoPilot.Domain.ConfiguredLogic;
using WellSiteAutoPilot.Domain.Executions;
using WellSiteAutoPilot.Domain.Logic;
using WellSiteAutoPilot.Persistence;
using WellSiteAutoPilot.Persistence.Assets;
using WellSiteAutoPilot.Persistence.ConfiguredLogic;
using WellSiteAutoPilot.Persistence.Executions;
using WellSiteAutoPilot.Persistence.Logic;
using WellSiteAutoPilot.Tests.Shared;

CalendarScheduleChecks.Run();
FrequencyChangeChecks.Run();

// Presentation and dispatch share fixed UTC cadence, including exact boundaries and offsets.
var presentationStart = new DateTimeOffset(2026, 11, 1, 1, 30, 0, TimeSpan.FromHours(-4));
var presentationSchedule = new ConfiguredLogicSchedule(true, 60, presentationStart, "America/New_York");
if (ScheduleOccurrences.NextAfter(presentationSchedule, presentationStart.AddSeconds(-1)) != presentationStart.ToUniversalTime() ||
    ScheduleOccurrences.NextAfter(presentationSchedule, presentationStart) != presentationStart.AddMinutes(1).ToUniversalTime() ||
    ScheduleOccurrences.LatestDue(presentationSchedule, presentationStart.AddSeconds(90)) != presentationStart.AddMinutes(1).ToUniversalTime() ||
    ScheduleOccurrences.NextAfter(presentationSchedule with { Enabled = false }, presentationStart) is not null ||
    ScheduleOccurrences.NextAfter(presentationSchedule with { CadenceSeconds = 0 }, presentationStart) is not null ||
    ScheduleOccurrences.NextAfter(presentationSchedule with { StartAtUtc = DateTimeOffset.MaxValue.AddSeconds(-1) }, DateTimeOffset.MaxValue) is not null)
    throw new InvalidOperationException("Schedule presentation diverged from fixed UTC dispatch cadence.");
if (args.Contains("--schedule-presentation", StringComparer.Ordinal))
{
    var blockLog = new ScheduledDispatchBlockLog();
    var logicId = Guid.NewGuid();
    var revisionId = Guid.NewGuid();
    ScheduledShadowDispatchDecision Decide(ScheduledShadowDispatchOutcome outcome, string? reason) =>
        new(logicId, revisionId, presentationStart, outcome, reason, null);
    blockLog.Record([Decide(ScheduledShadowDispatchOutcome.InvalidConfiguration, "EXECUTION_READ_AUTHORITY_REQUIRED")], presentationStart);
    if (blockLog.Latest(logicId, revisionId)?.ReasonCode != "EXECUTION_READ_AUTHORITY_REQUIRED" ||
        blockLog.Latest(logicId, Guid.NewGuid()) is not null)
        throw new InvalidOperationException("A refused scheduled start was not remembered for its revision.");
    blockLog.Record([Decide(ScheduledShadowDispatchOutcome.NotDue, null)], presentationStart);
    if (blockLog.Latest(logicId, revisionId) is null)
        throw new InvalidOperationException("A not-due sweep must not clear a refused start.");
    blockLog.Record([Decide(ScheduledShadowDispatchOutcome.Dispatched, null)], presentationStart);
    if (blockLog.Latest(logicId, revisionId) is not null)
        throw new InvalidOperationException("A dispatched start must clear the refused start.");
    Console.WriteLine("Schedule presentation boundary checks passed.");
    return 0;
}

var connectionString = Environment.GetEnvironmentVariable("WSA_DATABASE_CONNECTION_STRING");
if (string.IsNullOrWhiteSpace(connectionString))
{
    throw new InvalidOperationException("WSA_DATABASE_CONNECTION_STRING is required.");
}

var options = new DbContextOptionsBuilder<WellSiteAutoPilotDbContext>()
    .UseNpgsql(connectionString)
    .Options;

await using var dbContext = new WellSiteAutoPilotDbContext(options);

var clock = new MutableTimeProvider(
    new DateTimeOffset(2026, 10, 8, 12, 10, 30, TimeSpan.Zero));

var assetRepository = new AssetRepository(dbContext);
var configuredLogicRepository = new ConfiguredLogicRepository(dbContext, readRules: FixedReadRuleSource.Shipped);
var executionRepository = new ExecutionRepository(dbContext, readRules: FixedReadRuleSource.Shipped);
var moduleRepository = new LogicModuleCatalogRepository(dbContext);

var assetService = new AssetService(assetRepository, clock);
var moduleCatalog = new LogicModuleCatalogService(moduleRepository, clock);
var configuredLogicService = new ConfiguredLogicService(
    configuredLogicRepository,
    assetRepository,
    moduleRepository,
    clock);
var executionService = new ExecutionService(executionRepository, clock);
var scheduler = new ScheduledShadowSchedulerService(
    configuredLogicRepository,
    new ConfiguredLogicScheduleRepository(dbContext),
    moduleRepository,
    executionRepository,
    executionService,
    clock);

var wellType = await assetService.CreateAssetTypeAsync(
    new CreateAssetTypeCommand(
        $"scheduled-well-{Guid.NewGuid():N}",
        "Scheduled Shadow Well",
        """{"type":"object"}"""));

var well = await assetService.CreateAssetAsync(
    new CreateAssetCommand(
        wellType.Id,
        "Scheduler Well 101",
        null,
        """{"field":"scheduler"}"""));

var manifest = $$"""
{
  "manifestVersion": 1,
  "moduleId": "weatherford.scheduler-shadow-test",
  "version": "1.0.0",
  "displayName": "Scheduler Shadow Test",
  "publisher": "Weatherford",
  "runtime": "DotNet",
  "executionProfile": "ScheduledOneShot",
  "entryPoint": "Weatherford.SchedulerShadowTest.EntryPoint",
  "minimumSdkVersion": "1.0.0",
  "assetRequirements": [
    {
      "role": "well",
      "minimumCount": 1,
      "maximumCount": 1,
      "requiredAssetTypeKey": "{{wellType.Key}}",
      "requiredTraits": []
    }
  ],
  "dataRequirements": [
    {
      "id": "pump-fillage",
      "assetRole": "well",
      "quantity": "PumpFillage",
      "access": "Current",
      "canonicalUnit": "%",
      "maximumAgeSeconds": 60,
      "allowUncertainQuality": false
    }
  ],
  "commandRequirements": []
}
""";

await moduleCatalog.RegisterAsync(
    new RegisterLogicModuleCommand(
        manifest,
        new string('a', 64),
        LogicModuleTrustStatus.TrustedPublisher));

var scheduleStart = new DateTimeOffset(
    2026,
    10,
    8,
    12,
    0,
    0,
    TimeSpan.Zero);

var configuredLogic = await configuredLogicService.CreateAsync(
    new CreateConfiguredLogicCommand(
        "Scheduled Pump Fillage Observer",
        manifest,
        """{"targetFillage":75}""",
        [
            new ConfiguredLogicAssetBindingCommand(
                "well",
                well.Id,
                """{"targetFillage":80}""")
        ],
        [
            new ConfiguredLogicDataBindingCommand(
                "pump-fillage",
                well.Id,
                "simulator",
                "WELL-101",
                "{}")
        ],
        new ConfiguredLogicScheduleCommand(
            true,
            60,
            scheduleStart,
            "UTC")));

var firstRevision = configuredLogic.Revisions.Single();
await configuredLogicService.ValidateRevisionAsync(
    configuredLogic.Id,
    firstRevision.Id);
await configuredLogicService.ActivateRevisionAsync(
    configuredLogic.Id,
    firstRevision.Id);

var firstSweep = await scheduler.DispatchDueAsync(100);
var firstDecision = firstSweep.Decisions.Single();

var expectedFirstOccurrence = new DateTimeOffset(
    2026,
    10,
    8,
    12,
    10,
    0,
    TimeSpan.Zero);

if (firstDecision.Outcome != ScheduledShadowDispatchOutcome.Dispatched ||
    firstDecision.ExecutionId is null ||
    firstDecision.ScheduledForUtc != expectedFirstOccurrence)
{
    throw new InvalidOperationException(
        "Scheduler did not dispatch exactly the latest due occurrence.");
}

var firstExecution = await executionService.GetRequiredAsync(
    firstDecision.ExecutionId.Value);

if (firstExecution.Trigger != ExecutionTriggerKind.Scheduled ||
    firstExecution.RequestContractVersion != 2 ||
    firstExecution.ScheduledForUtc != expectedFirstOccurrence)
{
    throw new InvalidOperationException(
        "Scheduled execution did not preserve V2 trigger metadata.");
}

var scopePersisted = await dbContext.ExecutionAssetScopes
    .AsNoTracking()
    .AnyAsync(
        item => item.ExecutionId == firstExecution.Id &&
                item.LogicInstanceId == configuredLogic.Id &&
                item.AssetId == well.Id);

if (!scopePersisted)
{
    throw new InvalidOperationException(
        "Scheduled execution did not persist its Asset concurrency scope.");
}

var duplicateSweep = await scheduler.DispatchDueAsync(100);
if (duplicateSweep.Decisions.Single().Outcome !=
    ScheduledShadowDispatchOutcome.AlreadyDispatched)
{
    throw new InvalidOperationException(
        "Scheduler did not suppress a duplicate scheduled occurrence.");
}

clock.Advance(TimeSpan.FromMinutes(1));

var overlapSweep = await scheduler.DispatchDueAsync(100);
if (overlapSweep.Decisions.Single().Outcome !=
    ScheduledShadowDispatchOutcome.OverlapBlocked)
{
    throw new InvalidOperationException(
        "Scheduler did not block an overlapping Configured Logic + Asset execution.");
}

await executionRepository.ApplyCompletedAsync(
    Guid.NewGuid(),
    "scheduler-test-result",
    firstExecution.Id,
    firstExecution.RequestedAtUtc,
    clock.GetUtcNow(),
    "SCHEDULER_TEST_COMPLETED",
    "{}");

var secondSweep = await scheduler.DispatchDueAsync(100);
var secondDecision = secondSweep.Decisions.Single();

var expectedSecondOccurrence = new DateTimeOffset(
    2026,
    10,
    8,
    12,
    11,
    0,
    TimeSpan.Zero);

if (secondDecision.Outcome != ScheduledShadowDispatchOutcome.Dispatched ||
    secondDecision.ScheduledForUtc != expectedSecondOccurrence ||
    secondDecision.ExecutionId is null)
{
    throw new InvalidOperationException(
        "Scheduler did not dispatch the next occurrence after overlap cleared.");
}

var secondExecution = await executionService.GetRequiredAsync(
    secondDecision.ExecutionId.Value);

clock.Advance(TimeSpan.FromMinutes(5));

var longDowntimeOverlap = await scheduler.DispatchDueAsync(100);
if (longDowntimeOverlap.Decisions.Single().Outcome !=
    ScheduledShadowDispatchOutcome.OverlapBlocked)
{
    throw new InvalidOperationException(
        "Scheduler did not preserve the no-overlap rule after a multi-interval gap.");
}

await executionRepository.ApplyCompletedAsync(
    Guid.NewGuid(),
    "scheduler-test-result",
    secondExecution.Id,
    secondExecution.RequestedAtUtc,
    clock.GetUtcNow(),
    "SCHEDULER_TEST_COMPLETED",
    "{}");

var resumedSweep = await scheduler.DispatchDueAsync(100);
var resumedDecision = resumedSweep.Decisions.Single();

var expectedResumedOccurrence = new DateTimeOffset(
    2026,
    10,
    8,
    12,
    16,
    0,
    TimeSpan.Zero);

if (resumedDecision.Outcome != ScheduledShadowDispatchOutcome.Dispatched ||
    resumedDecision.ScheduledForUtc != expectedResumedOccurrence)
{
    throw new InvalidOperationException(
        "Scheduler replayed missed intervals instead of dispatching only the latest due occurrence.");
}

// Live schedule state overrides what the revision declares; the scheduler and next-run reads share one resolver.
var liveScheduleRepository = new ConfiguredLogicScheduleRepository(dbContext);
var liveScheduleNow = clock.GetUtcNow();
var liveScheduleRevision = (await configuredLogicService.GetRequiredAsync(configuredLogic.Id)).Revisions
    .Single(item => item.Id == firstRevision.Id);
if (EffectiveSchedule.Resolve(liveScheduleRevision, null) != liveScheduleRevision.Schedule ||
    EffectiveSchedule.NextRunAt(liveScheduleRevision, null, liveScheduleNow) is null)
{
    throw new InvalidOperationException("Without live state the revision's own schedule must apply.");
}

var pausedState = await liveScheduleRepository.ApplyAsync(new ConfiguredLogicScheduleChangeRequest(
    configuredLogic.Id, firstRevision.Id, 0, ConfiguredLogicScheduleChangeKind.Paused,
    new ConfiguredLogicSchedule(false, 60, scheduleStart, "UTC"), "scheduler-test", liveScheduleNow, null));
var pausedSweepDecision = (await scheduler.DispatchDueAsync(100)).Decisions
    .Single(item => item.ConfiguredLogicId == configuredLogic.Id);
if (pausedSweepDecision.Outcome != ScheduledShadowDispatchOutcome.NotDue ||
    EffectiveSchedule.NextRunAt(liveScheduleRevision, pausedState, liveScheduleNow) is not null)
{
    throw new InvalidOperationException("A paused schedule must not dispatch and must show no next run.");
}

var futureStartState = await liveScheduleRepository.ApplyAsync(new ConfiguredLogicScheduleChangeRequest(
    configuredLogic.Id, firstRevision.Id, 1, ConfiguredLogicScheduleChangeKind.Resumed,
    new ConfiguredLogicSchedule(true, 60, liveScheduleNow.AddMinutes(10), "UTC"), "scheduler-test", liveScheduleNow, null));
var futureStartDecision = (await scheduler.DispatchDueAsync(100)).Decisions
    .Single(item => item.ConfiguredLogicId == configuredLogic.Id);
if (futureStartDecision.Outcome != ScheduledShadowDispatchOutcome.NotDue ||
    EffectiveSchedule.NextRunAt(liveScheduleRevision, futureStartState, liveScheduleNow) != liveScheduleNow.AddMinutes(10))
{
    throw new InvalidOperationException("A resumed schedule must wait for its own first occurrence.");
}

// State written against another revision must never decide the cadence.
if (EffectiveSchedule.Resolve(liveScheduleRevision, futureStartState with { BasedOnRevisionId = Guid.NewGuid() })
    != liveScheduleRevision.Schedule)
{
    throw new InvalidOperationException("State from another revision must be ignored.");
}

await dbContext.ConfiguredLogicScheduleStates
    .Where(item => item.ConfiguredLogicId == configuredLogic.Id)
    .ExecuteDeleteAsync();
if ((await scheduler.DispatchDueAsync(100)).Decisions.Single(item => item.ConfiguredLogicId == configuredLogic.Id).Outcome
    != ScheduledShadowDispatchOutcome.AlreadyDispatched)
{
    throw new InvalidOperationException("Removing live state must return the logic to its revision's schedule.");
}

var scheduledExecutions = await dbContext.Executions
    .AsNoTracking()
    .Where(item => item.LogicInstanceId == configuredLogic.Id)
    .OrderBy(item => item.ScheduledForUtc)
    .ToArrayAsync();

if (scheduledExecutions.Length != 3)
{
    throw new InvalidOperationException(
        "Scheduler persisted an unexpected number of occurrences.");
}

var occurrenceTimes = scheduledExecutions
    .Select(item => item.ScheduledForUtc)
    .ToArray();

if (occurrenceTimes[0] != expectedFirstOccurrence ||
    occurrenceTimes[1] != expectedSecondOccurrence ||
    occurrenceTimes[2] != expectedResumedOccurrence)
{
    throw new InvalidOperationException(
        "Scheduler persisted an unexpected occurrence sequence.");
}

// Use real persistence and independent asset scopes to prove that a transient
// failure in one candidate cannot starve another due candidate.
var faultedModuleId = $"weatherford.scheduler-fault-{Guid.NewGuid():N}";
var faultedManifest = manifest.Replace(
    "weatherford.scheduler-shadow-test",
    faultedModuleId,
    StringComparison.Ordinal);

await moduleCatalog.RegisterAsync(
    new RegisterLogicModuleCommand(
        faultedManifest,
        new string('b', 64),
        LogicModuleTrustStatus.TrustedPublisher));

var isolatedDefinitions = new List<ConfiguredLogicDefinition>();
var isolationManifests = new[] { faultedManifest, manifest };
var isolationNames = new[]
{
    "AA Scheduler Injected Failure",
    "AB Scheduler Healthy Candidate"
};

for (var index = 0; index < isolationNames.Length; index++)
{
    var isolationAsset = await assetService.CreateAssetAsync(
        new CreateAssetCommand(
            wellType.Id,
            $"Scheduler Isolation Well {index + 1}",
            null,
            """{"field":"scheduler-isolation"}"""));

    var definition = await configuredLogicService.CreateAsync(
        new CreateConfiguredLogicCommand(
            isolationNames[index],
            isolationManifests[index],
            """{"targetFillage":75}""",
            [
                new ConfiguredLogicAssetBindingCommand(
                    "well",
                    isolationAsset.Id,
                    "{}")
            ],
            [
                new ConfiguredLogicDataBindingCommand(
                    "pump-fillage",
                    isolationAsset.Id,
                    "simulator",
                    $"ISOLATION-WELL-{index + 1}",
                    "{}")
            ],
            new ConfiguredLogicScheduleCommand(
                true,
                60,
                scheduleStart,
                "UTC")));

    var revision = definition.Revisions.Single();
    await configuredLogicService.ValidateRevisionAsync(
        definition.Id,
        revision.Id);
    await configuredLogicService.ActivateRevisionAsync(
        definition.Id,
        revision.Id);
    isolatedDefinitions.Add(definition);
}

var failedDefinition = isolatedDefinitions[0];
var healthyDefinition = isolatedDefinitions[1];
var failedRevisionId = failedDefinition.Revisions.Single().Id;
var healthyRevisionId = healthyDefinition.Revisions.Single().Id;
var failedAssetIds = failedDefinition.Revisions.Single().AssetBindings.Select(item => item.AssetId).ToArray();
var healthyAssetIds = healthyDefinition.Revisions.Single().AssetBindings.Select(item => item.AssetId).ToArray();

var faultInjectingCatalog = new FaultInjectingModuleCatalogRepository(
    moduleRepository,
    faultedModuleId);
var isolatedScheduler = new ScheduledShadowSchedulerService(
    configuredLogicRepository,
    new ConfiguredLogicScheduleRepository(dbContext),
    faultInjectingCatalog,
    executionRepository,
    executionService,
    clock);

var failureSweep = await isolatedScheduler.DispatchDueAsync(100);
var failureDecisions = failureSweep.Decisions.ToArray();
var failedDecision = failureDecisions.Single(
    item => item.ConfiguredLogicId == failedDefinition.Id);
var healthyDecision = failureDecisions.Single(
    item => item.ConfiguredLogicId == healthyDefinition.Id);

if (failedDecision.Outcome != ScheduledShadowDispatchOutcome.DispatchFailed ||
    failedDecision.ReasonCode != "SCHEDULER_DISPATCH_FAILED" ||
    failedDecision.ExecutionId is not null ||
    failedDecision.ScheduledForUtc != expectedResumedOccurrence ||
    healthyDecision.Outcome != ScheduledShadowDispatchOutcome.Dispatched ||
    healthyDecision.ExecutionId is null ||
    Array.FindIndex(
        failureDecisions,
        item => item.ConfiguredLogicId == failedDefinition.Id) >=
    Array.FindIndex(
        failureDecisions,
        item => item.ConfiguredLogicId == healthyDefinition.Id))
{
    throw new InvalidOperationException(
        "Scheduler did not isolate a failed candidate while dispatching the next due candidate.");
}

var isolationOccurrence = expectedResumedOccurrence;
if (await executionRepository.ScheduledOccurrenceExistsAsync(
        failedRevisionId,
        isolationOccurrence,
        failedAssetIds) ||
    !await executionRepository.ScheduledOccurrenceExistsAsync(
        healthyRevisionId,
        isolationOccurrence,
        healthyAssetIds))
{
    throw new InvalidOperationException(
        "Failed dispatch wrote an occurrence, or the healthy candidate was not persisted.");
}

// Retry the same clock interval. Only the previously failed occurrence may
// dispatch; the successful candidate must stay deduplicated.
faultInjectingCatalog.FailTargetGet = false;
var recoveredSweep = await isolatedScheduler.DispatchDueAsync(100);
var recoveredFailure = recoveredSweep.Decisions.Single(
    item => item.ConfiguredLogicId == failedDefinition.Id);
var recoveredHealthy = recoveredSweep.Decisions.Single(
    item => item.ConfiguredLogicId == healthyDefinition.Id);

if (recoveredFailure.Outcome != ScheduledShadowDispatchOutcome.Dispatched ||
    recoveredFailure.ExecutionId is null ||
    recoveredHealthy.Outcome != ScheduledShadowDispatchOutcome.AlreadyDispatched ||
    !await executionRepository.ScheduledOccurrenceExistsAsync(
        failedRevisionId,
        isolationOccurrence,
        failedAssetIds))
{
    throw new InvalidOperationException(
        "Scheduler retry did not recover the failed occurrence without duplicate dispatch.");
}

// Caller cancellation is not a per-candidate failure. The sweep must stop
// immediately and must not enqueue either next-interval occurrence.
clock.Advance(TimeSpan.FromMinutes(1));
var cancelledOccurrence = new DateTimeOffset(
    2026, 10, 8, 12, 17, 0, TimeSpan.Zero);

using (var cancellation = new CancellationTokenSource())
{
    faultInjectingCatalog.CancelTargetGet = cancellation;

    try
    {
        await isolatedScheduler.DispatchDueAsync(100, cancellation.Token);
        throw new InvalidOperationException(
            "Scheduler swallowed cancellation and continued the sweep.");
    }
    catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
    {
        // Expected: cancellation must propagate to the hosting scheduler.
    }
    finally
    {
        faultInjectingCatalog.CancelTargetGet = null;
    }
}

if (await executionRepository.ScheduledOccurrenceExistsAsync(
        failedRevisionId,
        cancelledOccurrence,
        failedAssetIds) ||
    await executionRepository.ScheduledOccurrenceExistsAsync(
        healthyRevisionId,
        cancelledOccurrence,
        healthyAssetIds))
{
    throw new InvalidOperationException(
        "Cancelled sweep persisted a scheduled occurrence.");
}

// P235: Gateway mode is the default (no principal configured, no authorityProvider passed at all) and must skip
// only the per-asset grant check; every structural pin check still applies, so the live read still refuses at
// the same point a configured ServicePrincipal would (there is no real connection/source binding here). The
// ServicePrincipal mode is opt-in and preserves the pre-P235 behavior exactly: fail closed with no principal,
// refuse the same structural check once a principal is configured, and revoke on deactivation.
{
    var liveWell = await assetService.CreateAssetAsync(
        new CreateAssetCommand(wellType.Id, "Scheduler Live Read Well", null, "{}"));
    var liveLogic = await configuredLogicService.CreateAsync(
        new CreateConfiguredLogicCommand(
            $"Scheduled live read {Guid.NewGuid():N}",
            manifest,
            """{"targetFillage":75}""",
            [new ConfiguredLogicAssetBindingCommand("well", liveWell.Id, "{}")],
            [new ConfiguredLogicDataBindingCommand("pump-fillage", liveWell.Id, "cygnet", "SITE::WELL", "{}")],
            new ConfiguredLogicScheduleCommand(true, 60, scheduleStart, "UTC")));
    var liveRevision = liveLogic.Revisions.Single();
    await configuredLogicService.ValidateRevisionAsync(liveLogic.Id, liveRevision.Id);
    await configuredLogicService.ActivateRevisionAsync(liveLogic.Id, liveRevision.Id);

    // Case 1: Gateway mode (the `scheduler` built above has no authorityProvider, which now defaults to Gateway).
    // With nothing configured at all it must get past the authority check and reach the same structural refusal
    // a configured ServicePrincipal would, proving the grant check -- not the structural checks -- was skipped.
    var gatewayResult = (await scheduler.DispatchDueAsync(100)).Decisions
        .Single(item => item.ConfiguredLogicId == liveLogic.Id);
    if (gatewayResult.ReasonCode != "EXECUTION_READ_SOURCE_INVALID")
    {
        throw new InvalidOperationException(
            "Gateway mode with nothing configured must reach the structural refusal, not fail closed on authority.");
    }

    // Case 2: ServicePrincipal mode, opt-in, with none configured -- still fails closed exactly as before P235.
    var unconfiguredIdentities = new FakeIdentityRepository(Guid.NewGuid());
    var unconfiguredProvider = new ScheduledReadAuthorityProvider(
        new ScheduledReadAuthorityOptions { Mode = ReadAuthorityMode.ServicePrincipal },
        unconfiguredIdentities, new WellSiteAutoPilot.Persistence.Scheduling.DelegatedAuthorityAuditWriter(dbContext), clock);
    var unconfiguredScheduler = new ScheduledShadowSchedulerService(
        configuredLogicRepository, new ConfiguredLogicScheduleRepository(dbContext), moduleRepository, executionRepository, executionService, clock,
        unconfiguredProvider);
    var withoutAuthority = (await unconfiguredScheduler.DispatchDueAsync(100)).Decisions
        .Single(item => item.ConfiguredLogicId == liveLogic.Id);
    if (withoutAuthority.ReasonCode != "EXECUTION_READ_AUTHORITY_REQUIRED")
    {
        throw new InvalidOperationException("ServicePrincipal mode with none configured did not fail closed.");
    }

    // Case 3: ServicePrincipal mode, opt-in, with a configured and active principal -- behaves exactly as before
    // P235: the grant check now passes, so the occurrence reaches the same structural refusal as Gateway mode.
    var principalId = Guid.NewGuid();
    var identities = new FakeIdentityRepository(principalId);
    var authorizedProvider = new ScheduledReadAuthorityProvider(
        new ScheduledReadAuthorityOptions { Mode = ReadAuthorityMode.ServicePrincipal, ServicePrincipalUserId = principalId },
        identities, new WellSiteAutoPilot.Persistence.Scheduling.DelegatedAuthorityAuditWriter(dbContext), clock);
    var authorizedScheduler = new ScheduledShadowSchedulerService(
        configuredLogicRepository, new ConfiguredLogicScheduleRepository(dbContext), moduleRepository, executionRepository, executionService, clock,
        authorizedProvider);
    var withAuthority = (await authorizedScheduler.DispatchDueAsync(100)).Decisions
        .Single(item => item.ConfiguredLogicId == liveLogic.Id);
    if (withAuthority.ReasonCode != "EXECUTION_READ_SOURCE_INVALID")
    {
        throw new InvalidOperationException("ServicePrincipal mode with an active principal did not pass the authority check.");
    }

    // The audit actor is present in both modes. The dispatch above never reaches a successful execution (there
    // is no real connection/source binding in this fixture), so RecordUseAsync is exercised directly here against
    // each resolved authority, exactly as the scheduler would call it after a successful dispatch.
    var auditedExecutionId = Guid.NewGuid();
    var gatewayProvider = new ScheduledReadAuthorityProvider(new ScheduledReadAuthorityOptions(), unconfiguredIdentities,
        new WellSiteAutoPilot.Persistence.Scheduling.DelegatedAuthorityAuditWriter(dbContext), clock);
    var gatewayAuthority = await gatewayProvider.ResolveAsync(liveLogic.Id, liveRevision.Id, scheduleStart);
    await gatewayProvider.RecordUseAsync(liveLogic.Id, liveRevision.Id, scheduleStart, gatewayAuthority, auditedExecutionId);
    var gatewayAudit = await dbContext.AuditEvents.Where(item =>
            item.Action == "scheduler.delegation.used" && item.TargetId == liveLogic.Id.ToString() &&
            item.DetailsJson.Contains(auditedExecutionId.ToString()))
        .SingleOrDefaultAsync();
    if (gatewayAudit?.ActorIdentity != "system:scheduler")
    {
        throw new InvalidOperationException("Gateway mode did not audit with the system:scheduler actor.");
    }

    var principalAuthority = await authorizedProvider.ResolveAsync(liveLogic.Id, liveRevision.Id, scheduleStart);
    var principalExecutionId = Guid.NewGuid();
    await authorizedProvider.RecordUseAsync(liveLogic.Id, liveRevision.Id, scheduleStart, principalAuthority, principalExecutionId);
    var principalAudit = await dbContext.AuditEvents.Where(item =>
            item.Action == "scheduler.delegation.used" && item.TargetId == liveLogic.Id.ToString() &&
            item.DetailsJson.Contains(principalExecutionId.ToString()))
        .SingleOrDefaultAsync();
    if (principalAudit?.ActorIdentity != $"service-principal:{principalId}")
    {
        throw new InvalidOperationException("ServicePrincipal mode did not audit with the resolved principal's actor identity.");
    }

    // Case 4: revocation -- deactivating the service principal still refuses the occurrence and is audited,
    // unchanged from pre-P235 behavior. Gateway mode has no principal to revoke, so this only applies here.
    identities.Active = false;
    var revoked = (await authorizedScheduler.DispatchDueAsync(100)).Decisions
        .Single(item => item.ConfiguredLogicId == liveLogic.Id);
    var refusedAudits = await dbContext.AuditEvents.CountAsync(item =>
        item.Action == "scheduler.delegation.refused" && item.TargetId == liveLogic.Id.ToString());
    if (revoked.ReasonCode != "SCHEDULER_READ_AUTHORITY_REVOKED" || refusedAudits < 1)
    {
        throw new InvalidOperationException("Revoked service principal was not refused and audited.");
    }
}

// The scheduler read-authority deployment setting (ADR-010): an admin-saved override in the database takes
// precedence over configuration, and explicitly clearing it also overrides configuration (it is not "unset").
{
    var configPrincipalId = Guid.NewGuid();
    var dbPrincipalId = Guid.NewGuid();
    var settingRepository = new WellSiteAutoPilot.Persistence.Scheduling.SchedulerReadAuthoritySettingRepository(dbContext, clock);
    var identities = new FakeIdentityRepository(dbPrincipalId);

    if (await settingRepository.GetAsync() is not null)
    {
        throw new InvalidOperationException("A fresh deployment already had a scheduler read-authority setting saved.");
    }

    var provider = new ScheduledReadAuthorityProvider(
        new ScheduledReadAuthorityOptions { Mode = ReadAuthorityMode.ServicePrincipal, ServicePrincipalUserId = configPrincipalId },
        identities, new WellSiteAutoPilot.Persistence.Scheduling.DelegatedAuthorityAuditWriter(dbContext), clock, settingRepository);
    var beforeSave = await provider.ResolveAsync(Guid.NewGuid(), Guid.NewGuid(), scheduleStart);
    if (beforeSave.PrincipalId != configPrincipalId)
    {
        throw new InvalidOperationException("Without a saved setting the scheduler did not fall back to the configured principal.");
    }

    var changedByUserId = Guid.NewGuid();
    await settingRepository.SetAsync(dbPrincipalId, changedByUserId, "admin@example.test");
    var stored = await settingRepository.GetAsync() ??
        throw new InvalidOperationException("Saved scheduler read-authority setting was not read back.");
    if (stored.ServicePrincipalUserId != dbPrincipalId)
    {
        throw new InvalidOperationException("Saved scheduler read-authority setting did not round-trip the principal.");
    }

    var afterSave = await provider.ResolveAsync(Guid.NewGuid(), Guid.NewGuid(), scheduleStart);
    if (afterSave.PrincipalId != dbPrincipalId)
    {
        throw new InvalidOperationException("A saved scheduler read-authority setting did not take precedence over configuration.");
    }

    var changeAudits = await dbContext.AuditEvents.CountAsync(item =>
        item.Action == "settings.scheduler-read-authority.changed" &&
        item.TargetId == WellSiteAutoPilot.Persistence.Scheduling.SchedulerReadAuthoritySettingEntity.SingletonKey);
    if (changeAudits < 1)
    {
        throw new InvalidOperationException("Saving the scheduler read-authority setting was not audited.");
    }

    await settingRepository.SetAsync(null, changedByUserId, "admin@example.test");
    var cleared = await provider.ResolveAsync(Guid.NewGuid(), Guid.NewGuid(), scheduleStart);
    if (cleared.PrincipalId is not null)
    {
        throw new InvalidOperationException("Explicitly clearing the scheduler read-authority setting still resolved a configured principal.");
    }
}

// Batch assignment: one Configured Logic revision bound to N assets (e.g. all AEBEAM wells) dispatches N
// independent, single-asset executions on the shared schedule tick. Each asset's dedup/overlap/completion is
// isolated from its siblings: one asset finishing or overlapping never affects the others.
{
    var batchWellType = await assetService.CreateAssetTypeAsync(
        new CreateAssetTypeCommand(
            $"batch-well-{Guid.NewGuid():N}",
            "Batch Scheduled Well",
            """{"type":"object"}"""));

    var batchWellA = await assetService.CreateAssetAsync(
        new CreateAssetCommand(batchWellType.Id, "Batch Well A", null, """{"field":"batch"}"""));
    var batchWellB = await assetService.CreateAssetAsync(
        new CreateAssetCommand(batchWellType.Id, "Batch Well B", null, """{"field":"batch"}"""));

    var batchManifest = $$"""
    {
      "manifestVersion": 1,
      "moduleId": "weatherford.scheduler-shadow-batch-test",
      "version": "1.0.0",
      "displayName": "Scheduler Shadow Batch Test",
      "publisher": "Weatherford",
      "runtime": "DotNet",
      "executionProfile": "ScheduledOneShot",
      "entryPoint": "Weatherford.SchedulerShadowBatchTest.EntryPoint",
      "minimumSdkVersion": "1.0.0",
      "assetRequirements": [
        {
          "role": "well",
          "minimumCount": 1,
          "maximumCount": 2,
          "requiredAssetTypeKey": "{{batchWellType.Key}}",
          "requiredTraits": []
        }
      ],
      "dataRequirements": [
        {
          "id": "pump-fillage",
          "assetRole": "well",
          "quantity": "PumpFillage",
          "access": "Current",
          "canonicalUnit": "%",
          "maximumAgeSeconds": 60,
          "allowUncertainQuality": false
        }
      ],
      "commandRequirements": []
    }
    """;

    await moduleCatalog.RegisterAsync(
        new RegisterLogicModuleCommand(
            batchManifest,
            new string('b', 64),
            LogicModuleTrustStatus.TrustedPublisher));

    var batchScheduleStart = clock.GetUtcNow();

    var batchConfiguredLogic = await configuredLogicService.CreateAsync(
        new CreateConfiguredLogicCommand(
            "Batch Pump Fillage Observer",
            batchManifest,
            """{"targetFillage":75}""",
            [
                new ConfiguredLogicAssetBindingCommand("well", batchWellA.Id, """{"targetFillage":80}"""),
                new ConfiguredLogicAssetBindingCommand("well", batchWellB.Id, """{"targetFillage":80}""")
            ],
            [
                new ConfiguredLogicDataBindingCommand("pump-fillage", batchWellA.Id, "simulator", "WELL-A", "{}"),
                new ConfiguredLogicDataBindingCommand("pump-fillage", batchWellB.Id, "simulator", "WELL-B", "{}")
            ],
            new ConfiguredLogicScheduleCommand(true, 60, batchScheduleStart, "UTC")));

    var batchRevision = batchConfiguredLogic.Revisions.Single();
    await configuredLogicService.ValidateRevisionAsync(batchConfiguredLogic.Id, batchRevision.Id);
    await configuredLogicService.ActivateRevisionAsync(batchConfiguredLogic.Id, batchRevision.Id);

    clock.Advance(TimeSpan.FromMinutes(1));

    var batchSweep = await scheduler.DispatchDueAsync(100);
    var batchDecisions = batchSweep.Decisions
        .Where(item => item.ConfiguredLogicId == batchConfiguredLogic.Id)
        .ToArray();

    if (batchDecisions.Length != 2 ||
        batchDecisions.Any(item => item.Outcome != ScheduledShadowDispatchOutcome.Dispatched) ||
        batchDecisions.Select(item => item.ExecutionId).Distinct().Count() != 2)
    {
        throw new InvalidOperationException(
            "Scheduler did not fan out a batch-configured revision into one independent execution per asset.");
    }

    var batchExecutionIds = batchDecisions.Select(item => item.ExecutionId!.Value).ToArray();
    var batchScopes = await dbContext.ExecutionAssetScopes
        .AsNoTracking()
        .Where(item => batchExecutionIds.Contains(item.ExecutionId))
        .ToArrayAsync();

    if (batchScopes.Length != 2 ||
        batchScopes.GroupBy(item => item.ExecutionId).Any(group => group.Count() != 1) ||
        !batchScopes.Select(item => item.AssetId).Order()
            .SequenceEqual(new[] { batchWellA.Id, batchWellB.Id }.Order()))
    {
        throw new InvalidOperationException(
            "A batch execution did not remain scoped to exactly its own single asset.");
    }

    // Complete only Well A's execution; Well B's remains open. Both should independently sit on the overlap
    // rule for their next tick, with A newly eligible and B still blocked.
    var wellAExecutionId = batchScopes.Single(scope => scope.AssetId == batchWellA.Id).ExecutionId;
    var wellAExecution = await executionService.GetRequiredAsync(wellAExecutionId);

    await executionRepository.ApplyCompletedAsync(
        Guid.NewGuid(),
        "scheduler-batch-test-result",
        wellAExecution.Id,
        wellAExecution.RequestedAtUtc,
        clock.GetUtcNow(),
        "SCHEDULER_BATCH_TEST_COMPLETED",
        "{}");

    clock.Advance(TimeSpan.FromMinutes(1));

    var batchSecondSweep = await scheduler.DispatchDueAsync(100);
    var batchSecondDecisions = batchSecondSweep.Decisions
        .Where(item => item.ConfiguredLogicId == batchConfiguredLogic.Id)
        .ToArray();

    var wellAScope = batchScopes.Single(item => item.AssetId == batchWellA.Id);
    var wellBScope = batchScopes.Single(item => item.AssetId == batchWellB.Id);

    var wellADecision = batchSecondDecisions.SingleOrDefault(item =>
        dbContext.ExecutionAssetScopes.AsNoTracking()
            .Any(scope => scope.ExecutionId == item.ExecutionId && scope.AssetId == batchWellA.Id));
    var wellBDecision = batchSecondDecisions.SingleOrDefault(item =>
        item.Outcome == ScheduledShadowDispatchOutcome.OverlapBlocked);

    if (batchSecondDecisions.Length != 2 ||
        wellADecision is null ||
        wellADecision.Outcome != ScheduledShadowDispatchOutcome.Dispatched ||
        wellBDecision is null ||
        wellBDecision.Outcome != ScheduledShadowDispatchOutcome.OverlapBlocked)
    {
        throw new InvalidOperationException(
            "Completing one asset's batch execution affected a sibling asset's independent dispatch/overlap state.");
    }
}

// The batch size is a page size, not a cap: with a page of one every active scheduled configuration is still
// evaluated exactly once, and the same ones as with a large page.
{
    var wholeSweep = await scheduler.DispatchDueAsync(100);
    var pagedSweep = await scheduler.DispatchDueAsync(1);
    var wholeIds = wholeSweep.Decisions.Select(item => item.ConfiguredLogicId).Order().ToArray();
    var pagedIds = pagedSweep.Decisions.Select(item => item.ConfiguredLogicId).Order().ToArray();
    // Note: a batch-configured logic legitimately produces one decision per bound asset for a single
    // candidate evaluation, so decision ids are no longer guaranteed distinct here. The SequenceEqual check
    // below still fully guarantees paging produces the exact same multiset of decisions as a single large page.
    if (wholeSweep.CandidateCount < 3 ||
        pagedSweep.CandidateCount != wholeSweep.CandidateCount ||
        !wholeIds.SequenceEqual(pagedIds))
    {
        throw new InvalidOperationException("A small scheduler page left active configurations unevaluated or evaluated one twice.");
    }
}

Console.WriteLine(
    "Scheduled Shadow due calculation, durable dispatch, idempotency, overlap blocking, and no-burst replay, candidate failure isolation, recovery, cancellation, paging, and scheduler read-authority setting checks passed.");
return 0;

file sealed class FakeIdentityRepository(Guid id) : IUserIdentityRepository
{
    public bool Active { get; set; } = true;

    public Task<WellSiteAutoPilot.Domain.Security.UserIdentity?> GetIdentityAsync(Guid userId, CancellationToken cancellationToken = default) =>
        Task.FromResult<WellSiteAutoPilot.Domain.Security.UserIdentity?>(userId == id
            ? new WellSiteAutoPilot.Domain.Security.UserIdentity(id, "svc", "svc", null, Active, DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch)
            : null);

    public Task<IReadOnlyCollection<WellSiteAutoPilot.Domain.Security.UserIdentity>> ListIdentitiesAsync(int limit, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    public Task<WellSiteAutoPilot.Domain.Security.UserIdentity> UpsertIdentityAsync(string identityKey, string identityName,
        string normalizedIdentityName, string? displayName, DateTimeOffset seenAtUtc, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();
}

file sealed class MutableTimeProvider(DateTimeOffset utcNow) : TimeProvider
{
    private DateTimeOffset _utcNow = utcNow.ToUniversalTime();

    public override DateTimeOffset GetUtcNow() => _utcNow;

    public void Advance(TimeSpan amount)
    {
        _utcNow = _utcNow.Add(amount);
    }
}


file sealed class FaultInjectingModuleCatalogRepository(
    ILogicModuleCatalogRepository inner,
    string faultedModuleId) : ILogicModuleCatalogRepository
{
    public Task<InstalledLogicModule> RegisterAuthorizedAsync(InstalledLogicModule logicModule, AccessSubject subject,
        SecurityActorContext actor, CancellationToken cancellationToken = default) =>
        inner.RegisterAuthorizedAsync(logicModule, subject, actor, cancellationToken);

    public bool FailTargetGet { get; set; } = true;

    public CancellationTokenSource? CancelTargetGet { get; set; }

    public Task<InstalledLogicModule?> GetAsync(
        string moduleId,
        string version,
        CancellationToken cancellationToken = default)
    {
        if (string.Equals(moduleId, faultedModuleId, StringComparison.Ordinal))
        {
            if (CancelTargetGet is { } cancellationSource)
            {
                cancellationSource.Cancel();
                cancellationToken.ThrowIfCancellationRequested();
            }

            if (FailTargetGet)
            {
                throw new InvalidOperationException(
                    "Injected catalog failure for scheduler isolation regression.");
            }
        }

        return inner.GetAsync(moduleId, version, cancellationToken);
    }

    public Task<IReadOnlyCollection<InstalledLogicModule>> ListAsync(
        string? moduleId,
        int limit,
        int offset = 0, CancellationToken cancellationToken = default) =>
        inner.ListAsync(moduleId, limit, offset, cancellationToken);

    public Task AddAsync(
        InstalledLogicModule module,
        CancellationToken cancellationToken = default) =>
        inner.AddAsync(module, cancellationToken);
}
