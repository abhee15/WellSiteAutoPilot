using WellSiteAutoPilot.Application.Security;
using WellSiteAutoPilot.Domain.Executions;

namespace WellSiteAutoPilot.Application.Executions;

public interface IExecutionHistoryReader
{
    /// <summary>Authorized keyset history for a configuration, optionally narrowed to a pinned Asset scope.</summary>
    Task<IReadOnlyList<ExecutionRecord>> ListHistoryAuthorizedAsync(AccessSubject subject, Guid? assetId,
        Guid configuredLogicId, Guid? after, int limit, CancellationToken cancellationToken);

    /// <summary>
    /// A configuration's per-well coverage for its fan-out summary, read in a fixed number of queries however
    /// many wells it covers. <see cref="ConfiguredLogicCoverage.LatestByAsset"/> holds the latest execution the
    /// caller may read for each well this configuration has run on. <see cref="ConfiguredLogicCoverage.VisibleMemberAssetIds"/>
    /// is the subset of <paramref name="memberAssetIds"/> the caller may read as Assets, so a summary never names a
    /// well the caller cannot see.
    /// </summary>
    Task<ConfiguredLogicCoverage> GetCoverageAuthorizedAsync(AccessSubject subject, Guid configuredLogicId,
        IReadOnlyCollection<Guid> memberAssetIds, CancellationToken cancellationToken);
}

/// <summary>See <see cref="IExecutionHistoryReader.GetCoverageAuthorizedAsync"/>.</summary>
public sealed record ConfiguredLogicCoverage(
    IReadOnlySet<Guid> VisibleMemberAssetIds,
    IReadOnlyDictionary<Guid, ExecutionRecord> LatestByAsset);
