using System.Data;
using Microsoft.EntityFrameworkCore;
using WellSiteAutoPilot.Application.Executions;
using WellSiteAutoPilot.Application.Security;
using WellSiteAutoPilot.Domain.Executions;
using WellSiteAutoPilot.Persistence.Security;

namespace WellSiteAutoPilot.Persistence.Executions;

public sealed class ExecutionHistoryReader(WellSiteAutoPilotDbContext db, TimeProvider clock) : IExecutionHistoryReader
{
    public async Task<IReadOnlyList<ExecutionRecord>> ListHistoryAuthorizedAsync(AccessSubject subject,
        Guid? assetId, Guid configuredLogicId, Guid? after, int limit, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(subject);
        if (limit is < 1 or > 501) throw new ArgumentOutOfRangeException(nameof(limit));
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, cancellationToken);
        var query = ScopedAccessQueries.Executions(db, subject.UserId, WellSitePermissions.ExecutionsRead, subject.Groups, clock.GetUtcNow())
            .Where(item => item.LogicInstanceId == configuredLogicId);
        if (assetId is { } asset) query = query.Where(item => db.ExecutionAssetScopes.Any(
            scope => scope.ExecutionId == item.Id && scope.AssetId == asset));
        if (after is { } cursor)
        {
            var previous = await query.SingleOrDefaultAsync(item => item.Id == cursor, cancellationToken);
            // An inaccessible cursor never reveals its existence or broadens the requested scope.
            if (previous is null) return [];
            query = query.Where(item => item.RequestedAtUtc < previous.RequestedAtUtc ||
                (item.RequestedAtUtc == previous.RequestedAtUtc && item.Id.CompareTo(previous.Id) > 0));
        }
        var entities = await query.OrderByDescending(item => item.RequestedAtUtc).ThenBy(item => item.Id)
            .Take(limit).ToArrayAsync(cancellationToken);
        var result = await ExecutionRepository.ToDomainWithAssetsAsync(db, entities, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return result;
    }

    public async Task<ConfiguredLogicCoverage> GetCoverageAuthorizedAsync(AccessSubject subject, Guid configuredLogicId,
        IReadOnlyCollection<Guid> memberAssetIds, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(subject);
        ArgumentNullException.ThrowIfNull(memberAssetIds);
        var members = memberAssetIds.Where(id => id != Guid.Empty).Distinct().ToArray();
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, cancellationToken);
        var now = clock.GetUtcNow();
        var visibleMembers = members.Length == 0
            ? []
            : await ScopedAccessQueries.Assets(db, subject.UserId, WellSitePermissions.AssetsRead, subject.Groups, now)
                .Where(asset => members.Contains(asset.Id)).Select(asset => asset.Id).ToArrayAsync(cancellationToken);
        // The same paired execution scope as history: a well's outcome is only counted from runs the caller may read.
        var executions = ScopedAccessQueries.Executions(db, subject.UserId, WellSitePermissions.ExecutionsRead, subject.Groups, now)
            .Where(item => item.LogicInstanceId == configuredLogicId);
        var latest = await db.ExecutionAssetScopes.AsNoTracking()
            .Where(scope => scope.LogicInstanceId == configuredLogicId)
            .Join(executions, scope => scope.ExecutionId, execution => execution.Id,
                (scope, execution) => new { scope.AssetId, execution.Id, execution.RequestedAtUtc })
            .GroupBy(row => row.AssetId)
            .Select(group => new
            {
                AssetId = group.Key,
                ExecutionId = group.OrderByDescending(row => row.RequestedAtUtc).ThenBy(row => row.Id)
                    .Select(row => row.Id).First()
            })
            .ToArrayAsync(cancellationToken);
        var ids = latest.Select(row => row.ExecutionId).Distinct().ToArray();
        var records = ids.Length == 0
            ? new Dictionary<Guid, ExecutionRecord>()
            : (await executions.Where(item => ids.Contains(item.Id)).ToArrayAsync(cancellationToken))
                .ToDictionary(item => item.Id, ExecutionRepository.ToDomain);
        await transaction.CommitAsync(cancellationToken);
        return new ConfiguredLogicCoverage(visibleMembers.ToHashSet(),
            latest.Where(row => records.ContainsKey(row.ExecutionId))
                .ToDictionary(row => row.AssetId, row => records[row.ExecutionId]));
    }
}
