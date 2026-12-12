namespace WellSiteAutoPilot.Persistence.Scheduling;

/// <summary>Single-row deployment setting storing the admin-editable Scheduler read-authority override (ADR-010).</summary>
public sealed class SchedulerReadAuthoritySettingEntity
{
    public const string SingletonKey = "scheduler-read-authority";

    public string Key { get; set; } = SingletonKey;
    public Guid? ServicePrincipalUserId { get; set; }
    public DateTimeOffset UpdatedAtUtc { get; set; }
    public Guid? UpdatedByUserId { get; set; }
}
