using WellSiteAutoPilot.Application.Executions;
using WellSiteAutoPilot.Domain.Executions;

/// <summary>
/// Pure, DB-free checks of a configuration's per-asset summary (ADR-017): counts cover every member, the listed assets
/// are only those the caller may read, failures come first, and a member with no run yet is listed with none.
/// </summary>
internal static class ConfiguredLogicFanOutChecks
{
    public static void Run()
    {
        var logic = Guid.NewGuid();
        var at = new DateTimeOffset(2026, 12, 31, 12, 0, 0, TimeSpan.Zero);
        ExecutionRecord Run(Guid asset, ExecutionStatus status, int minutesAgo) => new(Guid.NewGuid(), logic,
            "weatherford.fan", "1.0.0", Guid.NewGuid(), asset, null, null, ExecutionMode.Shadow, status, "ci",
            at.AddMinutes(-minutesAgo));
        Guid healthy = Guid.NewGuid(), failed = Guid.NewGuid(), timedOut = Guid.NewGuid(), running = Guid.NewGuid(),
            unseen = Guid.NewGuid(), hidden = Guid.NewGuid();
        var members = new[] { healthy, failed, timedOut, running, unseen, hidden };
        var coverage = new ConfiguredLogicCoverage(
            new HashSet<Guid> { healthy, failed, timedOut, running, unseen },
            new Dictionary<Guid, ExecutionRecord>
            {
                [healthy] = Run(healthy, ExecutionStatus.Completed, 1),
                [failed] = Run(failed, ExecutionStatus.Failed, 5),
                [timedOut] = Run(timedOut, ExecutionStatus.TimedOut, 2),
                [running] = Run(running, ExecutionStatus.Running, 1),
            });

        var summary = ConfiguredLogicFanOut.Summarize(members, coverage);
        Require(summary is { MemberCount: 6, HealthyCount: 1, FailedCount: 2, PendingCount: 3 },
            "The per-asset counts must cover every member, an unreadable or unrun one as pending.");
        Require(summary.Assets.Select(asset => asset.AssetId).SequenceEqual([timedOut, failed, running, unseen, healthy]),
            "Listed assets must be failures first (newest first), then pending, then healthy.");
        Require(!summary.Assets.Any(asset => asset.AssetId == hidden),
            "An asset the caller may not read must never be listed.");
        Require(summary.Assets.Single(asset => asset.AssetId == unseen).Latest is null,
            "A readable asset that has not run yet is listed with no run.");

        var many = Enumerable.Range(0, ConfiguredLogicFanOut.MaxListedAssets + 5).Select(_ => Guid.NewGuid()).ToArray();
        var capped = ConfiguredLogicFanOut.Summarize(many,
            new ConfiguredLogicCoverage(many.ToHashSet(), new Dictionary<Guid, ExecutionRecord>()));
        Require(capped.MemberCount == many.Length && capped.Assets.Count == ConfiguredLogicFanOut.MaxListedAssets,
            "A large View lists a bounded number of assets while its counts still cover every member.");
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
