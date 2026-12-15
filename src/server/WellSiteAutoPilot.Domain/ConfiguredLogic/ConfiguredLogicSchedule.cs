namespace WellSiteAutoPilot.Domain.ConfiguredLogic;

public sealed record ConfiguredLogicSchedule(
    bool Enabled,
    int CadenceSeconds,
    DateTimeOffset StartAtUtc,
    string TimeZoneId)
{
    public ConfiguredLogicRecurrence? Recurrence { get; init; }
    public DateTimeOffset? EndAtUtc { get; init; }
    public DateTimeOffset? ResumeAfterUtc { get; init; }
}

public sealed record ConfiguredLogicRecurrence(int Every, string Unit, bool SkipMissingMonthDay = false)
{
    /// <summary>
    /// A recurrence from the nullable Every/Unit pair every request contract uses, or null when both are absent.
    /// Shared by every caller that turns such a request into a schedule, so "no unit means no recurrence" is decided
    /// once.
    /// </summary>
    public static ConfiguredLogicRecurrence? From(int? every, string? unit, bool skipMissingMonthDay) =>
        unit is null && every is null ? null : new ConfiguredLogicRecurrence(every ?? 0, unit ?? "", skipMissingMonthDay);
}
