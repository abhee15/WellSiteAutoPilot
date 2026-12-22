using WellSiteAutoPilot.Failures;
using WellSiteAutoPilot.Integration.Contracts.Providers;
using WellSiteAutoPilot.ModuleSdk.Rules;

namespace WellSiteAutoPilot.Application.Logic;

/// <summary>
/// The History input contract and its reduction: the last WindowMinutes of one provider quantity become one number.
/// The reduction is adapter-neutral and deterministic, and refuses (rather than guesses) when the window cannot be trusted.
/// </summary>
public static class HistoryAggregation
{
    public const int MinimumWindowMinutes = 5;
    public const int MaximumWindowMinutes = 10080;
    public const int DefaultMinimumSamples = 3;
    public const int DefaultMinimumCoveragePercent = 50;
    public const int MaximumWhereLength = 200;
    public static readonly IReadOnlyList<string> Aggregations = ["last", "min", "max", "average", "sum", "count"];
    public static readonly IReadOnlyList<string> FilterableAggregations = ["min", "max", "average"];

    /// <summary>What a filter may read: the value of each sample, as "value".</summary>
    public static readonly IReadOnlyDictionary<string, RuleValueKind> FilterKinds =
        new Dictionary<string, RuleValueKind>(StringComparer.Ordinal) { ["value"] = RuleValueKind.Number };

    /// <summary>
    /// The units a setting that chooses a history window may be declared in, and the minutes in one of each. A run converts
    /// the setting's value with them, so unlike other units these are not just labels. A window setting declared with no
    /// unit is in minutes, as every window setting was before hours were allowed.
    /// </summary>
    public static readonly IReadOnlyDictionary<string, int> WindowSettingUnits =
        new Dictionary<string, int>(StringComparer.Ordinal) { ["min"] = 1, ["h"] = 60 };

    /// <summary>The unit a window setting's value is in: its own when it is one of <see cref="WindowSettingUnits"/>, minutes when it has none, and null otherwise.</summary>
    public static string? WindowSettingUnit(string? declared) =>
        string.IsNullOrWhiteSpace(declared) ? "min" : WindowSettingUnits.ContainsKey(declared) ? declared : null;

    /// <summary>
    /// The window a window setting's value gives: the value in its unit (minutes when none is named), as a whole number of
    /// minutes within the supported window. False when the unit is not a window unit, or the window is out of range or not whole minutes.
    /// </summary>
    public static bool TryWindowMinutes(decimal value, string? unit, out int minutes)
    {
        minutes = 0;
        if (WindowSettingUnit(unit) is not { } known) return false;
        decimal total;
        try
        {
            total = value * WindowSettingUnits[known];
        }
        catch (OverflowException)
        {
            return false;
        }
        if (total != decimal.Truncate(total) || total is < MinimumWindowMinutes or > MaximumWindowMinutes) return false;
        minutes = (int)total;
        return true;
    }

    /// <summary>
    /// A declaration names its window in minutes, or the setting that chooses it (WindowMinutesFrom, resolved before a run),
    /// and an aggregation. With a setting, WindowMinutes, when given, is the window used when no value is set for it (an
    /// executable manifest states the setting's default there), and WindowSettingUnit names the unit the setting is in.
    /// A Where filter keeps the samples it is true for, and applies to min, max and average only.
    /// </summary>
    public static bool IsValidDeclaration(int? windowMinutes, string? aggregation, int? minimumSamples = null,
        int? minimumCoveragePercent = null, string? windowMinutesFrom = null, string? where = null, string? windowSettingUnit = null) =>
        (windowMinutesFrom is null
            ? windowMinutes is >= MinimumWindowMinutes and <= MaximumWindowMinutes && windowSettingUnit is null
            : !string.IsNullOrWhiteSpace(windowMinutesFrom) && windowMinutes is null or >= MinimumWindowMinutes and <= MaximumWindowMinutes &&
              (windowSettingUnit is null || WindowSettingUnits.ContainsKey(windowSettingUnit))) &&
        aggregation is not null && Aggregations.Contains(aggregation, StringComparer.Ordinal) &&
        minimumSamples is null or >= 1 and <= HistoryPaging.MaximumSamples &&
        minimumCoveragePercent is null or >= 1 and <= 100 &&
        (where is null || IsValidFilter(where, aggregation));

    private static bool IsValidFilter(string where, string aggregation)
    {
        if (where.Length is 0 or > MaximumWhereLength || !FilterableAggregations.Contains(aggregation, StringComparer.Ordinal))
            return false;
        try
        {
            return Rules.RuleEvaluator.Check(Rules.RuleExpressionParser.Parse(where), FilterKinds) == RuleValueKind.Boolean;
        }
        catch (RuleExpressionException)
        {
            return false;
        }
    }

    /// <summary>The [start, end) window ending at the as-of instant, on whole seconds because the provider routes refuse fractional bounds.</summary>
    public static (DateTimeOffset StartUtc, DateTimeOffset EndUtc) Window(DateTimeOffset asOf, int windowMinutes)
    {
        var end = new DateTimeOffset(asOf.UtcDateTime.Ticks - asOf.UtcDateTime.Ticks % TimeSpan.TicksPerSecond, TimeSpan.Zero);
        return (end.AddMinutes(-windowMinutes), end);
    }

    /// <summary>
    /// One value from a raw history window. Samples the source marked bad are left out and counted. Its timestamp is the
    /// newest sample used and its quality Good only when every sample used was (an unreported quality yields Uncertain),
    /// so the usual age and quality checks apply to it unchanged. A window with too few samples, or whose first sample
    /// leaves too little of it covered, is refused rather than averaged. The average is time-weighted: a trended value
    /// holds until the next sample (or the window end), so irregular sampling does not tilt it. Sum and count are over samples.
    /// </summary>
    public static EngineeringValue Reduce(HistoricalReadResult window, string quantity, string aggregation, DateTimeOffset retrievedAtUtc,
        int? minimumSamples = null, int? minimumCoveragePercent = null, string? where = null)
    {
        ArgumentNullException.ThrowIfNull(window);
        if (window.Truncated) throw Failure("EXECUTION_INPUT_HISTORY_TRUNCATED");
        if (window.Samples.Count == 0) throw Failure("EXECUTION_INPUT_HISTORY_EMPTY");
        if (window.Samples.Any(sample => sample.Value is null || sample.StructuredValue is not null || sample.Quantity != quantity))
            throw Failure("EXECUTION_INPUT_SHAPE_UNSUPPORTED");
        var unit = window.Samples[0].Unit;
        if (window.Samples.Any(sample => sample.Unit != unit)) throw Failure("EXECUTION_INPUT_UNIT_MISMATCH");

        var ordered = window.Samples.OrderBy(sample => sample.TimestampUtc).ThenBy(sample => sample.Value).ToArray();
        var usable = ordered.Where(sample => !IsBad(sample)).ToArray();
        var badTimes = ordered.Where(IsBad).Select(sample => sample.TimestampUtc).ToArray();
        var excluded = badTimes.Length;
        if (where is not null)
        {
            var filter = Rules.RuleExpressionParser.Parse(where);
            usable = usable.Where(sample => Rules.RuleEvaluator.Evaluate(filter,
                new Dictionary<string, RuleValue> { ["value"] = RuleValue.OfNumber(sample.Value!.Value) }).Boolean).ToArray();
            if (usable.Length == 0) throw Failure("EXECUTION_INPUT_HISTORY_EMPTY");
        }
        if (usable.Length < (minimumSamples ?? DefaultMinimumSamples)) throw Failure("EXECUTION_INPUT_HISTORY_SPARSE");
        var holds = Holds(usable, badTimes, window.EndUtc);
        var covered = TimeSpan.FromTicks(holds.Sum());
        if (covered.Ticks * 100 < (window.EndUtc - window.StartUtc).Ticks * (minimumCoveragePercent ?? DefaultMinimumCoveragePercent))
            throw Failure("EXECUTION_INPUT_HISTORY_COVERAGE_LOW");

        var newest = usable[^1];
        var values = usable.Select(sample => sample.Value!.Value).ToArray();
        decimal result;
        try
        {
            result = aggregation switch
            {
                "last" => newest.Value!.Value,
                "min" => values.Min(),
                "max" => values.Max(),
                "average" => where is null ? TimeWeightedAverage(usable, holds) : values.Average(),
                "sum" => values.Sum(),
                "count" => values.Length,
                _ => throw Failure("EXECUTION_INPUT_HISTORY_AGGREGATION_INVALID")
            };
        }
        catch (OverflowException)
        {
            throw Failure("EXECUTION_INPUT_HISTORY_OVERFLOW");
        }
        return new(quantity, result, aggregation == "count" ? "count" : unit, newest.TimestampUtc,
            usable.All(sample => string.Equals(sample.Quality, "Good", StringComparison.OrdinalIgnoreCase)) ? "Good" : "Uncertain",
            window.Source, retrievedAtUtc, newest.TimestampKind)
        {
            History = new(window.StartUtc, window.EndUtc, usable.Length, excluded,
                (int)covered.TotalSeconds, usable[0].TimestampUtc, newest.TimestampUtc)
        };
    }

    /// <summary>
    /// How long each usable sample is trusted to hold: until the next usable sample or the window end, but never across a
    /// sample the source marked bad, so a stretch of bad data is not counted as covered or averaged as if it were steady.
    /// </summary>
    private static long[] Holds(EngineeringValue[] usable, DateTimeOffset[] badTimes, DateTimeOffset end)
    {
        var holds = new long[usable.Length];
        for (var index = 0; index < usable.Length; index++)
        {
            var until = index + 1 < usable.Length ? usable[index + 1].TimestampUtc : end;
            var bad = badTimes.Where(time => time > usable[index].TimestampUtc && time < until).DefaultIfEmpty(until).Min();
            holds[index] = (bad - usable[index].TimestampUtc).Ticks;
        }
        return holds;
    }

    private static decimal TimeWeightedAverage(EngineeringValue[] samples, long[] holds)
    {
        var weighted = 0m;
        for (var index = 0; index < samples.Length; index++) weighted += samples[index].Value!.Value * holds[index];
        return weighted / holds.Sum();
    }
    private static bool IsBad(EngineeringValue sample) =>
        !(string.Equals(sample.Quality, "Good", StringComparison.OrdinalIgnoreCase) ||
          string.Equals(sample.Quality, "Uncertain", StringComparison.OrdinalIgnoreCase) ||
          string.Equals(sample.Quality, "Unknown", StringComparison.OrdinalIgnoreCase));

    private static WellSiteAutoPilotException Failure(string code) => new(code, FailureKind.Validation,
        "The history window could not be reduced to one value.");
}
