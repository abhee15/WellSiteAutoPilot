using WellSiteAutoPilot.Domain.Executions;
using WellSiteAutoPilot.Application.Security;

namespace WellSiteAutoPilot.Application.Executions;

public interface IExecutionRepository
{
    /// <summary>
    /// One receipt per well the manual request covers (one, unless the revision is View-bound and the View
    /// currently has several members). All receipts share the request's idempotency key: a byte-identical
    /// replay returns the same receipts rather than creating new executions.
    /// </summary>
    Task<IReadOnlyList<ManualShadowRequestReceipt>> RequestManualShadowAuthorizedAsync(Guid configurationId, Guid revisionId,
        Guid requestId, AccessSubject subject, SecurityActorContext actor, CancellationToken cancellationToken = default);

    Task<ExecutionRecord?> GetAuthorizedAsync(AccessSubject subject, Guid id,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Lists authorized executions, newest first. Authorization scope is applied before the optional
    /// configured Logic and Asset filters and before the limit, so a filter can never reveal or
    /// displace anything outside the caller's scope.
    /// </summary>
    Task<IReadOnlyCollection<ExecutionRecord>> ListAuthorizedAsync(AccessSubject subject, ExecutionStatus? status, int limit,
        Guid? configuredLogicId = null, Guid? assetId = null, CancellationToken cancellationToken = default);

    Task AddRequestedAsync(
        ExecutionRecord execution,
        CancellationToken cancellationToken = default);

    Task<ExecutionRecord> AddConfiguredRequestedAsync(
        ExecutionRecord execution,
        ConfiguredShadowExecutionCommand command,
        CancellationToken cancellationToken = default) =>
        AddConfiguredRequestedAsync(execution, command, null, true, cancellationToken);

    /// <summary>
    /// Scheduled dispatch passes the configured read authority. <paramref name="readSubject"/> is null when no
    /// authenticated subject was resolved (unresolved opt-in ServicePrincipal mode, or Gateway mode, which never
    /// resolves one). <paramref name="requireReadAuthorityGrant"/> is false only for Gateway mode: a live read is
    /// still pinned, every structural check (active configuration, Asset owner/source binding, connection enabled
    /// at the pinned revision) still applies, but the per-asset grant check against <paramref name="readSubject"/>
    /// is skipped both now and when the pinned plan is later resolved by the Gateway.
    /// </summary>
    Task<ExecutionRecord> AddConfiguredRequestedAsync(
        ExecutionRecord execution,
        ConfiguredShadowExecutionCommand command,
        WellSiteAutoPilot.Application.Security.AccessSubject? readSubject,
        bool requireReadAuthorityGrant = true,
        CancellationToken cancellationToken = default);

    Task<ExecutionRecord> AddManualConfiguredRequestedAsync(ExecutionRecord execution,
        ConfiguredShadowExecutionCommand command, SecurityActorContext actor,
        CancellationToken cancellationToken = default);

    Task ApplyStartedAsync(Guid messageId, string consumer, Guid executionId,
        DateTimeOffset startedAtUtc, CancellationToken cancellationToken = default);

    Task<ExecutionRecord?> GetAsync(
        Guid executionId,
        CancellationToken cancellationToken = default);

    Task<ExecutionRecord?> GetInScopeAsync(
        Guid executionId,
        IReadOnlyCollection<Guid> allowedAssetIds,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyCollection<ExecutionRecord>> ListAsync(
        ExecutionStatus? status,
        int limit,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyCollection<ExecutionRecord>> ListInScopeAsync(
        ExecutionStatus? status,
        int limit,
        IReadOnlyCollection<Guid> allowedAssetIds,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyCollection<Guid>> GetAssetScopeAsync(
        Guid executionId,
        CancellationToken cancellationToken = default);

    Task<bool> ScheduledOccurrenceExistsAsync(
        Guid configurationRevisionId,
        DateTimeOffset scheduledForUtc,
        IReadOnlyCollection<Guid> assetIds,
        CancellationToken cancellationToken = default);

    Task<bool> HasActiveAssetOverlapAsync(
        Guid logicInstanceId,
        IReadOnlyCollection<Guid> assetIds,
        CancellationToken cancellationToken = default);

    Task<ExecutionResultDisposition> ApplyCompletedAsync(
        Guid messageId,
        string consumer,
        Guid executionId,
        DateTimeOffset startedAtUtc,
        DateTimeOffset completedAtUtc,
        string resultCode,
        string? outputJson,
        CancellationToken cancellationToken = default);

    Task<ExecutionResultDisposition> ApplyFailedAsync(
        Guid messageId,
        string consumer,
        Guid executionId,
        DateTimeOffset startedAtUtc,
        DateTimeOffset failedAtUtc,
        string failureCode,
        CancellationToken cancellationToken = default);

    Task<ExecutionResultDisposition> ApplyFailedWithDiagnosticsAsync(Guid messageId, string consumer,
        Guid executionId, DateTimeOffset startedAtUtc, DateTimeOffset failedAtUtc, string failureCode,
        string? diagnosticsJson, CancellationToken cancellationToken = default) =>
        ApplyFailedAsync(messageId, consumer, executionId, startedAtUtc, failedAtUtc, failureCode, cancellationToken);
}
