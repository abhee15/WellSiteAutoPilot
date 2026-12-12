using System.Data;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using WellSiteAutoPilot.Application.Scheduling;
using WellSiteAutoPilot.Persistence.Audit;

namespace WellSiteAutoPilot.Persistence.Scheduling;

public sealed class SchedulerReadAuthoritySettingRepository(WellSiteAutoPilotDbContext dbContext, TimeProvider timeProvider)
    : ISchedulerReadAuthoritySettingRepository
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public async Task<SchedulerReadAuthoritySetting?> GetAsync(CancellationToken cancellationToken = default)
    {
        var row = await dbContext.SchedulerReadAuthoritySettings.AsNoTracking()
            .SingleOrDefaultAsync(item => item.Key == SchedulerReadAuthoritySettingEntity.SingletonKey, cancellationToken);
        return row is null ? null : new SchedulerReadAuthoritySetting(row.ServicePrincipalUserId, row.UpdatedAtUtc, row.UpdatedByUserId);
    }

    public async Task SetAsync(Guid? servicePrincipalUserId, Guid changedByUserId, string changedByIdentity,
        CancellationToken cancellationToken = default)
    {
        var nowUtc = timeProvider.GetUtcNow();
        await using var transaction = await dbContext.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);
        var row = await dbContext.SchedulerReadAuthoritySettings
            .SingleOrDefaultAsync(item => item.Key == SchedulerReadAuthoritySettingEntity.SingletonKey, cancellationToken);
        var previousPrincipalId = row?.ServicePrincipalUserId;
        if (row is null)
        {
            row = new SchedulerReadAuthoritySettingEntity();
            dbContext.SchedulerReadAuthoritySettings.Add(row);
        }
        row.ServicePrincipalUserId = servicePrincipalUserId;
        row.UpdatedAtUtc = nowUtc;
        row.UpdatedByUserId = changedByUserId;
        dbContext.AuditEvents.Add(new AuditEventEntity
        {
            Id = Guid.NewGuid(),
            OccurredAtUtc = nowUtc.ToUniversalTime(),
            ActorUserId = changedByUserId,
            ActorIdentity = changedByIdentity,
            Action = "settings.scheduler-read-authority.changed",
            TargetType = "deployment-setting",
            TargetId = SchedulerReadAuthoritySettingEntity.SingletonKey,
            DetailsJson = JsonSerializer.Serialize(
                new { PreviousPrincipalId = previousPrincipalId, NewPrincipalId = servicePrincipalUserId }, Json)
        });
        await dbContext.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }
}
