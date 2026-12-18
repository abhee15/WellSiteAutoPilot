using WellSiteAutoPilot.Application.Connections;
using WellSiteAutoPilot.Integration.Contracts.Providers;

namespace WellSiteAutoPilot.Application.Logic;

public interface IGuidedHistoryGateway
{
    Task<HistoricalReadResult> ReadAsync(ConnectionRecord connection, AdapterOperationDescriptor operation, HistoricalReadRequest read,
        CancellationToken cancellationToken = default);

    Task<ForeSiteDailyAverageResult> ReadProductionDaysAsync(ConnectionRecord connection, AdapterOperationDescriptor operation,
        ForeSiteDailyAverageRequest read, CancellationToken cancellationToken = default);

    Task<LatestWellTestResult> ReadLatestWellTestAsync(ConnectionRecord connection, AdapterOperationDescriptor operation,
        LatestWellTestReadRequest read, CancellationToken cancellationToken = default);

    Task<AdapterPointCatalogResult> ReadPointCatalogAsync(ConnectionRecord connection, AdapterOperationDescriptor operation,
        AdapterPointCatalogRequest read, CancellationToken cancellationToken = default);

    /// <summary>
    /// The current values of several named readings of one object, from any adapter with a current read. Returns null when
    /// the connection's adapter serves no current reads, so callers must not treat null as "no values".
    /// </summary>
    Task<AdapterCurrentSnapshot?> ReadCurrentSnapshotAsync(ConnectionRecord connection, string externalId, string resourceKind,
        IReadOnlyList<string> quantities, CancellationToken cancellationToken = default);

    /// <summary>
    /// Live per-asset ForeSite applicability discovery (AvailableQuantities). Returns null when the connection's
    /// adapter does not register this read, so callers must not treat null as "nothing applicable".
    /// </summary>
    Task<ForeSiteApplicableQuantitiesResult?> ReadApplicableQuantitiesAsync(ConnectionRecord connection,
        AdapterOperationDescriptor operation, string externalId, CancellationToken cancellationToken = default);
}
