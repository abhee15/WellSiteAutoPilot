using WellSiteAutoPilot.Application.ConfiguredLogic;
using WellSiteAutoPilot.Application.Executions;
using WellSiteAutoPilot.Application.Logic;
using WellSiteAutoPilot.Application.Security;
using WellSiteAutoPilot.Domain.ConfiguredLogic;
using WellSiteAutoPilot.Domain.Executions;
using WellSiteAutoPilot.Domain.Logic;
using WellSiteAutoPilot.Failures;

namespace WellSiteAutoPilot.Application.Scheduling;

public sealed class ScheduledShadowSchedulerService(
    IConfiguredLogicRepository configuredLogicRepository,
    IConfiguredLogicScheduleRepository scheduleRepository,
    ILogicModuleCatalogRepository moduleCatalogRepository,
    IExecutionRepository executionRepository,
    ExecutionService executionService,
    TimeProvider timeProvider,
    IScheduledReadAuthorityProvider? authorityProvider = null,
    IAdapterScheduleFloors? adapterFloors = null)
{
    /// <summary>
    /// Evaluates every active scheduled configuration. <paramref name="limit"/> is the page size, not a cap: a
    /// configuration is never left unevaluated because others sort before it.
    /// </summary>
    public async Task<ScheduledShadowSweepResult> DispatchDueAsync(
        int limit,
        CancellationToken cancellationToken = default)
    {
        if (limit is < 1 or > 500)
        {
            throw new WellSiteAutoPilotException(
                FailureCodes.ValidationFailed,
                FailureKind.Validation,
                "Scheduled Shadow batch size must be between 1 and 500.");
        }

        var nowUtc = NormalizeUtcTimestamp(timeProvider.GetUtcNow());
        var decisions = new List<ScheduledShadowDispatchDecision>();
        var candidateCount = 0;
        ConfiguredLogicPageCursor? after = null;

        while (true)
        {
            var candidates = await configuredLogicRepository.ListActiveScheduledAsync(
                limit,
                after,
                cancellationToken);
            if (candidates.Count == 0)
            {
                break;
            }

            candidateCount += candidates.Count;
            var last = candidates.Last();
            after = new ConfiguredLogicPageCursor(last.Name, last.Id);
            await DispatchPageAsync(candidates, decisions, nowUtc, cancellationToken);

            if (candidates.Count < limit)
            {
                break;
            }
        }

        return new ScheduledShadowSweepResult(candidateCount, decisions);
    }

    private async Task DispatchPageAsync(
        IReadOnlyCollection<ConfiguredLogicDefinition> candidates,
        List<ScheduledShadowDispatchDecision> decisions,
        DateTimeOffset nowUtc,
        CancellationToken cancellationToken)
    {
        var scheduleStates = await scheduleRepository.ListAsync(
            candidates.Select(item => item.Id).ToArray(),
            cancellationToken);

        foreach (var configuredLogic in candidates)
        {
            cancellationToken.ThrowIfCancellationRequested();
            scheduleStates.TryGetValue(configuredLogic.Id, out var scheduleState);

            try
            {
                var candidateDecisions = await DispatchCandidateAsync(
                    configuredLogic,
                    scheduleState,
                    nowUtc,
                    cancellationToken);
                decisions.AddRange(candidateDecisions);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception)
            {
                // Keep processing independent configured logic. No occurrence
                // is marked as dispatched on this path; durable occurrence
                // deduplication handles retries after ambiguous write failures.
                var activeRevision = configuredLogic.ActiveRevisionId is Guid activeRevisionId
                    ? configuredLogic.Revisions.FirstOrDefault(item => item.Id == activeRevisionId)
                    : null;
                decisions.Add(Decision(
                    configuredLogic,
                    activeRevision,
                    EffectiveSchedule.Resolve(activeRevision, scheduleState) is { } schedule
                        ? GetLatestDueOccurrence(schedule, nowUtc)
                        : null,
                    ScheduledShadowDispatchOutcome.DispatchFailed,
                    "SCHEDULER_DISPATCH_FAILED"));
            }
        }

    }

    private async Task<IReadOnlyList<ScheduledShadowDispatchDecision>> DispatchCandidateAsync(
        ConfiguredLogicDefinition configuredLogic,
        ConfiguredLogicScheduleState? scheduleState,
        DateTimeOffset nowUtc,
        CancellationToken cancellationToken)
    {
        var revision = configuredLogic.ActiveRevisionId is Guid activeRevisionId
            ? configuredLogic.Revisions.SingleOrDefault(item => item.Id == activeRevisionId)
            : null;

        var schedule = EffectiveSchedule.Resolve(revision, scheduleState);
        if (revision is null ||
            revision.Status != ConfiguredLogicRevisionStatus.Active ||
            !ExecutionModePolicy.IsSupported(revision.Mode) ||
            schedule is null)
        {
            return Single(Decision(
                configuredLogic,
                revision,
                null,
                ScheduledShadowDispatchOutcome.InvalidConfiguration,
                "SCHEDULER_ACTIVE_REVISION_INVALID"));
        }

        var scheduledForUtc = GetLatestDueOccurrence(
            schedule,
            nowUtc);

        if (scheduledForUtc is null)
        {
            return Single(Decision(
                configuredLogic,
                revision,
                null,
                ScheduledShadowDispatchOutcome.NotDue,
                null));
        }

        var installedModule = await moduleCatalogRepository.GetAsync(
            revision.ModuleId,
            revision.ModuleVersion,
            cancellationToken);

        if (installedModule is null)
        {
            return Single(Decision(
                configuredLogic,
                revision,
                scheduledForUtc,
                ScheduledShadowDispatchOutcome.ModuleUnavailable,
                "SCHEDULER_MODULE_NOT_INSTALLED"));
        }

        if (!installedModule.IsEnabled)
        {
            return Single(Decision(
                configuredLogic,
                revision,
                scheduledForUtc,
                ScheduledShadowDispatchOutcome.ModuleDisabled,
                "SCHEDULER_MODULE_NOT_ENABLED"));
        }

        // A schedule faster than its adapter allows is not honoured and not silently slowed: the skip is recorded.
        if (AdapterScheduleFloorPolicy.FloorFor(revision.ModuleManifestJson, adapterFloors) is { } floor &&
            schedule.CadenceSeconds < floor)
        {
            return Single(Decision(
                configuredLogic,
                revision,
                scheduledForUtc,
                ScheduledShadowDispatchOutcome.CadenceBelowMinimum,
                "SCHEDULER_CADENCE_BELOW_MINIMUM"));
        }

        var assetIds = revision.AssetBindings
            .Select(item => item.AssetId)
            .Distinct()
            .ToArray();

        if (assetIds.Length == 0)
        {
            return Single(Decision(
                configuredLogic,
                revision,
                scheduledForUtc,
                ScheduledShadowDispatchOutcome.InvalidConfiguration,
                "SCHEDULER_ASSET_SCOPE_EMPTY"));
        }

        // A revision bound to N assets (a batch configuration, e.g. all AEBEAM wells) fans out to N independent,
        // single-asset execution commands here. They share this tick's schedule occurrence but dispatch and are
        // isolated from each other below: one asset's overlap/failure never blocks its siblings.
        IReadOnlyList<ConfiguredShadowExecutionCommand> commands;
        try
        {
            // A View-bound role follows the View's current membership rather than the Asset IDs frozen into
            // the revision at its last save, so a well added or removed is picked up without re-saving.
            IReadOnlyList<Guid>? liveViewMemberAssetIds = revision.View is { } source
                ? await configuredLogicRepository.GetViewMemberAssetIdsAsync(source.ViewId, cancellationToken)
                : null;
            commands = ConfiguredExecutionSnapshot.Create(
                configuredLogic,
                revision,
                ExecutionTriggerKind.Scheduled,
                scheduledForUtc.Value,
                liveViewMemberAssetIds);
        }
        catch (WellSiteAutoPilotException)
        {
            return Single(Decision(
                configuredLogic,
                revision,
                scheduledForUtc,
                ScheduledShadowDispatchOutcome.InvalidConfiguration,
                "SCHEDULER_CONFIGURATION_INVALID"));
        }
        catch (InvalidOperationException)
        {
            return Single(Decision(
                configuredLogic,
                revision,
                scheduledForUtc,
                ScheduledShadowDispatchOutcome.InvalidConfiguration,
                "SCHEDULER_CONFIGURATION_INVALID"));
        }

        var authority = authorityProvider is null
            ? DelegatedReadAuthority.Gateway
            : await authorityProvider.ResolveAsync(configuredLogic.Id, revision.Id, scheduledForUtc.Value, cancellationToken);
        if (authority.RefusalCode is { } refusal)
        {
            return Single(Decision(configuredLogic, revision, scheduledForUtc,
                ScheduledShadowDispatchOutcome.InvalidConfiguration, refusal));
        }

        var decisions = new List<ScheduledShadowDispatchDecision>(commands.Count);
        foreach (var command in commands)
        {
            decisions.Add(await DispatchAssetCommandAsync(
                configuredLogic, revision, scheduledForUtc.Value, command, authority, cancellationToken));
        }

        return decisions;
    }

    private async Task<ScheduledShadowDispatchDecision> DispatchAssetCommandAsync(
        ConfiguredLogicDefinition configuredLogic,
        ConfiguredLogicRevision revision,
        DateTimeOffset scheduledForUtc,
        ConfiguredShadowExecutionCommand command,
        DelegatedReadAuthority authority,
        CancellationToken cancellationToken)
    {
        var commandAssetIds = command.Assets.Select(item => item.AssetId).Distinct().ToArray();

        if (await executionRepository.ScheduledOccurrenceExistsAsync(
                revision.Id, scheduledForUtc, commandAssetIds, cancellationToken))
        {
            return Decision(configuredLogic, revision, scheduledForUtc,
                ScheduledShadowDispatchOutcome.AlreadyDispatched, null);
        }

        if (await executionRepository.HasActiveAssetOverlapAsync(
                configuredLogic.Id, commandAssetIds, cancellationToken))
        {
            return Decision(configuredLogic, revision, scheduledForUtc,
                ScheduledShadowDispatchOutcome.OverlapBlocked, "SCHEDULER_EXECUTION_OVERLAP");
        }

        ExecutionRecord execution;
        try
        {
            execution = await executionService.RequestConfiguredShadowAsync(
                command,
                BuildCorrelationId(configuredLogic.Id, revision.Id, scheduledForUtc, commandAssetIds),
                authority.Subject,
                authority.Mode == ReadAuthorityMode.ServicePrincipal,
                cancellationToken);
            if (authorityProvider is not null)
            {
                await authorityProvider.RecordUseAsync(configuredLogic.Id, revision.Id, scheduledForUtc,
                    authority, execution.Id, cancellationToken);
            }
        }
        catch (WellSiteAutoPilotException exception) when (exception.Code.StartsWith("EXECUTION_READ_", StringComparison.Ordinal))
        {
            // Live reads need an authority; without a configured one the occurrence is blocked with a visible reason.
            return Decision(configuredLogic, revision, scheduledForUtc,
                ScheduledShadowDispatchOutcome.InvalidConfiguration, exception.Code);
        }
        catch (WellSiteAutoPilotException exception) when (exception.Code == "MODULE_NOT_ENABLED")
        {
            return Decision(configuredLogic, revision, scheduledForUtc,
                ScheduledShadowDispatchOutcome.ModuleDisabled, exception.Code);
        }
        catch (WellSiteAutoPilotException exception) when (exception.Code is
            "EXECUTION_SCHEDULED_OCCURRENCE_EXISTS" or "EXECUTION_ASSET_OVERLAP")
        {
            return Decision(configuredLogic, revision, scheduledForUtc,
                exception.Code == "EXECUTION_SCHEDULED_OCCURRENCE_EXISTS"
                    ? ScheduledShadowDispatchOutcome.AlreadyDispatched : ScheduledShadowDispatchOutcome.OverlapBlocked,
                exception.Code);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            // One asset's unexpected failure must not block its siblings in the same batch tick.
            return Decision(configuredLogic, revision, scheduledForUtc,
                ScheduledShadowDispatchOutcome.DispatchFailed, "SCHEDULER_DISPATCH_FAILED");
        }

        return new ScheduledShadowDispatchDecision(
            configuredLogic.Id,
            revision.Id,
            scheduledForUtc,
            ScheduledShadowDispatchOutcome.Dispatched,
            null,
            execution.Id);
    }

    private static ScheduledShadowDispatchDecision[] Single(ScheduledShadowDispatchDecision decision) =>
        new[] { decision };

    internal static DateTimeOffset? GetLatestDueOccurrence(
        ConfiguredLogicSchedule schedule, DateTimeOffset nowUtc) => ScheduleOccurrences.LatestDue(schedule, nowUtc);

    private static string BuildCorrelationId(
        Guid configuredLogicId,
        Guid revisionId,
        DateTimeOffset scheduledForUtc,
        Guid[] assetIds) =>
        assetIds.Length == 1
            // Omits revisionId (configuredLogicId + tick + assetId is already unique) to stay within the
            // CorrelationId column's 128-character limit once the per-asset suffix is appended.
            ? $"scheduler:{configuredLogicId:N}:{scheduledForUtc:yyyyMMddTHHmmss.ffffffZ}:{assetIds[0]:N}"
            : $"scheduler:{configuredLogicId:N}:{revisionId:N}:{scheduledForUtc:yyyyMMddTHHmmss.ffffffZ}";

    private static ScheduledShadowDispatchDecision Decision(
        ConfiguredLogicDefinition configuredLogic,
        ConfiguredLogicRevision? revision,
        DateTimeOffset? scheduledForUtc,
        ScheduledShadowDispatchOutcome outcome,
        string? reasonCode) =>
        new(
            configuredLogic.Id,
            revision?.Id ?? Guid.Empty,
            scheduledForUtc,
            outcome,
            reasonCode,
            null);

    private static DateTimeOffset NormalizeUtcTimestamp(DateTimeOffset value)
    {
        var utc = value.ToUniversalTime();
        var ticks = utc.Ticks - (utc.Ticks % TimeSpan.TicksPerMicrosecond);
        return new DateTimeOffset(ticks, TimeSpan.Zero);
    }
}
