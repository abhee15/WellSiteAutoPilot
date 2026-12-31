using System.Data;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using WellSiteAutoPilot.Application.Executions;
using WellSiteAutoPilot.Application.Logic;
using WellSiteAutoPilot.Application.Security;
using WellSiteAutoPilot.Domain.ConfiguredLogic;
using WellSiteAutoPilot.Domain.Executions;
using WellSiteAutoPilot.Failures;
using WellSiteAutoPilot.Messaging.Contracts.Execution;
using WellSiteAutoPilot.Persistence.Audit;
using WellSiteAutoPilot.Persistence.ConfiguredLogic;
using WellSiteAutoPilot.Persistence.Security;

namespace WellSiteAutoPilot.Persistence.Executions;

public sealed partial class ExecutionRepository
{
    public async Task<IReadOnlyList<ManualShadowRequestReceipt>> RequestManualShadowAuthorizedAsync(Guid configurationId, Guid revisionId,
        Guid requestId, AccessSubject subject, SecurityActorContext actor, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(subject);
        ArgumentNullException.ThrowIfNull(actor);
        if (configurationId == Guid.Empty || revisionId == Guid.Empty || requestId == Guid.Empty ||
            subject.UserId == Guid.Empty || actor.UserId != subject.UserId ||
            !ValidRequestText(actor.IdentityName, 256) || (actor.CorrelationId is not null && !ValidRequestText(actor.CorrelationId, 128)))
            throw new WellSiteAutoPilotException(FailureCodes.ValidationFailed, FailureKind.Validation,
                "A bound authenticated actor and valid request metadata are required.");
        // The single-asset derivation still names the request itself: locking it, even for a View-bound
        // fan-out, is enough to serialize concurrent identical clicks because every well's execution id below
        // is deterministically derived from the same (userId, requestId) pair.
        var requestLockId = ManualShadowRequestService.DeriveExecutionId(subject.UserId, requestId);
        var time = clock ?? TimeProvider.System;
        var rules = await ReadRulesAsync(cancellationToken);
        try
        {
            await using var transaction = await dbContext.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);
            await LockRequestKeyAsync(ManualRequestLock, requestLockId, cancellationToken);
            await LockRequestKeyAsync(ConfigurationDispatchLock, configurationId, cancellationToken);
            var configurations = new ConfiguredLogicRepository(dbContext, clock);
            var definition = await configurations.LockForManualRequestAsync(configurationId, subject, cancellationToken);
            ConfiguredLogicRevision revision;
            try
            {
                revision = ConfiguredLogicRepository.ResolveManualRequestRevision(definition, revisionId);
            }
            catch (WellSiteAutoPilotException)
            {
                // The revision is no longer the active one. As before fan-out, a click whose executions are already
                // persisted stays replayable and returns its original receipts; only a new run is refused.
                var replayed = new List<ManualShadowRequestReceipt>();
                var replayedTargets = new List<Guid>();
                foreach (var priorId in await PriorManualRequestIdsAsync(definition, revisionId, subject.UserId, requestId, requestLockId, cancellationToken))
                {
                    if (await ReplayManualRequestAsync(priorId, configurationId, revisionId, subject, time, cancellationToken) is not { } prior) continue;
                    replayed.Add(prior.Receipt);
                    replayedTargets.AddRange(prior.Targets);
                }
                if (replayed.Count == 0) throw;
                await configurations.LockForManualRequestAsync(configurationId, subject, cancellationToken);
                await GrantWriteGuard.RequireAssetsAsync(dbContext, subject, WellSitePermissions.ExecutionsRequest,
                    replayedTargets.Distinct().Order().ToArray(), time, cancellationToken);
                await transaction.CommitAsync(cancellationToken);
                return replayed;
            }
            var commands = await configurations.ResolveManualRequestCandidatesAsync(definition, revision, cancellationToken);
            if (commands.Count == 0)
                throw new WellSiteAutoPilotException("CONFIGURED_LOGIC_MANUAL_RUN_NO_ASSETS", FailureKind.Validation,
                    "No well currently has the data this configuration needs. Nothing was run.");
            // A View-bound revision fans out: one execution per well, each with its own asset-folded id. A
            // direct (non-View) revision keeps the original single-asset id untouched, so its existing
            // receipts and replay behavior are unaffected by this change.
            var isViewFanout = revision.View is not null;
            var receipts = new List<ManualShadowRequestReceipt>(commands.Count);
            var touchedTargets = new List<Guid>();
            // A well that already has a persisted execution is a pure replay: it must stay replayable even if
            // the module was later disabled or its manifest retired, so it never pays for the dependency hold
            // below. Only a well with no persisted execution yet needs a new one, and only that case needs the
            // hold - done once for the whole batch, not per well.
            var freshCommands = new List<(ConfiguredShadowExecutionCommand Command, Guid ExecutionId)>();
            foreach (var command in commands)
            {
                var executionId = isViewFanout
                    ? ManualShadowRequestService.DeriveExecutionId(subject.UserId, requestId, command.Assets.Single().AssetId)
                    : requestLockId;
                if (await ReplayManualRequestAsync(executionId, configurationId, revisionId, subject, time, cancellationToken) is { } prior)
                {
                    touchedTargets.AddRange(prior.Targets);
                    receipts.Add(prior.Receipt);
                    continue;
                }

                freshCommands.Add((command, executionId));
            }

            if (freshCommands.Count > 0)
            {
                // Fail closed for the whole click: the grant fence covers every well this click would start, so one
                // well the caller may not run refuses the request rather than quietly running a subset. Skipping
                // such wells would be a separate, deliberate change to the paired-grant model.
                var freshTargets = freshCommands.SelectMany(item => item.Command.Assets.Select(asset => asset.AssetId)).Distinct().Order().ToArray();
                await configurations.ValidateManualRequestDependenciesAsync(definition, revision, subject, freshTargets, rules, cancellationToken);
                foreach (var (command, executionId) in freshCommands)
                {
                    var execution = ExecutionService.CreateConfiguredRequest(command, actor.CorrelationId ?? executionId.ToString("D"), time.GetUtcNow(), executionId);
                    var assetIds = command.Assets.Select(item => item.AssetId).Distinct().ToArray();
                    if (await HasActiveAssetOverlapAsync(configurationId, assetIds, cancellationToken))
                    {
                        // A single-asset (non-fan-out) request keeps its original hard failure. A View-bound
                        // fan-out instead skips only this well: the request's other wells must not wait on it,
                        // and a later identical click will pick this well up again once it is free.
                        if (!isViewFanout)
                            throw new WellSiteAutoPilotException("EXECUTION_ASSET_OVERLAP", FailureKind.Conflict,
                                "A configured execution is already pending or running.");
                        continue;
                    }
                    execution = await StageConfiguredRequestAsync(execution, command, rules, cancellationToken, subject);
                    touchedTargets.AddRange(assetIds);
                    dbContext.AuditEvents.Add(new AuditEventEntity
                    {
                        Id = Guid.NewGuid(), OccurredAtUtc = execution.RequestedAtUtc, ActorUserId = subject.UserId,
                        ActorIdentity = actor.IdentityName.Trim(), CorrelationId = execution.CorrelationId,
                        Action = "EXECUTION_SHADOW_REQUESTED", TargetType = "Execution", TargetId = executionId.ToString("D"),
                        AssetId = execution.AssetId,
                        DetailsJson = JsonSerializer.Serialize(new { ConfiguredLogicId = configurationId, ConfigurationRevisionId = revisionId })
                    });
                    receipts.Add(Receipt(execution));
                }
            }
            if (receipts.Count == 0)
                throw new WellSiteAutoPilotException("EXECUTION_ASSET_OVERLAP", FailureKind.Conflict,
                    "A configured execution is already pending or running for every well in this request.");
            // Recheck configured read proof after potentially blocking execution grant fences above. Never
            // return persisted result fields.
            await configurations.LockForManualRequestAsync(configurationId, subject, cancellationToken);
            var recheckTargets = touchedTargets.Distinct().Order().ToArray();
            await GrantWriteGuard.RequireAssetsAsync(dbContext, subject, WellSitePermissions.ExecutionsRequest, recheckTargets, time, cancellationToken);
            await dbContext.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return receipts;
        }
        catch (Exception exception) when (exception.GetBaseException() is PostgresException postgres &&
            postgres.SqlState is PostgresErrorCodes.SerializationFailure or PostgresErrorCodes.DeadlockDetected or PostgresErrorCodes.UniqueViolation)
        {
            throw new WellSiteAutoPilotException("EXECUTION_REQUEST_CONFLICT", FailureKind.Conflict,
                "The request or its authority changed concurrently. Reload before retrying.", innerException: exception);
        }
    }

    // Loads and checks a persisted manual execution for replay: same configuration and revision, grants still
    // held on every scoped asset, and an intact request snapshot. Returns null when nothing is persisted yet.
    private async Task<(ManualShadowRequestReceipt Receipt, Guid[] Targets)?> ReplayManualRequestAsync(Guid executionId,
        Guid configurationId, Guid revisionId, AccessSubject subject, TimeProvider time, CancellationToken cancellationToken)
    {
        var previous = await dbContext.Executions.FromSqlInterpolated($"""
            SELECT e.* FROM operations.executions AS e WHERE e."Id" = {executionId} FOR UPDATE OF e
            """).AsNoTracking().ToArrayAsync(cancellationToken);
        if (previous.Length != 1) return null;
        var receipt = ManualShadowRequestService.Match(ToDomain(previous[0]), configurationId, revisionId);
        var scopes = await dbContext.ExecutionAssetScopes.FromSqlInterpolated($"""
            SELECT s.* FROM operations.execution_asset_scopes AS s WHERE s."ExecutionId" = {executionId}
            ORDER BY s."AssetId" FOR SHARE OF s
            """).AsNoTracking().ToArrayAsync(cancellationToken);
        var targets = scopes.Select(item => item.AssetId).Distinct().Order().ToArray();
        await GrantWriteGuard.RequireAssetsAsync(dbContext, subject, WellSitePermissions.ExecutionsRequest, targets, time, cancellationToken);
        if (scopes.Any(item => item.LogicInstanceId != configurationId)) throw RequestConflict();
        await ValidateReceiptSnapshotAsync(receipt, targets, cancellationToken);
        return (Receipt(receipt), targets);
    }

    // Execution ids this click may already have persisted for a revision that is no longer active. A direct
    // revision has the single request id; a View-bound one has one id per well it ran on, and those wells are
    // the ones with an execution of that revision.
    private async Task<IReadOnlyList<Guid>> PriorManualRequestIdsAsync(ConfiguredLogicDefinition definition, Guid revisionId,
        Guid userId, Guid requestId, Guid requestLockId, CancellationToken cancellationToken)
    {
        var revision = definition.Revisions.SingleOrDefault(item => item.Id == revisionId);
        if (revision is null) return [];
        if (revision.View is null) return [requestLockId];
        var assetIds = await dbContext.ExecutionAssetScopes.AsNoTracking()
            .Where(scope => scope.LogicInstanceId == definition.Id)
            .Join(dbContext.Executions.AsNoTracking().Where(execution => execution.ConfigurationRevisionId == revisionId),
                scope => scope.ExecutionId, execution => execution.Id, (scope, _) => scope.AssetId)
            .Distinct().OrderBy(assetId => assetId).ToArrayAsync(cancellationToken);
        return assetIds.Select(assetId => ManualShadowRequestService.DeriveExecutionId(userId, requestId, assetId)).ToArray();
    }

    private static ManualShadowRequestReceipt Receipt(ExecutionRecord execution) => new(execution.Id, execution.LogicInstanceId,
        execution.ConfigurationRevisionId, execution.RequestContractVersion, execution.Mode, execution.Trigger);

    private static async Task ValidateReceiptSnapshotAsync(ExecutionRecord execution, Guid[] targets, CancellationToken cancellationToken)
    {
        try
        {
            // A configured run names its one asset when it has exactly one; runs stored before that rule name none.
            if (execution.RequestPayloadJson is null || execution.ScheduledForUtc is not null ||
                (execution.AssetId is { } named && (targets.Length != 1 || named != targets[0])))
                throw RequestConflict();
            ExecutionRequestedV2 snapshot;
            if (execution.RequestContractVersion == 3)
            {
                var hosted = JsonSerializer.Deserialize<ExecutionRequestedV3>(execution.RequestPayloadJson, SerializerOptions) ?? throw RequestConflict();
                if (hosted.Execution is null || hosted.Package is null || hosted.Package.Sha256 is not { Length: 64 } hash ||
                    !hash.All(char.IsAsciiHexDigit) || hosted.Package.ReviewedManifestJson is null) throw RequestConflict();
                using var manifestStream = new MemoryStream(Encoding.UTF8.GetBytes(hosted.Package.ReviewedManifestJson));
                var manifest = await LogicModuleManifestReader.ReadAsync(manifestStream, cancellationToken);
                if (manifest.ModuleId != execution.ModuleId || manifest.Version != execution.ModuleVersion) throw RequestConflict();
                snapshot = hosted.Execution;
            }
            else snapshot = JsonSerializer.Deserialize<ExecutionRequestedV2>(execution.RequestPayloadJson, SerializerOptions) ?? throw RequestConflict();
            if (snapshot.Assets is null || snapshot.Inputs is null || snapshot.Assets.Any(item => item is null) ||
                snapshot.Inputs.Any(item => item is null) || string.IsNullOrWhiteSpace(snapshot.ParametersJson)) throw RequestConflict();
            var command = new ConfiguredShadowExecutionCommand(snapshot.ConfiguredLogicId, snapshot.ConfigurationRevisionId,
                snapshot.ModuleId, snapshot.ModuleVersion, snapshot.ParametersJson,
                snapshot.Assets.Select(item => new ConfiguredExecutionAssetCommand(item.Role, item.AssetId, item.ParameterOverridesJson)).ToArray(),
                snapshot.Inputs.Select(item => new ConfiguredExecutionInputCommand(item.RequirementId, item.AssetId, item.ProviderId,
                    item.ProviderAssetExternalId, item.Quantity, item.Access, item.CanonicalUnit, item.MaximumAgeSeconds,
                    item.AllowUncertainQuality, item.ProviderMappingJson, item.RequiredCapability, item.SchemaId,
                    item.WindowMinutes, item.Aggregation, item.MinimumSamples, item.MinimumCoveragePercent, item.Where)).ToArray(), ExecutionTriggerKind.Manual, null, execution.Mode);
            _ = ExecutionService.CreateConfiguredRequest(command, execution.CorrelationId, execution.RequestedAtUtc, execution.Id);
            if (snapshot.ExecutionId != execution.Id || snapshot.ConfiguredLogicId != execution.LogicInstanceId || snapshot.ConfigurationRevisionId != execution.ConfigurationRevisionId ||
                snapshot.ModuleId != execution.ModuleId || snapshot.ModuleVersion != execution.ModuleVersion ||
                snapshot.Mode != execution.Mode.ToString() || !ExecutionModePolicy.AllowsManualRun(execution.Mode) ||
                snapshot.RequestedAtUtc.UtcTicks / TimeSpan.TicksPerMicrosecond != execution.RequestedAtUtc.UtcTicks / TimeSpan.TicksPerMicrosecond ||
                !snapshot.Assets.Select(item => item.AssetId).Concat(snapshot.Inputs.Select(item => item.AssetId))
                    .Distinct().Order().SequenceEqual(targets)) throw RequestConflict();
        }
        catch (JsonException exception) { throw RequestConflict(exception); }
        catch (WellSiteAutoPilotException exception) when (exception.Kind == FailureKind.Validation) { throw RequestConflict(exception); }
    }

    private static bool ValidRequestText(string value, int maximum) => !string.IsNullOrWhiteSpace(value) && value.Length <= maximum && !value.Any(char.IsControl);
    private static WellSiteAutoPilotException RequestConflict(Exception? inner = null) => new("EXECUTION_REQUEST_KEY_CONFLICT", FailureKind.Conflict,
        "The persisted request receipt does not match its execution scope.", innerException: inner);
}
