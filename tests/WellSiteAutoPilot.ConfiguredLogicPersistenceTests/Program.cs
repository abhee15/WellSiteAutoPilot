using Microsoft.EntityFrameworkCore;
using WellSiteAutoPilot.Application.Assets;
using WellSiteAutoPilot.Application.ConfiguredLogic;
using WellSiteAutoPilot.Application.Logic;
using WellSiteAutoPilot.Application.Scheduling;
using WellSiteAutoPilot.Domain.ConfiguredLogic;
using WellSiteAutoPilot.Domain.Executions;
using WellSiteAutoPilot.Domain.Logic;
using WellSiteAutoPilot.Persistence;
using WellSiteAutoPilot.Persistence.Assets;
using WellSiteAutoPilot.Persistence.ConfiguredLogic;
using WellSiteAutoPilot.Persistence.Logic;
using WellSiteAutoPilot.Failures;
using WellSiteAutoPilot.Tests.Shared;

var connectionString = Environment.GetEnvironmentVariable("WSA_DATABASE_CONNECTION_STRING");
if (string.IsNullOrWhiteSpace(connectionString))
{
    throw new InvalidOperationException("WSA_DATABASE_CONNECTION_STRING is required.");
}

var options = new DbContextOptionsBuilder<WellSiteAutoPilotDbContext>()
    .UseNpgsql(connectionString)
    .Options;

await SerializableWriteChecks.RunAsync(options, connectionString);

await using var dbContext = new WellSiteAutoPilotDbContext(options);
var assetRepository = new AssetRepository(dbContext);
var configuredLogicRepository = new ConfiguredLogicRepository(dbContext, readRules: FixedReadRuleSource.Shipped);
var moduleCatalogRepository = new LogicModuleCatalogRepository(dbContext);
var moduleCatalogService = new LogicModuleCatalogService(
    moduleCatalogRepository,
    TimeProvider.System);
var assetService = new AssetService(assetRepository, TimeProvider.System);
var configuredLogicService = new ConfiguredLogicService(
    configuredLogicRepository,
    assetRepository,
    moduleCatalogRepository,
    TimeProvider.System);

var wellType = await assetService.CreateAssetTypeAsync(
    new CreateAssetTypeCommand(
        $"well-configured-{Guid.NewGuid():N}",
        "Configured Logic Well",
        """{"type":"object"}"""));

var well = await assetService.CreateAssetAsync(
    new CreateAssetCommand(
        wellType.Id,
        "Well CL-101",
        null,
        """{"field":"ConfiguredLogic"}"""));

var manifest = $$"""
{
  "manifestVersion": 1,
  "moduleId": "weatherford.configured-logic-test",
  "version": "1.0.0",
  "displayName": "Configured Logic Test",
  "publisher": "Weatherford",
  "runtime": "DotNet",
  "executionProfile": "ScheduledOneShot",
  "entryPoint": "Weatherford.ConfiguredLogicTest.EntryPoint",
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

await moduleCatalogService.RegisterAsync(
    new RegisterLogicModuleCommand(
        manifest,
        "1111111111111111111111111111111111111111111111111111111111111111",
        LogicModuleTrustStatus.TrustedPublisher));

var created = await configuredLogicService.CreateAsync(
    new CreateConfiguredLogicCommand(
        "Pump Fillage Observer",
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
                "provider-simulator",
                "well-cl-101",
                """{"source":"PumpFillage"}""")
        ],
        new ConfiguredLogicScheduleCommand(
            true,
            60,
            DateTimeOffset.UtcNow,
            "UTC")));

var revision1 = created.Revisions.Single();

if (created.ActiveRevisionId is not null ||
    revision1.RevisionNumber != 1 ||
    revision1.Mode != ExecutionMode.Shadow ||
    revision1.Status != ConfiguredLogicRevisionStatus.Draft ||
    revision1.AssetBindings.Single().AssetId != well.Id ||
    revision1.DataBindings.Single().AssetId != well.Id ||
    revision1.Schedule is null ||
    revision1.Schedule.CadenceSeconds != 60)
{
    throw new InvalidOperationException(
        "New Configured Logic did not persist as a Shadow Draft with the expected Asset binding.");
}

var validated1 = await configuredLogicService.ValidateRevisionAsync(
    created.Id,
    revision1.Id);

if (validated1.Status != ConfiguredLogicRevisionStatus.Validated ||
    validated1.ValidatedAtUtc is null)
{
    throw new InvalidOperationException("Configured Logic revision did not validate.");
}

var active1 = await configuredLogicService.ActivateRevisionAsync(
    created.Id,
    revision1.Id);

if (active1.Status != ConfiguredLogicRevisionStatus.Active ||
    active1.ActivatedAtUtc is null)
{
    throw new InvalidOperationException("Configured Logic revision did not activate.");
}

var manifestV11 = manifest.Replace("\"version\": \"1.0.0\"", "\"version\": \"1.1.0\"");

await moduleCatalogService.RegisterAsync(
    new RegisterLogicModuleCommand(
        manifestV11,
        "2222222222222222222222222222222222222222222222222222222222222222",
        LogicModuleTrustStatus.TrustedPublisher));

var revision2 = await configuredLogicService.CreateRevisionAsync(
    created.Id,
    new CreateConfiguredLogicRevisionCommand(
        manifestV11,
        """{"targetFillage":78}""",
        [
            new ConfiguredLogicAssetBindingCommand(
                "well",
                well.Id,
                """{"targetFillage":82}""")
        ],
        [
            new ConfiguredLogicDataBindingCommand(
                "pump-fillage",
                well.Id,
                "provider-simulator",
                "well-cl-101",
                """{"source":"PumpFillage"}""")
        ],
        new ConfiguredLogicScheduleCommand(
            true,
            120,
            DateTimeOffset.UtcNow,
            "UTC")));

if (revision2.RevisionNumber != 2 ||
    revision2.Status != ConfiguredLogicRevisionStatus.Draft ||
    revision2.Mode != ExecutionMode.Shadow)
{
    throw new InvalidOperationException("Second Configured Logic revision was not created correctly.");
}

await configuredLogicService.ValidateRevisionAsync(created.Id, revision2.Id);
await configuredLogicService.ActivateRevisionAsync(created.Id, revision2.Id);

var roundTrip = await configuredLogicService.GetRequiredAsync(created.Id);
var firstRoundTrip = roundTrip.Revisions.Single(item => item.Id == revision1.Id);
var secondRoundTrip = roundTrip.Revisions.Single(item => item.Id == revision2.Id);

if (roundTrip.ActiveRevisionId != revision2.Id ||
    firstRoundTrip.Status != ConfiguredLogicRevisionStatus.Superseded ||
    secondRoundTrip.Status != ConfiguredLogicRevisionStatus.Active ||
    secondRoundTrip.ModuleVersion != "1.1.0" ||
    secondRoundTrip.DataBindings.Single().ProviderId != "provider-simulator" ||
    secondRoundTrip.Schedule?.CadenceSeconds != 120 ||
    roundTrip.Revisions.Count != 2)
{
    throw new InvalidOperationException(
        "Configured Logic revision activation did not preserve immutable revision history.");
}

var manifestV12 = manifest.Replace("\"version\": \"1.0.0\"", "\"version\": \"1.2.0\"");

await moduleCatalogService.RegisterAsync(
    new RegisterLogicModuleCommand(
        manifestV12,
        "3333333333333333333333333333333333333333333333333333333333333333",
        LogicModuleTrustStatus.Untrusted));

var untrustedRevision = await configuredLogicService.CreateRevisionAsync(
    created.Id,
    new CreateConfiguredLogicRevisionCommand(
        manifestV12,
        """{"targetFillage":79}""",
        [
            new ConfiguredLogicAssetBindingCommand(
                "well",
                well.Id,
                """{"targetFillage":83}""")
        ],
        [
            new ConfiguredLogicDataBindingCommand(
                "pump-fillage",
                well.Id,
                "provider-simulator",
                "well-cl-101",
                """{"source":"PumpFillage"}""")
        ],
        new ConfiguredLogicScheduleCommand(
            true,
            180,
            DateTimeOffset.UtcNow,
            "UTC")));

try
{
    await configuredLogicService.ValidateRevisionAsync(
        created.Id,
        untrustedRevision.Id);

    throw new InvalidOperationException(
        "Untrusted Logic Module revision was allowed to validate.");
}
catch (WellSiteAutoPilotException exception) when (
    exception.Code == "CONFIGURED_LOGIC_MODULE_NOT_TRUSTED")
{
}

// Reproduce races with separate EF contexts, never shared tracked entities.
var raceCommand = new CreateConfiguredLogicRevisionCommand(manifest, "{}",
    [new ConfiguredLogicAssetBindingCommand("well", well.Id, "{}")],
    [new ConfiguredLogicDataBindingCommand("pump-fillage", well.Id,
        "provider-simulator", "well-cl-101", "{}")], null);
var candidateA = await configuredLogicService.CreateRevisionAsync(created.Id, raceCommand);
var candidateB = await configuredLogicService.CreateRevisionAsync(created.Id, raceCommand);
await configuredLogicService.ValidateRevisionAsync(created.Id, candidateA.Id);
await configuredLogicService.ValidateRevisionAsync(created.Id, candidateB.Id);
var beforeRace = await configuredLogicService.GetRequiredAsync(created.Id);
var startRace = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
async Task<bool> CompeteActivation(Guid revisionId)
{
    await using var context = new WellSiteAutoPilotDbContext(options);
    await startRace.Task;
    try
    {
        await new ConfiguredLogicRepository(context, readRules: FixedReadRuleSource.Shipped).ActivateRevisionAsync(created.Id,
            revisionId, DateTimeOffset.UtcNow, beforeRace.ActiveRevisionId);
        return true;
    }
    catch (WellSiteAutoPilotException e) when (e.Code == "CONFIGURED_LOGIC_REVISION_CONFLICT")
    { return false; }
}
var competitors = new[] { CompeteActivation(candidateA.Id), CompeteActivation(candidateB.Id) };
startRace.SetResult();
var winners = await Task.WhenAll(competitors);
if (winners.Count(x => x) != 1) throw new InvalidOperationException("Concurrent activation must have exactly one winner.");
var afterRace = await configuredLogicService.GetRequiredAsync(created.Id);
if (afterRace.Revisions.Count(r => r.Status == ConfiguredLogicRevisionStatus.Active) != 1 ||
    afterRace.Revisions.Single(r => r.Status == ConfiguredLogicRevisionStatus.Active).Id != afterRace.ActiveRevisionId)
    throw new InvalidOperationException("Activation must atomically supersede and update the pointer.");
var activeRaceId = afterRace.ActiveRevisionId!.Value;
try
{
    // Stale service validation must not turn a now Active row back to Validated.
    await configuredLogicRepository.SetRevisionValidatedAsync(created.Id, activeRaceId, DateTimeOffset.UtcNow);
    throw new InvalidOperationException("Stale validation overwrote activation.");
}
catch (WellSiteAutoPilotException e) when (e.Code == "CONFIGURED_LOGIC_REVISION_CONFLICT") { }
var loser = candidateA.Id == activeRaceId ? candidateB : candidateA;
try
{
    await configuredLogicService.ActivateRevisionAsync(created.Id, loser.Id,
        expectedActivationToken: beforeRace.ActiveRevisionId?.ToString("D") ?? "none");
    throw new InvalidOperationException("Stale operator activation was accepted.");
}
catch (WellSiteAutoPilotException e) when (e.Code == "CONFIGURED_LOGIC_REVISION_CONFLICT") { }

// Both writers have the same stale next revision number; one commits and
// the other gets a domain 409 instead of an unhandled PostgreSQL 23505.
var nextNumber = afterRace.Revisions.Max(r => r.RevisionNumber) + 1;
var simultaneous = candidateA with { Id = Guid.NewGuid(), RevisionNumber = nextNumber,
    Status = ConfiguredLogicRevisionStatus.Draft, ValidatedAtUtc = null };
var startCreate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
async Task<bool> CompeteCreate()
{
    await using var context = new WellSiteAutoPilotDbContext(options);
    await startCreate.Task;
    try { await new ConfiguredLogicRepository(context, readRules: FixedReadRuleSource.Shipped).AddRevisionAsync(simultaneous with { Id = Guid.NewGuid() }); return true; }
    catch (WellSiteAutoPilotException e) when (e.Code == "CONFIGURED_LOGIC_REVISION_CONFLICT") { return false; }
}
var creators = new[] { CompeteCreate(), CompeteCreate() };
startCreate.SetResult();
if ((await Task.WhenAll(creators)).Count(x => x) != 1)
    throw new InvalidOperationException("Concurrent stale revision numbers must conflict safely.");
foreach (var invalidJson in new[] { "[]", "null", "1", "{\"x\":1,\"x\":2}", "{\"x\":{\"y\":1,\"y\":2}}" })
{
    try
    {
        await configuredLogicService.CreateRevisionAsync(created.Id, raceCommand with { ParametersJson = invalidJson });
        throw new InvalidOperationException("Invalid parameter object accepted.");
    }
    catch (WellSiteAutoPilotException e) when (e.Kind == FailureKind.Validation) { }
}
var inactiveCandidate = await configuredLogicService.CreateRevisionAsync(created.Id, raceCommand);
await configuredLogicService.ValidateRevisionAsync(created.Id, inactiveCandidate.Id);
await dbContext.Assets.Where(a => a.Id == well.Id)
    .ExecuteUpdateAsync(set => set.SetProperty(a => a.IsActive, false));
try
{
    await configuredLogicService.ActivateRevisionAsync(created.Id, inactiveCandidate.Id);
    throw new InvalidOperationException("Activation accepted an Asset retired after validation.");
}
catch (WellSiteAutoPilotException e) when (e.Code == "CONFIGURED_LOGIC_ASSET_NOT_FOUND") { }
await dbContext.Assets.Where(a => a.Id == well.Id)
    .ExecuteUpdateAsync(set => set.SetProperty(a => a.IsActive, true));
if ((await configuredLogicService.GetRequiredAsync(created.Id)).ActiveRevisionId != activeRaceId)
    throw new InvalidOperationException("Rejected activation changed the current revision.");
var activationAudits = await dbContext.AuditEvents.AsNoTracking()
    .Where(a => a.TargetId == created.Id.ToString() && a.Action == "CONFIGURED_LOGIC_REVISION_ACTIVATED")
    .CountAsync();
if (activationAudits != 3) throw new InvalidOperationException("Activation audit must commit once per successful transition only.");

// Live schedule state: changes are versioned against the active revision and serialised with activation.
var scheduleRepository = new ConfiguredLogicScheduleRepository(dbContext);
var scheduleRevisionId = (await configuredLogicService.GetRequiredAsync(created.Id)).ActiveRevisionId
    ?? throw new InvalidOperationException("Expected an active revision for the schedule state checks.");
var scheduleNow = DateTimeOffset.UtcNow;
ConfiguredLogicScheduleChangeRequest ScheduleRequest(
    ConfiguredLogicScheduleChangeKind kind, int expectedVersion, bool enabled, int cadenceSeconds, Guid? revisionId = null) =>
    new(created.Id, revisionId ?? scheduleRevisionId, expectedVersion, kind,
        new ConfiguredLogicSchedule(enabled, cadenceSeconds, scheduleNow.AddSeconds(cadenceSeconds), "UTC"),
        "schedule-test", scheduleNow, "persistence check");

if (await scheduleRepository.GetAsync(created.Id) is not null ||
    (await scheduleRepository.ListAsync([created.Id])).Count != 0)
    throw new InvalidOperationException("A logic that follows its revision must have no live schedule state.");

var paused = await scheduleRepository.ApplyAsync(
    ScheduleRequest(ConfiguredLogicScheduleChangeKind.Paused, 0, false, 60));
if (paused.Version != 1 || paused.Schedule.Enabled || paused.BasedOnRevisionId != scheduleRevisionId ||
    (await scheduleRepository.GetAsync(created.Id))?.Version != 1)
    throw new InvalidOperationException("Pausing did not persist version 1 of the live schedule.");

foreach (var staleRequest in new[]
{
    ScheduleRequest(ConfiguredLogicScheduleChangeKind.Resumed, 0, true, 60),
    ScheduleRequest(ConfiguredLogicScheduleChangeKind.Resumed, 1, true, 60, Guid.NewGuid())
})
{
    try
    {
        await scheduleRepository.ApplyAsync(staleRequest);
        throw new InvalidOperationException("A stale schedule change was accepted.");
    }
    catch (WellSiteAutoPilotException e) when (e.Code == "SCHEDULE_CHANGED" && e.Kind == FailureKind.Conflict) { }
}

foreach (var invalidRequest in new[]
{
    ScheduleRequest(ConfiguredLogicScheduleChangeKind.Reset, 1, true, 60),
    ScheduleRequest(ConfiguredLogicScheduleChangeKind.FrequencyChanged, 1, true, 0)
})
{
    try
    {
        await scheduleRepository.ApplyAsync(invalidRequest);
        throw new InvalidOperationException("An invalid schedule change was accepted.");
    }
    catch (WellSiteAutoPilotException e) when (e.Code == "SCHEDULE_CHANGE_INVALID" && e.Kind == FailureKind.Validation) { }
}

var resumed = await scheduleRepository.ApplyAsync(
    ScheduleRequest(ConfiguredLogicScheduleChangeKind.Resumed, 1, true, 120));
var scheduleChanges = await scheduleRepository.ListChangesAsync(created.Id, 10);
if (resumed.Version != 2 || !resumed.Schedule.Enabled || resumed.Schedule.CadenceSeconds != 120 ||
    scheduleChanges.Count != 2 ||
    scheduleChanges[0].Kind != ConfiguredLogicScheduleChangeKind.Resumed ||
    scheduleChanges[1].Kind != ConfiguredLogicScheduleChangeKind.Paused ||
    (await scheduleRepository.ListAsync([created.Id])).Count != 1)
    throw new InvalidOperationException("Resuming did not append to the schedule history in order.");

// Two writers that reviewed the same version: exactly one wins.
var scheduleRace = await Task.WhenAll(new List<int> { 180, 240 }.Select(async cadence =>
{
    await using var raceContext = new WellSiteAutoPilotDbContext(options);
    try
    {
        await new ConfiguredLogicScheduleRepository(raceContext).ApplyAsync(
            ScheduleRequest(ConfiguredLogicScheduleChangeKind.FrequencyChanged, 2, true, cadence));
        return true;
    }
    catch (WellSiteAutoPilotException e) when (e.Code == "SCHEDULE_CHANGED") { return false; }
}));
if (scheduleRace.Count(won => won) != 1 || (await scheduleRepository.GetAsync(created.Id))?.Version != 3)
    throw new InvalidOperationException("Concurrent schedule changes must produce exactly one new version.");

// Activating another revision discards live schedule state and records the reset in the history.
var resetCandidate = await configuredLogicService.CreateRevisionAsync(created.Id,
    raceCommand with { Schedule = new ConfiguredLogicScheduleCommand(true, 120, DateTimeOffset.UtcNow, "UTC") });
await configuredLogicService.ValidateRevisionAsync(created.Id, resetCandidate.Id);
await configuredLogicService.ActivateRevisionAsync(created.Id, resetCandidate.Id);
var resetHistory = await scheduleRepository.ListChangesAsync(created.Id, 10);
if (await scheduleRepository.GetAsync(created.Id) is not null ||
    resetHistory.Count != 4 ||
    resetHistory[0].Kind != ConfiguredLogicScheduleChangeKind.Reset ||
    resetHistory[0].Version != 0 ||
    resetHistory[0].BasedOnRevisionId != resetCandidate.Id)
    throw new InvalidOperationException("Activation must discard live schedule state and record a reset.");

// P217: activating a second Recommendation/Autonomous configuration for the same
// module+asset combination must be blocked; Shadow configurations are never blocked.
ConfiguredLogicRevision RequireRevision(ConfiguredLogicDefinition definition) => definition.Revisions.Single();

async Task<ConfiguredLogicDefinition> CreateAndActivateAsync(string name, ExecutionMode mode)
{
    var definition = await configuredLogicService.CreateAsync(
        new CreateConfiguredLogicCommand(
            name,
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
                    "provider-simulator",
                    "well-cl-101",
                    """{"source":"PumpFillage"}""")
            ],
            null,
            Mode: mode));
    var revision = RequireRevision(definition);
    await configuredLogicService.ValidateRevisionAsync(definition.Id, revision.Id);
    await configuredLogicService.ActivateRevisionAsync(definition.Id, revision.Id);
    return definition;
}

// The well's currently active configuration ("created") is Shadow, so it does not
// block the first Recommendation configuration on the same module+asset.
var firstRecommendation = await CreateAndActivateAsync(
    "Pump Fillage Recommendation A", ExecutionMode.Recommendation);

var secondRecommendationDefinition = await configuredLogicService.CreateAsync(
    new CreateConfiguredLogicCommand(
        "Pump Fillage Recommendation B",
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
                "provider-simulator",
                "well-cl-101",
                """{"source":"PumpFillage"}""")
        ],
        null,
        Mode: ExecutionMode.Recommendation));
var secondRecommendationRevision = RequireRevision(secondRecommendationDefinition);
await configuredLogicService.ValidateRevisionAsync(
    secondRecommendationDefinition.Id, secondRecommendationRevision.Id);
try
{
    await configuredLogicService.ActivateRevisionAsync(
        secondRecommendationDefinition.Id, secondRecommendationRevision.Id);
    throw new InvalidOperationException(
        "A second Recommendation configuration for the same module and asset was allowed to activate.");
}
catch (WellSiteAutoPilotException e) when (e.Code == "CONFIGURED_LOGIC_ASSET_OVERLAP" && e.Kind == FailureKind.Conflict)
{
}

// Shadow is always allowed to overlap, regardless of what else is active for the asset.
var shadowOverlap = await CreateAndActivateAsync(
    "Pump Fillage Shadow Overlap", ExecutionMode.Shadow);
if ((await configuredLogicService.GetRequiredAsync(shadowOverlap.Id)).ActiveRevisionId is null)
    throw new InvalidOperationException("Shadow configuration did not activate despite an existing Recommendation overlap.");

// Confirm the blocked configuration remains in Validated, not Active.
if ((await configuredLogicService.GetRequiredAsync(secondRecommendationDefinition.Id)).ActiveRevisionId is not null)
    throw new InvalidOperationException("Blocked Recommendation configuration must not have an active revision.");

Console.WriteLine(
    "Configured Logic persistence, module readiness, trust gating, activation, and revision-history checks passed.");
return 0;
