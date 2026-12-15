using WellSiteAutoPilot.Application.Scheduling;
using WellSiteAutoPilot.Domain.ConfiguredLogic;

/// <summary>
/// Pure checks for ConfiguredLogicScheduleControlService.ApplyFrequencyChange: a live frequency change keeps a
/// calendar schedule's anchor when both the old and new frequency are calendar-based, and otherwise matches the
/// plain-interval reset the service has always made.
/// </summary>
internal static class FrequencyChangeChecks
{
    public static void Run()
    {
        var anchor = DateTimeOffset.Parse("2027-01-31T14:00:00Z", System.Globalization.CultureInfo.InvariantCulture);
        var now = DateTimeOffset.Parse("2027-03-10T09:00:00Z", System.Globalization.CultureInfo.InvariantCulture);
        var monthly = new ConfiguredLogicSchedule(true, 1 * 2419200, anchor, "America/Chicago") { Recurrence = new(1, "Months") };

        // Calendar to calendar (interval change only): the original anchor, not "now", is kept.
        var toBimonthly = ConfiguredLogicScheduleControlService.ApplyFrequencyChange(
            monthly, 2 * 2419200, new ConfiguredLogicRecurrence(2, "Months"), null, now);
        Require(toBimonthly.StartAtUtc == anchor, "Calendar-to-calendar keeps the original anchor");
        Require(toBimonthly.Recurrence == new ConfiguredLogicRecurrence(2, "Months"), "Calendar-to-calendar applies the new recurrence");

        // Calendar to calendar while paused: the anchor is kept regardless (paused never resets on this path either).
        var pausedMonthly = monthly with { Enabled = false };
        var pausedToWeekly = ConfiguredLogicScheduleControlService.ApplyFrequencyChange(
            pausedMonthly, 604800, new ConfiguredLogicRecurrence(1, "Weeks"), null, now);
        Require(pausedToWeekly.StartAtUtc == anchor, "Paused calendar-to-calendar keeps the original anchor");

        // Calendar to plain interval: no calendar anchor remains meaningful, so an enabled schedule resets to now.
        var toPlainInterval = ConfiguredLogicScheduleControlService.ApplyFrequencyChange(monthly, 60, null, null, now);
        Require(toPlainInterval.StartAtUtc == now.AddSeconds(60), "Leaving calendar resets the anchor to now, enabled");
        Require(toPlainInterval.Recurrence is null, "Leaving calendar clears the recurrence");

        // Plain interval to plain interval, enabled: unchanged precedent -- reset to now plus the new cadence.
        var plain = new ConfiguredLogicSchedule(true, 300, anchor, "UTC");
        var fasterPlain = ConfiguredLogicScheduleControlService.ApplyFrequencyChange(plain, 60, null, null, now);
        Require(fasterPlain.StartAtUtc == now.AddSeconds(60), "Plain-to-plain enabled still resets to now");

        // Plain interval to plain interval, paused: the anchor is left alone; resuming sets it later.
        var pausedPlain = plain with { Enabled = false };
        var pausedFasterPlain = ConfiguredLogicScheduleControlService.ApplyFrequencyChange(pausedPlain, 60, null, null, now);
        Require(pausedFasterPlain.StartAtUtc == anchor, "Plain-to-plain paused keeps the anchor until resumed");

        // Plain interval to calendar, enabled, for the first time: no prior calendar anchor exists, so this also
        // resets to now plus the new cadence, same as any other enabled change -- consistent with Resume's own
        // precedent of only preserving an anchor once a schedule is already calendar-based.
        var toCalendarFirstTime = ConfiguredLogicScheduleControlService.ApplyFrequencyChange(
            plain, 2419200, new ConfiguredLogicRecurrence(1, "Months"), null, now);
        Require(toCalendarFirstTime.StartAtUtc == now.AddSeconds(2419200), "Entering calendar for the first time resets to now");

        // An end date can be set or cleared independently of the recurrence kind.
        var withEnd = ConfiguredLogicScheduleControlService.ApplyFrequencyChange(
            monthly, monthly.CadenceSeconds, monthly.Recurrence, anchor.AddMonths(6), now);
        Require(withEnd.EndAtUtc == anchor.AddMonths(6), "An end date is applied");
        Require(withEnd.StartAtUtc == anchor, "Setting only an end date keeps the calendar anchor");

        // The result must still satisfy ScheduleOccurrences' own validation (cadence must match every*unit, etc.).
        ScheduleOccurrences.Validate(toBimonthly);
        ScheduleOccurrences.Validate(toPlainInterval);
        ScheduleOccurrences.Validate(withEnd);
    }

    private static void Require(bool condition, string name)
    {
        if (!condition) throw new InvalidOperationException(name);
    }
}
