using WellSiteAutoPilot.Failures;

namespace WellSiteAutoPilot.Integration.CygNet.Adapter;

/// <summary>What a few sample reads say about a connection's points. <see cref="Broken"/> lists mapped quantities whose point is on none of the sampled facilities.</summary>
public sealed record CygNetFreshnessReport(string Summary, TimeSpan? Oldest, IReadOnlyList<string> Broken);

/// <summary>
/// Samples current values on a few facilities so a connection test or discovery can say how old the data is and
/// whether the mapped points exist. Demo and idle CygNet services hold values that are years old; a module's
/// maximumAgeSeconds must allow for that, and this makes it visible before a run fails on it.
/// </summary>
public static class CygNetFreshness
{
    public const int FacilitiesSampled = 3;
    public static readonly TimeSpan Budget = TimeSpan.FromSeconds(4);

    /// <summary>
    /// The readings a connection backs with a point without any mapping: the same four the provider defaults (PumpFillage,
    /// CasingPressure, TubingPressure, RodLoad). Any other quantity is a point name the module chose, checked when it is bound.
    /// </summary>
    private static readonly string[] DefaultMapped = ["CasingPressure", "PumpFillage", "RodLoad", "TubingPressure"];

    /// <summary>What the connection itself claims to read: its default points and every point it maps explicitly.</summary>
    public static IReadOnlyList<string> Claimed(CygNetConnection connection) =>
        [.. DefaultMapped.Concat(connection.PointMap?.Keys ?? []).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)];

    /// <summary>Evenly spaced picks so the sample is not just the first few ids.</summary>
    public static IReadOnlyList<CygNetFacilityTag> Pick(IReadOnlyList<CygNetFacilityTag> ids, int count = FacilitiesSampled)
    {
        if (ids.Count <= count) return ids;
        return Enumerable.Range(0, count).Select(i => ids[i * (ids.Count - 1) / (count - 1)]).Distinct().ToArray();
    }

    /// <summary>Returns null when nothing could be sampled (no facilities, or the budget passed before any read).</summary>
    public static async Task<CygNetFreshnessReport?> SampleAsync(
        ICygNetClient client, CygNetConnection connection, IReadOnlyList<CygNetFacilityTag> facilityIds, TimeProvider clock,
        CancellationToken cancellationToken)
    {
        if (facilityIds.Count == 0) return null;
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        budget.CancelAfter(Budget);
        var ages = new Dictionary<string, List<TimeSpan>>(StringComparer.Ordinal);
        var missing = new Dictionary<string, int>(StringComparer.Ordinal);
        var empty = new Dictionary<string, int>(StringComparer.Ordinal);
        var sampled = 0;
        var claimed = Claimed(connection);
        foreach (var quantity in claimed)
        {
            foreach (var id in facilityIds)
            {
                try
                {
                    var value = await client.ReadCurrentAsync(connection, id, quantity, budget.Token);
                    sampled++;
                    (ages.TryGetValue(quantity, out var list) ? list : ages[quantity] = []).Add(clock.GetUtcNow() - value.TimestampUtc);
                }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                {
                    return Build(claimed, ages, missing, empty, facilityIds.Count, sampled, partial: true);
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception error)
                {
                    sampled++;
                    var code = error switch
                    {
                        CygNetReadException read => read.Code,
                        WellSiteAutoPilotException failure => failure.Code,
                        _ => "CYGNET_READ_FAILED"
                    };
                    var bucket = code == "CYGNET_POINT_NO_VALUE" ? empty : missing;
                    bucket[quantity] = bucket.GetValueOrDefault(quantity) + 1;
                }
            }
        }
        return Build(claimed, ages, missing, empty, facilityIds.Count, sampled, partial: false);
    }

    private static CygNetFreshnessReport? Build(
        IReadOnlyList<string> claimed, Dictionary<string, List<TimeSpan>> ages, Dictionary<string, int> missing,
        Dictionary<string, int> empty, int facilities, int sampled, bool partial)
    {
        if (sampled == 0) return null;
        var parts = new List<string>();
        var broken = new List<string>();
        TimeSpan? oldest = null;
        foreach (var quantity in claimed)
        {
            var notes = new List<string>();
            if (ages.TryGetValue(quantity, out var list) && list.Count > 0)
            {
                var low = list.Min();
                var high = list.Max();
                notes.Add(low == high || CygNetValues.FormatAge(low) == CygNetValues.FormatAge(high)
                    ? CygNetValues.FormatAge(high) + " old"
                    : $"{CygNetValues.FormatAge(low)} to {CygNetValues.FormatAge(high)} old");
                oldest = oldest is { } current && current > high ? current : high;
            }
            if (empty.TryGetValue(quantity, out var emptyCount)) notes.Add($"{emptyCount} of {facilities} no value yet");
            if (missing.TryGetValue(quantity, out var missingCount))
            {
                notes.Add($"point not found on {missingCount} of {facilities}");
                if (!ages.ContainsKey(quantity) && !empty.ContainsKey(quantity) && missingCount == facilities) broken.Add(quantity);
            }
            if (notes.Count > 0) parts.Add($"{quantity} {string.Join(", ", notes)}");
        }
        var summary = $"Sampled {facilities} facility(ies): " + string.Join("; ", parts) + "." + (partial ? " (Sampling stopped at its time limit.)" : "");
        if (oldest is { } age && age > TimeSpan.FromHours(1))
            summary += $" Some data is old. A module's maximum data age must be at least {(long)Math.Ceiling(age.TotalSeconds)} seconds " +
                "to accept it; otherwise point the connection at fresher points with the point mapping.";
        return new CygNetFreshnessReport(summary, oldest, broken);
    }
}
