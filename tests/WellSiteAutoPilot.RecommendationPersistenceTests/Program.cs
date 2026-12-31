using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using WellSiteAutoPilot.Application.Assets;
using WellSiteAutoPilot.Application.ConfiguredLogic;
using WellSiteAutoPilot.Application.Executions;
using WellSiteAutoPilot.Application.Logic;
using WellSiteAutoPilot.Application.Recommendations;
using WellSiteAutoPilot.Domain.Executions;
using WellSiteAutoPilot.Domain.Logic;
using WellSiteAutoPilot.Domain.Recommendations;
using WellSiteAutoPilot.ModuleSdk;
using WellSiteAutoPilot.Persistence;
using WellSiteAutoPilot.Persistence.Assets;
using WellSiteAutoPilot.Persistence.ConfiguredLogic;
using WellSiteAutoPilot.Persistence.Executions;
using WellSiteAutoPilot.Persistence.Logic;
using WellSiteAutoPilot.Persistence.Recommendations;
using WellSiteAutoPilot.Tests.Shared;

var connectionString = Environment.GetEnvironmentVariable("WSA_DATABASE_CONNECTION_STRING");
if (string.IsNullOrWhiteSpace(connectionString))
{
    throw new InvalidOperationException("WSA_DATABASE_CONNECTION_STRING is required.");
}

var options = new DbContextOptionsBuilder<WellSiteAutoPilotDbContext>()
    .UseNpgsql(connectionString)
    .Options;

await using var dbContext = new WellSiteAutoPilotDbContext(options);
var clock = new FixedTimeProvider(
    new DateTimeOffset(2026, 10, 8, 6, 0, 0, TimeSpan.Zero));

var assetRepository = new AssetRepository(dbContext);
var configuredLogicRepository = new ConfiguredLogicRepository(dbContext, readRules: FixedReadRuleSource.Shipped);
var executionRepository = new ExecutionRepository(dbContext, readRules: FixedReadRuleSource.Shipped);
var moduleRepository = new LogicModuleCatalogRepository(dbContext);
var recommendationRepository = new RecommendationRepository(dbContext);

var assetService = new AssetService(assetRepository, clock);
var moduleCatalog = new LogicModuleCatalogService(moduleRepository, clock);
var configuredLogicService = new ConfiguredLogicService(
    configuredLogicRepository,
    assetRepository,
    moduleRepository,
    clock);
var decisionService = new RecommendationDecisionService(recommendationRepository, clock);
var materializer = new RecommendationMaterializer(
    executionRepository,
    recommendationRepository,
    configuredLogicRepository,
    clock);

var wellType = await assetService.CreateAssetTypeAsync(
    new CreateAssetTypeCommand(
        $"recommendation-well-{Guid.NewGuid():N}",
        "Recommendation Well",
        """{"type":"object"}"""));

var well = await assetService.CreateAssetAsync(
    new CreateAssetCommand(
        wellType.Id,
        "Recommendation Well 101",
        null,
        """{"field":"recommendation"}"""));

var manifest = $$"""
{
  "manifestVersion": 1,
  "moduleId": "weatherford.recommendation-test",
  "version": "1.0.0",
  "displayName": "Recommendation Test",
  "publisher": "Weatherford",
  "runtime": "DotNet",
  "executionProfile": "ScheduledOneShot",
  "entryPoint": "Weatherford.RecommendationTest.EntryPoint",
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
  "commandRequirements": [
    {
      "id": "set-speed",
      "assetRole": "well",
      "command": "SetSpeed",
      "quantity": "PumpingSpeed",
      "canonicalUnit": "spm"
    }
  ]
}
""";

await moduleCatalog.RegisterAsync(
    new RegisterLogicModuleCommand(
        manifest,
        new string('b', 64),
        LogicModuleTrustStatus.TrustedPublisher));

var configuredLogic = await configuredLogicService.CreateAsync(
    new CreateConfiguredLogicCommand(
        "Recommendation Pump Controller",
        manifest,
        """{"targetFillage":75}""",
        [
            new ConfiguredLogicAssetBindingCommand(
                "well",
                well.Id,
                "{}")
        ],
        [
            new ConfiguredLogicDataBindingCommand(
                "pump-fillage",
                well.Id,
                "simulator",
                "WELL-101",
                "{}")
        ],
        null));

var revision = configuredLogic.Revisions.Single();
await configuredLogicService.ValidateRevisionAsync(
    configuredLogic.Id,
    revision.Id);
await configuredLogicService.ActivateRevisionAsync(
    configuredLogic.Id,
    revision.Id);

var command = new ConfiguredShadowExecutionCommand(
    configuredLogic.Id,
    revision.Id,
    revision.ModuleId,
    revision.ModuleVersion,
    revision.ParametersJson,
    [
        new ConfiguredExecutionAssetCommand(
            "well",
            well.Id,
            "{}")
    ],
    [
        new ConfiguredExecutionInputCommand(
            "pump-fillage",
            well.Id,
            "simulator",
            "WELL-101",
            "PumpFillage",
            "Current",
            "%",
            60,
            false,
            "{}")
    ],
    ExecutionTriggerKind.Manual,
    null);

var recommendationExecution = new ExecutionRecord(
    Guid.NewGuid(),
    configuredLogic.Id,
    revision.ModuleId,
    revision.ModuleVersion,
    revision.Id,
    null,
    null,
    null,
    ExecutionMode.Recommendation,
    ExecutionStatus.Requested,
    "ci-recommendation-materialization",
    clock.GetUtcNow(),
    2,
    ExecutionTriggerKind.Manual);

await executionRepository.AddConfiguredRequestedAsync(
    recommendationExecution,
    command);

var result = new LogicModuleExecutionResult(
    "RECOMMENDATION_TEST_COMPLETED",
    [],
    // Advisory drafts are materialized in Recommendation mode (see ExecutionModeSafetyTests); this fixture
    // isolates the control-intent path so its counts stay exact.
    [],
    [
        new ControlIntentDraft(
            "SET_PUMPING_SPEED",
            well.Id,
            "SetSpeed",
            "PumpingSpeed",
            9.5m,
            "spm",
            "OPTIMIZED_SPEED")
    ],
    new Dictionary<string, string>());

var serializerOptions = JsonSerializerOptions.Web;
var outputJson = JsonSerializer.Serialize(result, serializerOptions);

await executionRepository.ApplyCompletedAsync(
    Guid.NewGuid(),
    "recommendation-test-result",
    recommendationExecution.Id,
    clock.GetUtcNow(),
    clock.GetUtcNow().AddSeconds(1),
    result.OutcomeCode,
    outputJson);

var created = await materializer.MaterializeAsync(
    recommendationExecution.Id,
    outputJson);

if (created != 1)
{
    throw new InvalidOperationException(
        "Recommendation materializer did not create exactly one governed control recommendation.");
}

var recommendations = await recommendationRepository.ListByExecutionAsync(
    recommendationExecution.Id);
var recommendation = recommendations.Single();

if (recommendation.Status != RecommendationStatus.Created ||
    recommendation.AssetId != well.Id ||
    recommendation.Code != "SET_PUMPING_SPEED" ||
    recommendation.Command != "SetSpeed" ||
    recommendation.Quantity != "PumpingSpeed" ||
    recommendation.SuggestedValue != 9.5m ||
    recommendation.Unit != "spm" ||
    recommendation.ReasonCode != "OPTIMIZED_SPEED" ||
    recommendation.ExpiresAtUtc is not null ||
    recommendation.ConfiguredLogicId != configuredLogic.Id ||
    recommendation.ConfigurationRevisionId != revision.Id)
{
    throw new InvalidOperationException(
        "Governed Recommendation did not preserve the expected immutable source snapshot.");
}

var duplicateCreated = await materializer.MaterializeAsync(
    recommendationExecution.Id,
    outputJson);

if (duplicateCreated != 0 ||
    (await recommendationRepository.ListByExecutionAsync(
        recommendationExecution.Id)).Count != 1)
{
    throw new InvalidOperationException(
        "Recommendation materialization was not idempotent.");
}

// Operators must still be able to reject stale or inactive suggestions.
var rejectable = recommendation with
{
    Id = Guid.NewGuid(),
    IntentIndex = recommendation.IntentIndex + 1
};
await recommendationRepository.AddMissingAsync([rejectable]);
await dbContext.Assets
    .Where(item => item.Id == well.Id)
    .ExecuteUpdateAsync(setters => setters
        .SetProperty(item => item.IsActive, false));

if (!await recommendationRepository.TryDecideAsync(
        rejectable.Id,
        RecommendationStatus.Rejected,
        "reviewer",
        "Asset deactivated",
        clock.GetUtcNow()))
{
    throw new InvalidOperationException("Inactive asset prevented safe rejection.");
}

var rejectionAudit = await dbContext.AuditEvents.AsNoTracking()
    .Where(item => item.TargetType == "recommendation" &&
        item.TargetId == rejectable.Id.ToString() &&
        item.Action == "recommendation.rejected")
    .ToArrayAsync();
if (rejectionAudit.Length != 1 ||
    rejectionAudit[0].AssetId != well.Id ||
    rejectionAudit[0].ActorIdentity != "reviewer")
{
    throw new InvalidOperationException("Recommendation rejection audit was not persisted exactly once.");
}

await dbContext.Assets
    .Where(item => item.Id == well.Id)
    .ExecuteUpdateAsync(setters => setters
        .SetProperty(item => item.IsActive, true));

await dbContext.Recommendations
    .Where(item => item.Id == rejectable.Id)
    .ExecuteDeleteAsync();

// A recommendation must not be approved after its source revision is superseded.
await dbContext.ConfiguredLogicDefinitions
    .Where(item => item.Id == configuredLogic.Id)
    .ExecuteUpdateAsync(setters => setters
        .SetProperty(item => item.ActiveRevisionId, (Guid?)null));

if (await recommendationRepository.TryDecideAsync(
        recommendation.Id,
        RecommendationStatus.Approved,
        "reviewer",
        "Stale revision",
        clock.GetUtcNow()))
{
    throw new InvalidOperationException("Superseded revision allowed approval.");
}

if ((await recommendationRepository.GetAsync(recommendation.Id))?.Status != RecommendationStatus.Created ||
    await dbContext.AuditEvents.CountAsync(item => item.TargetType == "recommendation" &&
        item.TargetId == recommendation.Id.ToString()) != 0)
{
    throw new InvalidOperationException("Superseded revision approval attempt changed state or audit.");
}

await dbContext.ConfiguredLogicDefinitions
    .Where(item => item.Id == configuredLogic.Id)
    .ExecuteUpdateAsync(setters => setters
        .SetProperty(item => item.ActiveRevisionId, revision.Id));

// An inactive asset must not receive a new approval.
await dbContext.Assets
    .Where(item => item.Id == well.Id)
    .ExecuteUpdateAsync(setters => setters
        .SetProperty(item => item.IsActive, false));

if (await recommendationRepository.TryDecideAsync(
        recommendation.Id,
        RecommendationStatus.Approved,
        "reviewer",
        "Inactive asset",
        clock.GetUtcNow()))
{
    throw new InvalidOperationException("Inactive asset allowed approval.");
}

if ((await recommendationRepository.GetAsync(recommendation.Id))?.Status != RecommendationStatus.Created ||
    await dbContext.AuditEvents.CountAsync(item => item.TargetType == "recommendation" &&
        item.TargetId == recommendation.Id.ToString()) != 0)
{
    throw new InvalidOperationException("Inactive asset approval attempt changed state or audit.");
}

await dbContext.Assets
    .Where(item => item.Id == well.Id)
    .ExecuteUpdateAsync(setters => setters
        .SetProperty(item => item.IsActive, true));

// Decisions must be based on a completed Recommendation-mode execution.
await dbContext.Executions
    .Where(item => item.Id == recommendationExecution.Id)
    .ExecuteUpdateAsync(setters => setters
        .SetProperty(item => item.Status, nameof(ExecutionStatus.Failed)));

if (await recommendationRepository.TryDecideAsync(
        recommendation.Id,
        RecommendationStatus.Approved,
        "reviewer",
        "Failed execution",
        clock.GetUtcNow()))
{
    throw new InvalidOperationException("Failed execution allowed recommendation approval.");
}

if ((await recommendationRepository.GetAsync(recommendation.Id))?.Status != RecommendationStatus.Created ||
    await dbContext.AuditEvents.CountAsync(item => item.TargetType == "recommendation" &&
        item.TargetId == recommendation.Id.ToString()) != 0)
{
    throw new InvalidOperationException("Failed execution approval attempt changed state or audit.");
}

await dbContext.Executions
    .Where(item => item.Id == recommendationExecution.Id)
    .ExecuteUpdateAsync(setters => setters
        .SetProperty(item => item.Status, nameof(ExecutionStatus.Completed)));

// A decision must be blocked when the caller's authorized asset set excludes the target.
try
{
    await decisionService.DecideAsync(
        recommendation.Id,
        RecommendationStatus.Approved,
        "out-of-scope-reviewer",
        "Should not be authorized",
        [Guid.NewGuid()]);
    throw new InvalidOperationException("Out-of-scope recommendation was approved.");
}
catch (WellSiteAutoPilot.Failures.WellSiteAutoPilotException exception)
    when (exception.Code == "RECOMMENDATION_ASSET_SCOPE_FORBIDDEN")
{
}

// Invalid scope must not modify the recommendation or emit an audit event.
var beforeUnauthorizedAuditCount = await dbContext.AuditEvents
    .CountAsync(item => item.TargetType == "recommendation" &&
        item.TargetId == recommendation.Id.ToString());
if (beforeUnauthorizedAuditCount != 0 ||
    (await recommendationRepository.GetAsync(recommendation.Id))?.Status != RecommendationStatus.Created)
{
    throw new InvalidOperationException("Unauthorized decision modified state or wrote audit.");
}

// Asset-scope restrictions apply equally to rejection: a caller cannot bypass
// authorization by choosing the safer-looking decision type.
try
{
    await decisionService.DecideAsync(
        recommendation.Id,
        RecommendationStatus.Rejected,
        "out-of-scope-reviewer",
        "Unauthorized rejection",
        [Guid.NewGuid()]);
    throw new InvalidOperationException("Out-of-scope recommendation was rejected.");
}
catch (WellSiteAutoPilot.Failures.WellSiteAutoPilotException exception)
    when (exception.Code == "RECOMMENDATION_ASSET_SCOPE_FORBIDDEN")
{
}

// An unsupported transition must fail validation before touching persistence.
try
{
    await decisionService.DecideAsync(
        recommendation.Id,
        RecommendationStatus.Pending,
        "reviewer",
        "Unsupported decision",
        [well.Id]);
    throw new InvalidOperationException("Unsupported decision was accepted.");
}
catch (WellSiteAutoPilot.Failures.WellSiteAutoPilotException exception)
    when (exception.Code == "RECOMMENDATION_DECISION_INVALID")
{
}

if ((await recommendationRepository.GetAsync(recommendation.Id))?.Status != RecommendationStatus.Created ||
    await dbContext.AuditEvents.CountAsync(item => item.TargetType == "recommendation" &&
        item.TargetId == recommendation.Id.ToString()) != 0)
{
    throw new InvalidOperationException(
        "Unauthorized rejection or invalid decision changed state or emitted audit.");
}

// Invalid decision metadata must be rejected before any persistence transition.
foreach (var invalidActor in new[] { " ", new string('a', 257), "reviewer\nother" })
{
    try
    {
        await decisionService.DecideAsync(
            recommendation.Id,
            RecommendationStatus.Approved,
            invalidActor,
            null,
            [well.Id]);
        throw new InvalidOperationException("Invalid decision actor was accepted.");
    }
    catch (WellSiteAutoPilot.Failures.WellSiteAutoPilotException exception)
        when (exception.Code is "RECOMMENDATION_DECISION_INVALID" or "RECOMMENDATION_DECISION_METADATA_INVALID")
    {
    }

    if ((await recommendationRepository.GetAsync(recommendation.Id))?.Status != RecommendationStatus.Created ||
        await dbContext.AuditEvents.CountAsync(item => item.TargetType == "recommendation" &&
            item.TargetId == recommendation.Id.ToString()) != 0)
    {
        throw new InvalidOperationException("Invalid decision actor changed state or emitted an audit event.");
    }
}

// Invalid decision reasons must not persist a decision or an audit event.
foreach (var invalidReason in new[] { new string('x', 1025), "reason\nwith newline" })
{
    try
    {
        await decisionService.DecideAsync(
            recommendation.Id,
            RecommendationStatus.Approved,
            "reviewer",
            invalidReason,
            [well.Id]);
        throw new InvalidOperationException("Invalid decision reason was accepted.");
    }
    catch (WellSiteAutoPilot.Failures.WellSiteAutoPilotException exception)
        when (exception.Code == "RECOMMENDATION_DECISION_METADATA_INVALID")
    {
    }

    if ((await recommendationRepository.GetAsync(recommendation.Id))?.Status != RecommendationStatus.Created ||
        await dbContext.AuditEvents.CountAsync(item => item.TargetType == "recommendation" &&
            item.TargetId == recommendation.Id.ToString()) != 0)
    {
        throw new InvalidOperationException("Invalid reason modified state or audit.");
    }
}

// An explicitly empty authorized asset set must not grant access to the recommendation.
try
{
    await decisionService.DecideAsync(
        recommendation.Id,
        RecommendationStatus.Approved,
        "unscoped-reviewer",
        "No authorized assets",
        []);
    throw new InvalidOperationException("Empty authorized asset scope allowed approval.");
}
catch (WellSiteAutoPilot.Failures.WellSiteAutoPilotException exception)
    when (exception.Code == "RECOMMENDATION_ASSET_SCOPE_FORBIDDEN")
{
}

if ((await recommendationRepository.GetAsync(recommendation.Id))?.Status != RecommendationStatus.Created ||
    await dbContext.AuditEvents.CountAsync(item => item.TargetType == "recommendation" &&
        item.TargetId == recommendation.Id.ToString()) != 0)
{
    throw new InvalidOperationException("Empty asset scope changed recommendation state or emitted an audit event.");
}

// Approval is a compare-and-set transition; repeated or competing decisions must fail.
var decidedAt = clock.GetUtcNow().AddMinutes(2);
var approvedDecision = await decisionService.DecideAsync(
    recommendation.Id,
    RecommendationStatus.Approved,
    "  FIELD\\reviewer  ",
    "Validated against operational conditions",
    [well.Id]);

if (await recommendationRepository.TryDecideAsync(
        recommendation.Id,
        RecommendationStatus.Rejected,
        "FIELD\\other-reviewer",
        "Conflicting decision",
        decidedAt.AddSeconds(1)))
{
    throw new InvalidOperationException("A second decision overwrote approval.");
}

var approvalAudit = await dbContext.AuditEvents.AsNoTracking()
    .Where(item => item.TargetType == "recommendation" &&
        item.TargetId == recommendation.Id.ToString() &&
        item.Action == "recommendation.approved")
    .ToArrayAsync();
if (approvalAudit.Length != 1 ||
    approvalAudit[0].AssetId != well.Id ||
    approvalAudit[0].ActorIdentity != "FIELD\\reviewer")
{
    throw new InvalidOperationException("Recommendation approval audit was not persisted exactly once.");
}

var decisionAuditCount = await dbContext.AuditEvents.AsNoTracking()
    .CountAsync(item => item.TargetType == "recommendation" &&
        item.TargetId == recommendation.Id.ToString());
if (decisionAuditCount != 1)
{
    throw new InvalidOperationException("Competing decision created duplicate audit events.");
}

var approved = (await recommendationRepository.ListByExecutionAsync(
    recommendationExecution.Id)).Single();
if (approved.Status != RecommendationStatus.Approved ||
    approved.DecisionBy != "FIELD\\reviewer" ||
    approved.DecisionAtUtc != clock.GetUtcNow() ||
    approved.ControlActionId is not null)
{
    throw new InvalidOperationException(
        "Recommendation approval was not persisted or incorrectly created a control action.");
}

try
{
    await decisionService.DecideAsync(
        recommendation.Id,
        RecommendationStatus.Rejected,
        "second-reviewer",
        "Attempt to overwrite an approval",
        [well.Id]);
    throw new InvalidOperationException("Application service accepted a second decision.");
}
catch (WellSiteAutoPilot.Failures.WellSiteAutoPilotException exception)
    when (exception.Code == "RECOMMENDATION_NOT_DECIDABLE")
{
}

// Replaying the original execution output after an operator decision must be
// idempotent and must never reset the decision or duplicate its audit event.
var replayedAfterApproval = await materializer.MaterializeAsync(
    recommendationExecution.Id,
    outputJson);
var replayedRecommendation = await recommendationRepository.GetAsync(recommendation.Id);
var replayedAuditCount = await dbContext.AuditEvents.AsNoTracking()
    .CountAsync(item => item.TargetType == "recommendation" &&
        item.TargetId == recommendation.Id.ToString());
if (replayedAfterApproval != 0 ||
    replayedRecommendation is null ||
    replayedRecommendation.Status != RecommendationStatus.Approved ||
    replayedRecommendation.DecisionBy != "FIELD\\reviewer" ||
    replayedRecommendation.DecisionReason != "Validated against operational conditions" ||
    replayedRecommendation.DecisionAtUtc != clock.GetUtcNow() ||
    replayedRecommendation.ControlActionId is not null ||
    replayedAuditCount != 1 ||
    (await recommendationRepository.ListByExecutionAsync(recommendationExecution.Id)).Count != 1)
{
    throw new InvalidOperationException(
        "Replaying materialization changed an approved decision or duplicated its audit.");
}

// Expiration and invalid transitions are rejected without changing approved state.
if (await recommendationRepository.TryDecideAsync(
        recommendation.Id,
        RecommendationStatus.Rejected,
        "late-reviewer",
        "Late attempt",
        clock.GetUtcNow().AddDays(1)))
{
    throw new InvalidOperationException("A decided recommendation accepted a late rejection.");
}

try
{
    await recommendationRepository.TryDecideAsync(
        recommendation.Id,
        RecommendationStatus.Executed,
        "reviewer",
        null,
        clock.GetUtcNow());
    throw new InvalidOperationException("Unsupported decision state was accepted.");
}
catch (ArgumentOutOfRangeException)
{
}

// Failed follow-up decisions must preserve the original approval audit and all
// decision metadata, including after attempts with unsupported target states.
var stableApproval = await recommendationRepository.GetAsync(recommendation.Id);
var stableApprovalAudits = await dbContext.AuditEvents.AsNoTracking()
    .Where(item => item.TargetType == "recommendation" &&
        item.TargetId == recommendation.Id.ToString())
    .ToArrayAsync();
if (stableApproval is null ||
    stableApproval.Status != RecommendationStatus.Approved ||
    stableApproval.DecisionBy != "FIELD\\reviewer" ||
    stableApproval.DecisionReason != "Validated against operational conditions" ||
    stableApproval.DecisionAtUtc != clock.GetUtcNow() ||
    stableApproval.ControlActionId is not null ||
    stableApprovalAudits.Length != 1 ||
    stableApprovalAudits[0].Action != "recommendation.approved" ||
    stableApprovalAudits[0].ActorIdentity != "FIELD\\reviewer" ||
    stableApprovalAudits[0].AssetId != well.Id)
{
    throw new InvalidOperationException(
        "Failed follow-up decision changed the original approval or audit.");
}

// Competing decisions from separate database contexts must produce exactly one winner
// and exactly one durable audit event, regardless of which request wins.
var contested = recommendation with
{
    Id = Guid.NewGuid(),
    IntentIndex = recommendation.IntentIndex + 2,
    Status = RecommendationStatus.Created,
    DecisionBy = null,
    DecisionAtUtc = null,
    DecisionReason = null
};
await recommendationRepository.AddMissingAsync([contested]);

async Task<bool> CompeteAsync(RecommendationStatus status, string actor)
{
    await using var competingContext = new WellSiteAutoPilotDbContext(options);
    var competingRepository = new RecommendationRepository(competingContext);
    return await competingRepository.TryDecideAsync(
        contested.Id,
        status,
        actor,
        "Concurrent decision regression",
        clock.GetUtcNow());
}

var competingResults = await Task.WhenAll(
    CompeteAsync(RecommendationStatus.Approved, "concurrent-approver"),
    CompeteAsync(RecommendationStatus.Rejected, "concurrent-rejector"));

if (competingResults.Count(won => won) != 1)
{
    throw new InvalidOperationException(
        "Concurrent recommendation decisions did not produce exactly one winner.");
}

var contestedState = await recommendationRepository.GetAsync(contested.Id);
var contestedAudit = await dbContext.AuditEvents.AsNoTracking()
    .Where(item => item.TargetType == "recommendation" &&
        item.TargetId == contested.Id.ToString())
    .ToArrayAsync();

if (contestedState is null ||
    contestedAudit.Length != 1 ||
    contestedState.Status != (competingResults[0]
        ? RecommendationStatus.Approved
        : RecommendationStatus.Rejected) ||
    contestedState.DecisionBy != (competingResults[0]
        ? "concurrent-approver"
        : "concurrent-rejector") ||
    contestedAudit[0].ActorIdentity != contestedState.DecisionBy ||
    contestedAudit[0].Action != (competingResults[0]
        ? "recommendation.approved"
        : "recommendation.rejected") ||
    contestedState.ControlActionId is not null)
{
    throw new InvalidOperationException(
        "Concurrent decision state, audit, or control-action isolation diverged.");
}

// A rejected recommendation is terminal: subsequent approvals or rejections must not
// overwrite its decision metadata or produce additional audit events.
var terminalRejection = recommendation with
{
    Id = Guid.NewGuid(),
    IntentIndex = recommendation.IntentIndex + 3,
    Status = RecommendationStatus.Created,
    DecisionBy = null,
    DecisionAtUtc = null,
    DecisionReason = null
};
await recommendationRepository.AddMissingAsync([terminalRejection]);

if (!await recommendationRepository.TryDecideAsync(
        terminalRejection.Id,
        RecommendationStatus.Rejected,
        "first-rejector",
        "Rejected after review",
        clock.GetUtcNow()))
{
    throw new InvalidOperationException("Initial recommendation rejection failed.");
}

if (await recommendationRepository.TryDecideAsync(
        terminalRejection.Id,
        RecommendationStatus.Approved,
        "late-approver",
        "Attempt to override rejection",
        clock.GetUtcNow().AddMinutes(1)) ||
    await recommendationRepository.TryDecideAsync(
        terminalRejection.Id,
        RecommendationStatus.Rejected,
        "second-rejector",
        "Attempt to replace rejection",
        clock.GetUtcNow().AddMinutes(2)))
{
    throw new InvalidOperationException("Rejected recommendation accepted a subsequent decision.");
}

var rejectedState = await recommendationRepository.GetAsync(terminalRejection.Id);
var rejectedAudits = await dbContext.AuditEvents.AsNoTracking()
    .Where(item => item.TargetType == "recommendation" &&
        item.TargetId == terminalRejection.Id.ToString())
    .ToArrayAsync();
if (rejectedState is null ||
    rejectedState.Status != RecommendationStatus.Rejected ||
    rejectedState.DecisionBy != "first-rejector" ||
    rejectedState.DecisionReason != "Rejected after review" ||
    rejectedState.DecisionAtUtc != clock.GetUtcNow() ||
    rejectedState.ControlActionId is not null ||
    rejectedAudits.Length != 1 ||
    rejectedAudits[0].Action != "recommendation.rejected" ||
    rejectedAudits[0].ActorIdentity != "first-rejector")
{
    throw new InvalidOperationException("Rejected recommendation state or audit was overwritten.");
}

var shadowExecution = recommendationExecution with
{
    Id = Guid.NewGuid(),
    Mode = ExecutionMode.Shadow,
    CorrelationId = "ci-shadow-control-intent",
    RequestedAtUtc = clock.GetUtcNow().AddMinutes(1)
};

await executionRepository.AddConfiguredRequestedAsync(
    shadowExecution,
    command);

await executionRepository.ApplyCompletedAsync(
    Guid.NewGuid(),
    "recommendation-test-result",
    shadowExecution.Id,
    shadowExecution.RequestedAtUtc,
    shadowExecution.RequestedAtUtc.AddSeconds(1),
    result.OutcomeCode,
    outputJson);

var shadowCreated = await materializer.MaterializeAsync(
    shadowExecution.Id,
    outputJson);

if (shadowCreated != 0 ||
    (await recommendationRepository.ListByExecutionAsync(
        shadowExecution.Id)).Count != 0)
{
    throw new InvalidOperationException(
        "Shadow execution incorrectly materialized a governed Recommendation.");
}

var persistedEntity = await dbContext.Recommendations
    .AsNoTracking()
    .SingleAsync(item => item.Id == recommendation.Id);

if (string.IsNullOrWhiteSpace(persistedEntity.IntentJson) ||
    persistedEntity.DecisionAtUtc != clock.GetUtcNow() ||
    persistedEntity.DecisionBy != "FIELD\\reviewer" ||
    persistedEntity.ControlActionId is not null)
{
    throw new InvalidOperationException(
        "Approved recommendation lost its source snapshot, decision metadata, or control-action isolation.");
}

// A replay of the original execution after a rejection must preserve the terminal
// decision and its single audit event, without resurrecting a pending suggestion.
var rejectedReplay = recommendation with
{
    Id = Guid.NewGuid(),
    IntentIndex = recommendation.IntentIndex + 4,
    Status = RecommendationStatus.Created,
    DecisionBy = null,
    DecisionAtUtc = null,
    DecisionReason = null
};
await recommendationRepository.AddMissingAsync([rejectedReplay]);
if (!await recommendationRepository.TryDecideAsync(
        rejectedReplay.Id,
        RecommendationStatus.Rejected,
        "replay-rejector",
        "Unsafe operating conditions",
        clock.GetUtcNow()))
{
    throw new InvalidOperationException("Could not establish rejected replay fixture.");
}

var rejectedReplayCreated = await materializer.MaterializeAsync(
    recommendationExecution.Id,
    outputJson);
var rejectedReplayState = await recommendationRepository.GetAsync(rejectedReplay.Id);
var rejectedReplayAudits = await dbContext.AuditEvents.AsNoTracking()
    .Where(item => item.TargetType == "recommendation" &&
        item.TargetId == rejectedReplay.Id.ToString())
    .ToArrayAsync();
if (rejectedReplayCreated != 0 ||
    rejectedReplayState is null ||
    rejectedReplayState.Status != RecommendationStatus.Rejected ||
    rejectedReplayState.DecisionBy != "replay-rejector" ||
    rejectedReplayState.DecisionReason != "Unsafe operating conditions" ||
    rejectedReplayState.DecisionAtUtc != clock.GetUtcNow() ||
    rejectedReplayState.ControlActionId is not null ||
    rejectedReplayAudits.Length != 1 ||
    rejectedReplayAudits[0].Action != "recommendation.rejected" ||
    rejectedReplayAudits[0].ActorIdentity != "replay-rejector")
{
    throw new InvalidOperationException(
        "Execution replay changed a rejected recommendation or duplicated its audit.");
}

// Recommendation inbox reads must be asset-scoped before pagination, so
// a recent recommendation on a forbidden asset cannot crowd out visible work.
var otherWell = await assetService.CreateAssetAsync(
    new CreateAssetCommand(
        wellType.Id,
        "Different Scope Well",
        null,
        """{"field":"inbox-test"}"""));

var foreignInboxRecommendation = recommendation with
{
    Id = Guid.NewGuid(),
    IntentIndex = recommendation.IntentIndex + 9000,
    AssetId = otherWell.Id,
    Status = RecommendationStatus.Created,
    CreatedAtUtc = clock.GetUtcNow().AddDays(7),
    DecisionBy = null,
    DecisionAtUtc = null,
    DecisionReason = null,
    ControlActionId = null
};
await recommendationRepository.AddMissingAsync([foreignInboxRecommendation]);

var recommendationQuery = new RecommendationQueryService(recommendationRepository);

var globalLatest = await recommendationQuery.ListAsync(null, 1, null);
if (globalLatest.Single().Id != foreignInboxRecommendation.Id)
{
    throw new InvalidOperationException(
        "Unrestricted inbox did not return the newest recommendation first.");
}

var scopedLatest = await recommendationQuery.ListAsync(null, 1, [well.Id]);
if (scopedLatest.Count != 1 || scopedLatest.Single().AssetId != well.Id ||
    scopedLatest.Single().Id == foreignInboxRecommendation.Id)
{
    throw new InvalidOperationException(
        "Inbox did not enforce SQL-level asset scope before result limits.");
}

if ((await recommendationQuery.ListAsync(null, 100, [])).Count != 0)
{
    throw new InvalidOperationException("Empty authorized scope leaked recommendations.");
}

var scopedRejected = await recommendationQuery.ListAsync(
    nameof(RecommendationStatus.Rejected), 100, [well.Id]);
if (scopedRejected.Count == 0 ||
    scopedRejected.Any(item => item.AssetId != well.Id ||
        item.Status != RecommendationStatus.Rejected))
{
    throw new InvalidOperationException(
        "Recommendation inbox status filtering or asset scope was incorrect.");
}

var beforeInboxAuditCount = await dbContext.AuditEvents.AsNoTracking().CountAsync();
var authorizedDetail = await recommendationQuery.GetRequiredAsync(
    recommendation.Id, [well.Id]);
if (authorizedDetail.Id != recommendation.Id)
{
    throw new InvalidOperationException("In-scope recommendation detail was not found.");
}

try
{
    await recommendationQuery.GetRequiredAsync(
        foreignInboxRecommendation.Id, [well.Id]);
    throw new InvalidOperationException("Out-of-scope inbox detail was exposed.");
}
catch (WellSiteAutoPilot.Failures.WellSiteAutoPilotException exception)
    when (exception.Code == "RECOMMENDATION_NOT_FOUND")
{
}

foreach (var invalidStatus in new[] { "not-a-status", "999", " " })
{
    try
    {
        await recommendationQuery.ListAsync(invalidStatus, 50, [well.Id]);
        throw new InvalidOperationException("Invalid recommendation filter was accepted.");
    }
    catch (WellSiteAutoPilot.Failures.WellSiteAutoPilotException exception)
        when (exception.Code == "RECOMMENDATION_STATUS_INVALID")
    {
    }
}

foreach (var invalidLimit in new[] { -1, 0, 101 })
{
    try
    {
        await recommendationQuery.ListAsync(null, invalidLimit, [well.Id]);
        throw new InvalidOperationException("Invalid inbox page limit was accepted.");
    }
    catch (WellSiteAutoPilot.Failures.WellSiteAutoPilotException exception)
        when (exception.Code == "RECOMMENDATION_LIST_LIMIT_INVALID")
    {
    }
}

if (await dbContext.AuditEvents.AsNoTracking().CountAsync() != beforeInboxAuditCount ||
    (await recommendationRepository.GetAsync(foreignInboxRecommendation.Id))?.Status !=
        RecommendationStatus.Created)
{
    throw new InvalidOperationException(
        "Read-only recommendation inbox modified state or generated audit events.");
}

RecommendationRecord Approved(DateTimeOffset createdAtUtc) => recommendation with
{
    Status = RecommendationStatus.Approved,
    CreatedAtUtc = createdAtUtc,
    ExpiresAtUtc = null,
    DecisionBy = "FIELD\\reviewer",
    DecisionAtUtc = createdAtUtc,
    DecisionReason = null,
    ControlActionId = null
};

// Ready to execute (gap 70): the totals count it in SQL and the list marks it in C#, so both must give the same
// answer on every case, including the edges of the approval age the gate accepts.
var readinessNow = clock.GetUtcNow();
var approvalAge = TimeSpan.FromMinutes(30);
var readinessCases = new (string Name, bool Ready, RecommendationRecord Record)[]
{
    ("person approval", true, Approved(readinessNow.AddMinutes(-5))),
    ("expiry still ahead", true, Approved(readinessNow.AddMinutes(-5)) with { ExpiresAtUtc = readinessNow.AddMinutes(1) }),
    ("exactly as old as the gate accepts", true, Approved(readinessNow - approvalAge)),
    ("older than the gate accepts", false, Approved(readinessNow - approvalAge - TimeSpan.FromSeconds(1))),
    ("expired", false, Approved(readinessNow.AddMinutes(-5)) with { ExpiresAtUtc = readinessNow }),
    ("approved by the gate", false, Approved(readinessNow.AddMinutes(-5)) with { DecisionBy = "system:autonomy-gate" }),
    ("blank approver", false, Approved(readinessNow.AddMinutes(-5)) with { DecisionBy = " " }),
    ("no approver", false, Approved(readinessNow.AddMinutes(-5)) with { DecisionBy = null }),
    ("already sent", false, Approved(readinessNow.AddMinutes(-5)) with { ControlActionId = Guid.NewGuid() }),
    ("advice", false, Approved(readinessNow.AddMinutes(-5)) with { Command = RecommendationCommands.Advisory }),
    ("rejected", false, Approved(readinessNow.AddMinutes(-5)) with { Status = RecommendationStatus.Rejected }),
    ("executed", false, Approved(readinessNow.AddMinutes(-5)) with { Status = RecommendationStatus.Executed }),
    ("undecided", false, Approved(readinessNow.AddMinutes(-5)) with { Status = RecommendationStatus.Created, DecisionBy = null, DecisionAtUtc = null }),
};
readinessCases = readinessCases.Select((item, index) => item with
    { Record = item.Record with { Id = Guid.NewGuid(), IntentIndex = recommendation.IntentIndex + 9100 + index } }).ToArray();
foreach (var (name, ready, record) in readinessCases)
{
    if (RecommendationExecutionReadiness.IsReadyToExecute(record, readinessNow, approvalAge) != ready)
        throw new InvalidOperationException($"Ready to execute was wrong for '{name}'.");
}

await recommendationRepository.AddMissingAsync(readinessCases.Select(item => item.Record).ToArray());
var readinessIds = readinessCases.Select(item => item.Record.Id).ToArray();
var readyInSql = (await dbContext.Recommendations.AsNoTracking()
        .Where(item => readinessIds.Contains(item.Id))
        .Where(RecommendationRepository.ReadyToExecuteFilter(readinessNow, approvalAge))
        .Select(item => item.Id).ToArrayAsync()).ToHashSet();
foreach (var (name, ready, record) in readinessCases)
{
    if (readyInSql.Contains(record.Id) != ready)
        throw new InvalidOperationException($"The ready-to-execute total disagrees with the list for '{name}'.");
}

Console.WriteLine(
    "Recommendation materialization, immutable source snapshot, Shadow isolation, and idempotency checks passed.");
return 0;


file sealed class FixedTimeProvider(DateTimeOffset utcNow) : TimeProvider
{
    public override DateTimeOffset GetUtcNow() => utcNow.ToUniversalTime();
}
