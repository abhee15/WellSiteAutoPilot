using WellSiteAutoPilot.Failures;
using WellSiteAutoPilot.Integration.Contracts.Providers;

namespace WellSiteAutoPilot.Application.Logic;

/// <summary>
/// The History input contract and its reduction: the last WindowMinutes of one provider quantity become one number.
/// The reduction is adapter-neutral and deterministic, and refuses (rather than guesses) when the window cannot be trusted.
/// </summary>
public static class HistoryAggregation
{
    public const int MinimumWindowMinutes = 5;
    public const int MaximumWindowMinutes = 10080;
    public static readonly IReadOnlyList<string> Aggregations = ["last", "min", "max", "average", "sum", "count"];

    public static bool IsValidDeclaration(int? windowMinutes, string? aggregation) =>
        windowMinutes is >= MinimumWindowMinutes and <= MaximumWindowMinutes &&
        aggregation is not null && Aggregations.Contains(aggregation, StringComparer.Ordinal);

    /// <summary>The [start, end) window ending now, on whole seconds because the provider routes refuse fractional bounds.</summary>
    public static (DateTimeOffset StartUtc, DateTimeOffset EndUtc) Window(DateTimeOffset now, int windowMinutes)
    {
        var end = new DateTimeOffset(now.UtcDateTime.Ticks - now.UtcDateTime.Ticks % TimeSpan.TicksPerSecond, TimeSpan.Zero);
        return (end.AddMinutes(-windowMinutes), end);
    }

    /// <summary>
    /// One value from a raw history window. Its timestamp is the newest sample used, its quality the weakest sample's
    /// (a provider that reports no quality yields Uncertain), so the usual age and quality checks apply to it unchanged.
    /// </summary>
    public static EngineeringValue Reduce(HistoricalReadResult window, string quantity, string aggregation, DateTimeOffset retrievedAtUtc)
    {
        ArgumentNullException.ThrowIfNull(window);
        if (window.Truncated) throw Failure("EXECUTION_INPUT_HISTORY_TRUNCATED");
        if (window.Samples.Count == 0) throw Failure("EXECUTION_INPUT_HISTORY_EMPTY");
        if (window.Samples.Any(sample => sample.Value is null || sample.StructuredValue is not null || sample.Quantity != quantity))
            throw Failure("EXECUTION_INPUT_SHAPE_UNSUPPORTED");
        var unit = window.Samples[0].Unit;
        if (window.Samples.Any(sample => sample.Unit != unit)) throw Failure("EXECUTION_INPUT_UNIT_MISMATCH");

        var ordered = window.Samples.OrderBy(sample => sample.TimestampUtc).ToArray();
        var newest = ordered[^1];
        var values = ordered.Select(sample => sample.Value!.Value).ToArray();
        decimal result;
        try
        {
            result = aggregation switch
            {
                "last" => newest.Value!.Value,
                "min" => values.Min(),
                "max" => values.Max(),
                "average" => values.Sum() / values.Length,
                "sum" => values.Sum(),
                "count" => values.Length,
                _ => throw Failure("EXECUTION_INPUT_HISTORY_AGGREGATION_INVALID")
            };
        }
        catch (OverflowException)
        {
            throw Failure("EXECUTION_INPUT_HISTORY_OVERFLOW");
        }
        return new(quantity, result, aggregation == "count" ? "count" : unit, newest.TimestampUtc, WeakestQuality(ordered),
            window.Source, retrievedAtUtc, newest.TimestampKind);
    }

    private static string WeakestQuality(IEnumerable<EngineeringValue> samples)
    {
        var quality = "Good";
        foreach (var sample in samples)
        {
            if (string.Equals(sample.Quality, "Good", StringComparison.OrdinalIgnoreCase)) continue;
            if (string.Equals(sample.Quality, "Uncertain", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(sample.Quality, "Unknown", StringComparison.OrdinalIgnoreCase)) quality = "Uncertain";
            else return "Bad";
        }
        return quality;
    }

    private static WellSiteAutoPilotException Failure(string code) => new(code, FailureKind.Validation,
        "The history window could not be reduced to one value.");
}
