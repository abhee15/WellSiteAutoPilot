using System.Text.Json;
using WellSiteAutoPilot.Failures;
using Microsoft.EntityFrameworkCore;
using WellSiteAutoPilot.Application.Executions;
using WellSiteAutoPilot.Domain.Executions;
using WellSiteAutoPilot.Messaging.Contracts;
using WellSiteAutoPilot.Messaging.Contracts.Execution;
using WellSiteAutoPilot.Persistence;
using WellSiteAutoPilot.Persistence.Executions;
using WellSiteAutoPilot.Tests.Shared;

// Freeze the persisted request-key mapping across versions and platforms.
if (ManualShadowRequestService.DeriveExecutionId(
        Guid.Parse("11111111-1111-4111-8111-111111111111"), Guid.Parse("55555555-5555-4555-8555-555555555555")) !=
    Guid.Parse("0ed928c8-fb7a-757b-a831-6756e10fad87"))
    throw new InvalidOperationException("Persisted Shadow request identity contract changed.");

var messageJsonOptions = new JsonSerializerOptions(JsonSerializerDefaults.Web);

var connectionString = Environment.GetEnvironmentVariable("WSA_DATABASE_CONNECTION_STRING");
if (string.IsNullOrWhiteSpace(connectionString))
{
    throw new InvalidOperationException("WSA_DATABASE_CONNECTION_STRING is required.");
}

var options = new DbContextOptionsBuilder<WellSiteAutoPilotDbContext>()
    .UseNpgsql(connectionString)
    .Options;

await using var dbContext = new WellSiteAutoPilotDbContext(options);
var repository = new ExecutionRepository(dbContext, readRules: FixedReadRuleSource.Shipped);
var service = new ExecutionService(repository, TimeProvider.System);

var command = new ShadowExecutionCommand(
    Guid.NewGuid(),
    "sample.shadow.logic",
    "1.0.0",
    Guid.NewGuid(),
    Guid.NewGuid(),
    "WELL-101",
    "PumpFillage");

var execution = await service.RequestShadowAsync(command, "ci-shadow-execution");

if (execution.Mode != ExecutionMode.Shadow || execution.Status != ExecutionStatus.Requested)
{
    throw new InvalidOperationException("Shadow execution was not created in Requested state.");
}

var roundTrip = await service.GetRequiredAsync(execution.Id);
if (roundTrip.Id != execution.Id ||
    roundTrip.LogicInstanceId != execution.LogicInstanceId ||
    roundTrip.ModuleId != execution.ModuleId ||
    roundTrip.ModuleVersion != execution.ModuleVersion ||
    roundTrip.ConfigurationRevisionId != execution.ConfigurationRevisionId ||
    roundTrip.AssetId != execution.AssetId ||
    roundTrip.AssetExternalId != execution.AssetExternalId ||
    roundTrip.Quantity != execution.Quantity ||
    roundTrip.Mode != execution.Mode ||
    roundTrip.Status != execution.Status ||
    roundTrip.CorrelationId != execution.CorrelationId)
{
    throw new InvalidOperationException("Persisted execution identity or contract fields did not round-trip correctly.");
}

if (Math.Abs((roundTrip.RequestedAtUtc - execution.RequestedAtUtc).TotalMilliseconds) > 1)
{
    throw new InvalidOperationException("Persisted execution timestamp drifted unexpectedly.");
}

var outbox = await dbContext.OutboxMessages
    .AsNoTracking()
    .SingleOrDefaultAsync(item => item.Type == Subjects.ExecutionRequestedV1);

if (outbox is null)
{
    throw new InvalidOperationException("Execution request did not create an outbox message.");
}

var envelope = JsonSerializer.Deserialize<MessageEnvelope<ExecutionRequestedV1>>(
    outbox.Payload,
    messageJsonOptions);

if (envelope is null ||
    envelope.Payload.ExecutionId != execution.Id ||
    envelope.CorrelationId != execution.CorrelationId ||
    envelope.Payload.AssetExternalId != "WELL-101" ||
    envelope.Payload.Quantity != "PumpFillage")
{
    throw new InvalidOperationException("Execution outbox payload was incomplete or incorrect.");
}

var resultMessageId = Guid.NewGuid();
var startedAt = DateTimeOffset.UtcNow;
var completedAt = startedAt.AddSeconds(1);

var applied = await repository.ApplyCompletedAsync(
    resultMessageId,
    "ci-result-consumer",
    execution.Id,
    startedAt,
    completedAt,
    "SHADOW_OBSERVATION_COMPLETED",
    "{\"quantity\":\"PumpFillage\",\"value\":82}");

if (applied != ExecutionResultDisposition.Applied)
{
    throw new InvalidOperationException("Execution completion result was not applied.");
}

var completed = await service.GetRequiredAsync(execution.Id);
if (completed.Status != ExecutionStatus.Completed ||
    completed.ResultCode != "SHADOW_OBSERVATION_COMPLETED" ||
    string.IsNullOrWhiteSpace(completed.OutputJson))
{
    throw new InvalidOperationException("Execution completion state was not persisted.");
}

var duplicateApplied = await repository.ApplyCompletedAsync(
    resultMessageId,
    "ci-result-consumer",
    execution.Id,
    startedAt,
    completedAt,
    "SHADOW_OBSERVATION_COMPLETED",
    completed.OutputJson);

if (duplicateApplied != ExecutionResultDisposition.AlreadyProcessed)
{
    throw new InvalidOperationException("Duplicate result message was not rejected by the Inbox.");
}

var recentExecutions = await service.ListAsync(
    nameof(ExecutionStatus.Completed),
    10);

if (!recentExecutions.Any(item => item.Id == execution.Id))
{
    throw new InvalidOperationException(
        "Completed execution was not returned by the recent execution query.");
}

var configuredLogicId = Guid.NewGuid();
var configuredRevisionId = Guid.NewGuid();
var configuredAssetId = Guid.NewGuid();
var scheduledForUtc = DateTimeOffset.UtcNow.AddMinutes(5);

var configuredCommand = new ConfiguredShadowExecutionCommand(
    configuredLogicId,
    configuredRevisionId,
    "weatherford.multi-input-test",
    "1.0.0",
    """{"target":75}""",
    [
        new ConfiguredExecutionAssetCommand(
            "well",
            configuredAssetId,
            """{"target":80}""")
    ],
    [
        new ConfiguredExecutionInputCommand(
            "pump-fillage",
            configuredAssetId,
            "simulator",
            "WELL-101",
            "PumpFillage",
            "Current",
            "%",
            60,
            false,
            "{}"),
        new ConfiguredExecutionInputCommand(
            "pumping-speed",
            configuredAssetId,
            "simulator",
            "WELL-101",
            "PumpingSpeed",
            "Current",
            "spm",
            60,
            false,
            "{}")
    ],
    ExecutionTriggerKind.Scheduled,
    scheduledForUtc);

var configuredExecution = await service.RequestConfiguredShadowAsync(
    configuredCommand,
    "ci-configured-execution");

if (configuredExecution.RequestContractVersion != 2 ||
    configuredExecution.Trigger != ExecutionTriggerKind.Scheduled ||
    configuredExecution.ScheduledForUtc is null ||
    Math.Abs(
        (configuredExecution.ScheduledForUtc.Value - scheduledForUtc.ToUniversalTime()).Ticks) >=
        TimeSpan.TicksPerMicrosecond ||
    // A run of a single-asset role records the one asset it is for; input-level fields stay V1-only.
    configuredExecution.AssetId != configuredAssetId ||
    configuredExecution.AssetExternalId is not null ||
    configuredExecution.Quantity is not null ||
    string.IsNullOrWhiteSpace(configuredExecution.RequestPayloadJson))
{
    throw new InvalidOperationException(
        "Configured V2 execution did not preserve versioned request metadata.");
}

var configuredRoundTrip = await service.GetRequiredAsync(configuredExecution.Id);
if (configuredRoundTrip.RequestContractVersion != 2 ||
    configuredRoundTrip.Trigger != ExecutionTriggerKind.Scheduled ||
    configuredRoundTrip.ScheduledForUtc != configuredExecution.ScheduledForUtc ||
    string.IsNullOrWhiteSpace(configuredRoundTrip.RequestPayloadJson))
{
    throw new InvalidOperationException(
        "Configured V2 execution request snapshot did not round-trip.");
}

var v2Outbox = await dbContext.OutboxMessages
    .AsNoTracking()
    .SingleOrDefaultAsync(item => item.Type == Subjects.ExecutionRequestedV2);

if (v2Outbox is null)
{
    throw new InvalidOperationException(
        "Configured V2 execution did not create an outbox message.");
}

var v2Envelope = JsonSerializer.Deserialize<MessageEnvelope<ExecutionRequestedV2>>(
    v2Outbox.Payload,
    messageJsonOptions);

if (v2Envelope is null ||
    v2Envelope.ContractVersion != 2 ||
    v2Envelope.Payload.ExecutionId != configuredExecution.Id ||
    v2Envelope.Payload.ConfiguredLogicId != configuredLogicId ||
    v2Envelope.Payload.Assets.Count != 1 ||
    v2Envelope.Payload.Inputs.Count != 2)
{
    throw new InvalidOperationException(
        "Configured V2 execution outbox payload was incomplete or incorrect.");
}

await using (var duplicateContext = new WellSiteAutoPilotDbContext(options))
{
    var duplicateService = new ExecutionService(
        new ExecutionRepository(duplicateContext, readRules: FixedReadRuleSource.Shipped),
        TimeProvider.System);

    try
    {
        await duplicateService.RequestConfiguredShadowAsync(
            configuredCommand,
            "ci-configured-execution-duplicate");

        throw new InvalidOperationException(
            "Duplicate scheduled occurrence was not rejected.");
    }
    catch (WellSiteAutoPilotException exception) when (exception.Code == "EXECUTION_SCHEDULED_OCCURRENCE_EXISTS")
    {
    }
}

// The database itself refuses a second run of the same asset for the same scheduled occurrence, even past the
// application's lock and check, because a per-asset run records its asset.
await using (var bypassContext = new WellSiteAutoPilotDbContext(options))
{
    bypassContext.Executions.Add(new ExecutionEntity
    {
        Id = Guid.NewGuid(), LogicInstanceId = configuredExecution.LogicInstanceId,
        ConfigurationRevisionId = configuredExecution.ConfigurationRevisionId, ModuleId = configuredExecution.ModuleId,
        ModuleVersion = configuredExecution.ModuleVersion, AssetId = configuredAssetId, Mode = "Shadow", Status = "Requested",
        CorrelationId = "ci-configured-execution-bypass", RequestedAtUtc = DateTimeOffset.UtcNow, RequestContractVersion = 2,
        Trigger = "Scheduled", ScheduledForUtc = configuredExecution.ScheduledForUtc
    });
    try
    {
        await bypassContext.SaveChangesAsync();
        throw new InvalidOperationException("The database accepted a second run of one asset for one scheduled occurrence.");
    }
    catch (DbUpdateException exception) when (exception.InnerException is Npgsql.PostgresException { SqlState: "23505" })
    {
    }
}


// Distinguish a genuinely matching later outcome from one that contradicts
// the canonical result, even if the JetStream message ID is different.
var matchingCompleted = await repository.ApplyCompletedAsync(
    Guid.NewGuid(), "ci-result-consumer", execution.Id,
    startedAt, completedAt, "SHADOW_OBSERVATION_COMPLETED",
    completed.OutputJson);
if (matchingCompleted != ExecutionResultDisposition.MatchingTerminalResult)
{
    throw new InvalidOperationException("Matching terminal redelivery was classified incorrectly.");
}

var differentOutput = await repository.ApplyCompletedAsync(
    Guid.NewGuid(), "ci-result-consumer", execution.Id,
    startedAt, completedAt, "SHADOW_OBSERVATION_COMPLETED",
    """{"quantity":"PumpFillage","value":0}""");
if (differentOutput != ExecutionResultDisposition.ConflictingTerminalResult)
{
    throw new InvalidOperationException("Contradictory completed payload was not audited.");
}

var completedAudit = await dbContext.AuditEvents.AsNoTracking()
    .Where(item => item.Action == "execution.result.conflict" &&
        item.TargetId == execution.Id.ToString("D"))
    .ToArrayAsync();
if (completedAudit.Length != 1 ||
    completedAudit[0].DetailsJson.Contains("PumpFillage", StringComparison.Ordinal))
{
    throw new InvalidOperationException("Completed conflict was not safely audited.");
}

// Both arrival orders must preserve the first atomic terminal transition and
// audit the second outcome without modifying existing state.
var failingExecution = await service.RequestShadowAsync(
    command with { LogicInstanceId = Guid.NewGuid(), ConfigurationRevisionId = Guid.NewGuid() },
    "ci-failed-before-completed");
var failedTime = DateTimeOffset.UtcNow;
var failureId = Guid.NewGuid();
if (await repository.ApplyFailedAsync(failureId, "ci-result-consumer",
        failingExecution.Id, failedTime, failedTime.AddSeconds(1), "SIMULATED_FAILED") !=
    ExecutionResultDisposition.Applied)
{
    throw new InvalidOperationException("First failed result was not applied.");
}
var losingCompletion = await repository.ApplyCompletedAsync(
    Guid.NewGuid(), "ci-result-consumer", failingExecution.Id,
    failedTime, failedTime.AddSeconds(2), "SUCCESS", "{}");
if (losingCompletion != ExecutionResultDisposition.ConflictingTerminalResult)
{
    throw new InvalidOperationException("Failed-to-completed result conflict was not detected.");
}
if (await repository.ApplyFailedAsync(
        failureId, "ci-result-consumer", failingExecution.Id,
        failedTime, failedTime.AddSeconds(1), "SIMULATED_FAILED") !=
    ExecutionResultDisposition.AlreadyProcessed)
{
    throw new InvalidOperationException("Inbox replay of failure was not classified correctly.");
}
if ((await service.GetRequiredAsync(failingExecution.Id)).Status != ExecutionStatus.Failed ||
    (await dbContext.AuditEvents.AsNoTracking().CountAsync(item =>
        item.Action == "execution.result.conflict" &&
        item.TargetId == failingExecution.Id.ToString("D"))) != 1)
{
    throw new InvalidOperationException("Conflicting completion overwrote failure or lost the audit.");
}

// Separate consumer instances race with different message IDs and opposing
// terminal outcomes. A conditional database update must accept exactly one.
var racedExecution = await service.RequestShadowAsync(
    command with { LogicInstanceId = Guid.NewGuid(), ConfigurationRevisionId = Guid.NewGuid() },
    "ci-dual-worker-race");
await using (var writerA = new WellSiteAutoPilotDbContext(options))
await using (var writerB = new WellSiteAutoPilotDbContext(options))
{
    var repositoryA = new ExecutionRepository(writerA, readRules: FixedReadRuleSource.Shipped);
    var repositoryB = new ExecutionRepository(writerB, readRules: FixedReadRuleSource.Shipped);
    var finish = repositoryA.ApplyCompletedAsync(
        Guid.NewGuid(), "ci-dual-worker-a", racedExecution.Id,
        startedAt, completedAt, "OUTCOME_SUCCESS", """{"result":"yes"}""");
    var fail = repositoryB.ApplyFailedAsync(
        Guid.NewGuid(), "ci-dual-worker-b", racedExecution.Id,
        startedAt, completedAt, "OUTCOME_FAILURE");
    await Task.WhenAll(finish, fail);

    var results = new[] { await finish, await fail };
    if (results.Count(item => item == ExecutionResultDisposition.Applied) != 1 ||
        results.Count(item => item == ExecutionResultDisposition.ConflictingTerminalResult) != 1)
    {
        throw new InvalidOperationException("Dual-worker race did not have exactly one canonical winner.");
    }
}
var winner = await service.GetRequiredAsync(racedExecution.Id);
var raceAudit = await dbContext.AuditEvents.AsNoTracking()
    .Where(item => item.Action == "execution.result.conflict" &&
        item.TargetId == racedExecution.Id.ToString("D"))
    .ToArrayAsync();
if (winner.Status is not (ExecutionStatus.Completed or ExecutionStatus.Failed) ||
    raceAudit.Length != 1 ||
    !raceAudit[0].DetailsJson.Contains("incomingStatus", StringComparison.Ordinal))
{
    throw new InvalidOperationException("Dual-worker result race was not durably auditable.");
}


var diagnosticRequest = await service.RequestConfiguredShadowAsync(configuredCommand with
{ ConfiguredLogicId = Guid.NewGuid(), ConfigurationRevisionId = Guid.NewGuid(), ScheduledForUtc = scheduledForUtc.AddHours(1) }, "diagnostic-persistence");
var diagnosticInput = configuredCommand.Inputs.First();
var diagnosticMessage = Guid.NewGuid();
var diagnosticJson = JsonSerializer.Serialize(new[] {
    new ExecutionInputDiagnosticV1(diagnosticInput.RequirementId, diagnosticInput.AssetId, null, diagnosticInput.Quantity,
        diagnosticInput.CanonicalUnit, 80m, startedAt.AddMinutes(-10), completedAt, null, "Good", "EXECUTION_INPUT_STALE"),
    new ExecutionInputDiagnosticV1("forged", Guid.NewGuid(), null, "SECRET", null, 99m, startedAt, null, null, "Good", "FORGED")
}, messageJsonOptions);
await repository.ApplyFailedWithDiagnosticsAsync(diagnosticMessage, "ci-diagnostic-consumer", diagnosticRequest.Id,
    startedAt, completedAt, "EXECUTION_INPUT_STALE", diagnosticJson);
var diagnosticResult = await service.GetRequiredAsync(diagnosticRequest.Id);
using (var evidence = JsonDocument.Parse(diagnosticResult.OutputJson!))
{
    if (diagnosticResult.Status != ExecutionStatus.Failed || evidence.RootElement.GetProperty("inputDiagnostics").GetArrayLength() != 1 ||
        diagnosticResult.OutputJson!.Contains("SECRET", StringComparison.Ordinal) ||
        evidence.RootElement.TryGetProperty("engineeringResults", out _))
        throw new InvalidOperationException("Failure persistence admitted forged evidence/outputs or discarded valid observations.");
}
if (await repository.ApplyFailedWithDiagnosticsAsync(diagnosticMessage, "ci-diagnostic-consumer", diagnosticRequest.Id,
    startedAt, completedAt, "EXECUTION_INPUT_STALE", diagnosticJson) != ExecutionResultDisposition.AlreadyProcessed)
    throw new InvalidOperationException("Failure diagnostics changed Inbox replay semantics.");

// ADR-014: a provider message is stored only as normalized text; anything else loses the message, never the row.
foreach (var (offset, said, stored) in new[] {
    (2, "Failed to execute UIS command GETSPDATA on well 10.", "Failed to execute UIS command GETSPDATA on well 10."),
    (3, "two\nlines\u202E", (string?)null) })
{
    var messageRequest = await service.RequestConfiguredShadowAsync(configuredCommand with
    { ConfiguredLogicId = Guid.NewGuid(), ConfigurationRevisionId = Guid.NewGuid(), ScheduledForUtc = scheduledForUtc.AddHours(offset) },
        "provider-message-persistence-" + offset);
    var messageJson = JsonSerializer.Serialize(new[] {
        new ExecutionInputDiagnosticV1(diagnosticInput.RequirementId, diagnosticInput.AssetId, null, diagnosticInput.Quantity,
            null, null, null, null, null, "Unknown", "FORESITE_SETPOINTS_ERROR", said) }, messageJsonOptions);
    await repository.ApplyFailedWithDiagnosticsAsync(Guid.NewGuid(), "ci-diagnostic-consumer", messageRequest.Id,
        startedAt, completedAt, "FORESITE_SETPOINTS_ERROR", messageJson);
    using var messageEvidence = JsonDocument.Parse((await service.GetRequiredAsync(messageRequest.Id)).OutputJson!);
    var row = messageEvidence.RootElement.GetProperty("inputDiagnostics");
    var kept = row.GetArrayLength() == 1 && row[0].TryGetProperty("providerMessage", out var value) &&
        value.ValueKind == JsonValueKind.String ? value.GetString() : null;
    if (row.GetArrayLength() != 1 || kept != stored)
        throw new InvalidOperationException("Failure persistence must keep a normalized provider message and drop any other, keeping the row.");
}

Console.WriteLine("Execution V1/V2 persistence, atomic terminal disposition, conflict auditing, durable outbox, Inbox, and activity checks passed.");
return 0;
