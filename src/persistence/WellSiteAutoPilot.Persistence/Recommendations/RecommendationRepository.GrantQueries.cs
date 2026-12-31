using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using WellSiteAutoPilot.Application.Recommendations;
using WellSiteAutoPilot.Application.Security;
using WellSiteAutoPilot.Domain.Recommendations;
using WellSiteAutoPilot.Persistence.Security;

namespace WellSiteAutoPilot.Persistence.Recommendations;

public sealed partial class RecommendationRepository
{
    public async Task<RecommendationRecord?> GetAuthorizedAsync(AccessSubject subject, Guid id,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(subject);
        var entity = await ScopedAccessQueries.Recommendations(dbContext, subject.UserId, WellSitePermissions.RecommendationsRead,
            subject.Groups, (clock ?? TimeProvider.System).GetUtcNow())
            .SingleOrDefaultAsync(recommendation => recommendation.Id == id, cancellationToken);
        return entity is null ? null : ToDomain(entity);
    }

    public async Task<IReadOnlyCollection<RecommendationRecord>> ListAuthorizedAsync(AccessSubject subject,
        RecommendationStatus? status, int limit, Guid? configuredLogicId = null, Guid? assetId = null, Guid? executionId = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(subject);
        if (limit is < 1 or > 100) throw new ArgumentOutOfRangeException(nameof(limit));
        var query = ScopedAccessQueries.Recommendations(dbContext, subject.UserId, WellSitePermissions.RecommendationsRead,
            subject.Groups, (clock ?? TimeProvider.System).GetUtcNow());
        if (status is { } value) query = query.Where(recommendation => recommendation.Status == value.ToString());
        if (configuredLogicId is { } logic) query = query.Where(recommendation => recommendation.ConfiguredLogicId == logic);
        if (assetId is { } asset) query = query.Where(recommendation => recommendation.AssetId == asset);
        if (executionId is { } execution) query = query.Where(recommendation => recommendation.ExecutionId == execution);
        return (await query.OrderByDescending(recommendation => recommendation.CreatedAtUtc).ThenByDescending(recommendation => recommendation.Id)
            .Take(limit).ToArrayAsync(cancellationToken)).Select(ToDomain).ToArray();
    }

    public async Task<RecommendationCounts> CountAuthorizedAsync(AccessSubject subject, TimeSpan maximumApprovalAge,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(subject);
        var now = (clock ?? TimeProvider.System).GetUtcNow();
        var query = ScopedAccessQueries.Recommendations(dbContext, subject.UserId, WellSitePermissions.RecommendationsRead,
            subject.Groups, now);
        // Same vocabulary as the operator inbox: Created/Pending wait for a decision (or have expired), an approval that
        // still waits for a person to execute it is open work, and the rest are decided.
        var pending = new[] { nameof(RecommendationStatus.Created), nameof(RecommendationStatus.Pending) };
        var decided = new[] { nameof(RecommendationStatus.Approved), nameof(RecommendationStatus.Rejected), nameof(RecommendationStatus.Executed) };
        var awaiting = await query.CountAsync(item => pending.Contains(item.Status)
            && (item.ExpiresAtUtc == null || item.ExpiresAtUtc > now), cancellationToken);
        var expired = await query.CountAsync(item => pending.Contains(item.Status)
            && item.ExpiresAtUtc != null && item.ExpiresAtUtc <= now, cancellationToken);
        var ready = await query.CountAsync(ReadyToExecuteFilter(now, maximumApprovalAge), cancellationToken);
        // A ready approval is one of the Approved rows, so it is taken out of the decided total rather than counted twice.
        var done = await query.CountAsync(item => decided.Contains(item.Status), cancellationToken) - ready;
        return new RecommendationCounts(awaiting, expired, done, ready);
    }

    /// <summary>
    /// <see cref="RecommendationExecutionReadiness.IsReadyToExecute"/> as SQL. The recommendation persistence checks hold
    /// the two to the same answer on every case, so the totals cannot drift from what the list marks.
    /// </summary>
    public static Expression<Func<RecommendationEntity, bool>> ReadyToExecuteFilter(DateTimeOffset now, TimeSpan maximumApprovalAge)
    {
        var approved = nameof(RecommendationStatus.Approved);
        var freshSince = now - maximumApprovalAge;
        return item => item.Status == approved
            && item.ControlActionId == null
            && item.Command != RecommendationCommands.Advisory
            && item.DecisionBy != null && item.DecisionBy.Trim() != ""
            && !item.DecisionBy.StartsWith(RecommendationExecutionReadiness.SystemActorPrefix)
            && (item.ExpiresAtUtc == null || item.ExpiresAtUtc > now)
            && item.CreatedAtUtc >= freshSince;
    }
}
