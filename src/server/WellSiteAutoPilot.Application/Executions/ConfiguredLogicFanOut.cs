using WellSiteAutoPilot.Domain.Executions;

namespace WellSiteAutoPilot.Application.Executions;

/// <summary>One asset of a configuration that runs once per asset, and the latest run of it the caller may read.</summary>
public sealed record ConfiguredLogicAssetRun(Guid AssetId, ExecutionRecord? Latest);

/// <summary>
/// How a configuration that runs once per asset last went on each of its assets (ADR-017): counts over every member,
/// and the members the caller may read, failures first, so a page can name which wells need a person.
/// </summary>
public sealed record ConfiguredLogicFanOut(int MemberCount, int HealthyCount, int FailedCount, int PendingCount,
    IReadOnlyList<ConfiguredLogicAssetRun> Assets)
{
    /// <summary>At most this many assets are listed; the counts always cover every member.</summary>
    public const int MaxListedAssets = 50;

    private static readonly ExecutionStatus[] FailedStatuses =
        [ExecutionStatus.Failed, ExecutionStatus.TimedOut, ExecutionStatus.Cancelled];

    /// <summary>Tallies each member's latest run. A well the caller cannot see stays Pending and is never listed.</summary>
    public static ConfiguredLogicFanOut Summarize(IReadOnlyCollection<Guid> members, ConfiguredLogicCoverage coverage)
    {
        int healthy = 0, failed = 0, pending = 0;
        foreach (var assetId in members)
        {
            coverage.LatestByAsset.TryGetValue(assetId, out var latest);
            if (latest?.Status == ExecutionStatus.Completed) healthy++;
            else if (latest is not null && FailedStatuses.Contains(latest.Status)) failed++;
            else pending++;
        }
        var assets = members.Distinct().Where(coverage.VisibleMemberAssetIds.Contains)
            .Select(assetId => new ConfiguredLogicAssetRun(assetId, coverage.LatestByAsset.GetValueOrDefault(assetId)))
            .OrderBy(asset => Rank(asset.Latest))
            .ThenByDescending(asset => asset.Latest?.RequestedAtUtc)
            .ThenBy(asset => asset.AssetId)
            .Take(MaxListedAssets)
            .ToArray();
        return new ConfiguredLogicFanOut(members.Count, healthy, failed, pending, assets);
    }

    private static int Rank(ExecutionRecord? latest) => latest switch
    {
        { Status: var status } when FailedStatuses.Contains(status) => 0,
        { Status: ExecutionStatus.Completed } => 2,
        _ => 1,
    };
}
