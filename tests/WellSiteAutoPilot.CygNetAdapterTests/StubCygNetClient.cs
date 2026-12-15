using WellSiteAutoPilot.Integration.Contracts.Providers;

namespace WellSiteAutoPilot.Integration.CygNet.Adapter;

/// <summary>Which timestamps the stub serves: fresh ones, or years-old ones like the idle CYG_DEMO domain.</summary>
public enum StubCygNetProfile { Current, DemoStale }

/// <summary>
/// TEST ONLY. Scripted answers that exercise adapter and module logic offline. It is not a provider, is never shipped or registered in the Gateway, and proves nothing about a live system; live behaviour is checked against real CygNet. It serves the same
/// facilities and points for any domain, site and service, never touches the network, and stamps values relative to the
/// supplied clock so freshness rules behave. Values are fixed per well so module outcomes are repeatable:
/// WELL_001 healthy, WELL_002 low fillage, WELL_003 high casing-tubing differential, WELL_004 high motor current,
/// WELL_005 uncertain and stale, WELL_006 has points that never received a value.
/// With <see cref="StubCygNetProfile.DemoStale"/> every value is years old, like an idle demo domain.
/// </summary>
public sealed class StubCygNetClient(TimeProvider? clock = null, StubCygNetProfile profile = StubCygNetProfile.Current)
    : ICygNetClient, ICygNetHistoryClient, ICygNetDataGroupClient
{
    public const string Source = "cygnet-simulated";
    private const string NoValueWell = "WELL_006";
    private const string NoGroupElement = "Missing";

    private sealed record Point(decimal Value, string Unit, string Quality = "Good", int AgeSeconds = 5);

    private sealed record Facility(string Id, string Description, string Type, string Category);

    private static readonly Facility[] Facilities =
    [
        new("BATTERY_A", "Pad A battery", "BATTERY", "Pad A"),
        new("WELL_001", "Pad A well 1 (healthy)", "WELL", "Pad A"),
        new("WELL_002", "Pad A well 2 (pumped off)", "WELL", "Pad A"),
        new("WELL_003", "Pad A well 3 (high casing pressure)", "WELL", "Pad A"),
        new("WELL_004", "Pad B well 4 (high motor current)", "WELL", "Pad B"),
        new("WELL_005", "Pad B well 5 (stale, uncertain data)", "WELL", "Pad B"),
        new("WELL_006", "Pad B well 6 (no values yet)", "WELL", "Pad B"),
        new("TANK_01", "Pad B tank", "TANK", "Pad B")
    ];

    private static Dictionary<string, Point> Well(decimal fillage, decimal casing, decimal tubing, decimal amps, decimal rod,
        string fillageQuality = "Good", int age = 5) => new(StringComparer.Ordinal)
    {
        ["PumpFillage"] = new(fillage, "%", fillageQuality, age),
        ["CasingPressure"] = new(casing, "psi", AgeSeconds: age),
        ["TubingPressure"] = new(tubing, "psi", AgeSeconds: age),
        ["MotorAmps"] = new(amps, "A", AgeSeconds: age),
        ["RodLoad"] = new(rod, "lb", AgeSeconds: age)
    };

    private static readonly Dictionary<string, Dictionary<string, Point>> Points = new(StringComparer.OrdinalIgnoreCase)
    {
        ["WELL_001"] = Well(82.5m, 210m, 145m, 38.2m, 21500m),
        ["WELL_002"] = Well(34.0m, 190m, 150m, 41.0m, 23800m),
        ["WELL_003"] = Well(71.0m, 395m, 120m, 40.5m, 22400m),
        ["WELL_004"] = Well(65.0m, 205m, 140m, 71.5m, 26100m),
        ["WELL_005"] = Well(58.0m, 200m, 142m, 39.0m, 21900m, "Uncertain", 600)
    };

    // Same age as the CYG_DEMO points that were last written in October 2020.
    private const int DemoStaleSeconds = 6 * 365 * 86400;

    private readonly TimeProvider _clock = clock ?? TimeProvider.System;

    public Task<IReadOnlyList<CygNetFacilityTag>> CheckAsync(CygNetConnection connection, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(connection);
        cancellationToken.ThrowIfCancellationRequested();
        // Wells only (batteries and tanks have no rod-lift points), and the unfinished well only when asked for by the filter.
        var wells = Facilities.Select(f => f.Id).Where(id => id.StartsWith("WELL_", StringComparison.Ordinal) &&
            (connection.FacilityFilter is { } filter ? CygNetAdapter.Matches(filter, id) : id != NoValueWell)).Select(id => TagOf(connection, id)).ToArray();
        return Task.FromResult<IReadOnlyList<CygNetFacilityTag>>(CygNetFreshness.Pick(wells));
    }

    public Task<CygNetFacilityList> ListFacilitiesAsync(CygNetConnection connection, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(connection);
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(new CygNetFacilityList(
            [.. Facilities.Select(f => new CygNetFacility(TagOf(connection, f.Id), f.Description, f.Type, f.Category))]));
    }

    public async Task<HistoricalReadResult> ReadHistoryAsync(CygNetConnection connection, CygNetFacilityTag facility,
        HistoricalReadRequest request, CancellationToken cancellationToken)
    {
        HistoricalReadLimits.Validate(request);
        var current = await ReadCurrentAsync(connection, facility, request.Quantity, cancellationToken);
        // Fixed five-minute source samples. Truncation is explicit; no invented daily averages.
        var count = (int)Math.Ceiling((request.EndUtc - request.StartUtc).TotalMinutes / 5);
        var samples = Enumerable.Range(0, Math.Min(count, request.MaximumSamples)).Select(index => current with
        {
            TimestampUtc = request.StartUtc.ToUniversalTime().AddMinutes(index * 5),
            TimestampKind = "HistorianSample"
        }).ToArray();
        return new(request.Quantity, Source + ":history", null, "Raw", request.StartUtc.ToUniversalTime(),
            request.EndUtc.ToUniversalTime(), samples, count > samples.Length,
            count > samples.Length ? ["SIMULATED_DATA", "SAMPLE_LIMIT_REACHED"] : ["SIMULATED_DATA"]);
    }

    public Task<EngineeringValue> ReadCurrentAsync(
        CygNetConnection connection, CygNetFacilityTag facility, string quantity, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(connection);
        cancellationToken.ThrowIfCancellationRequested();
        if (!AdapterReadRules.IsPointName(quantity))
            throw new CygNetReadException("CYGNET_QUANTITY_UNSUPPORTED", "This quantity is not available from CygNet.");
        if (string.Equals(facility.Id, NoValueWell, StringComparison.OrdinalIgnoreCase))
            throw new CygNetReadException(CygNetValues.NoValueCode, "The point exists but has not received a value yet.", retryable: true);
        if (!Points.TryGetValue(facility.Id, out var points) || !points.TryGetValue(quantity, out var point))
            throw new CygNetReadException("CYGNET_POINT_NOT_FOUND", "CygNet returned no value for the point.", retryable: true);
        var now = _clock.GetUtcNow();
        return Task.FromResult(new EngineeringValue(
            quantity, point.Value, point.Unit, now.AddSeconds(-point.AgeSeconds - (profile == StubCygNetProfile.DemoStale ? DemoStaleSeconds : 0)), point.Quality, Source, now));
    }

    // The stub serves the same facilities for any site and service: it places them in the connection's scope, or a default one.
    private static CygNetFacilityTag TagOf(CygNetConnection connection, string id) => new(connection.Site ?? "SITE", connection.Service ?? "UIS", id);

    // One scripted setpoint, served for every facility except the no-value well (device not found) and the "Missing" element
    // (declared but not present in the data group, as EXECUTION_INPUT_SETPOINT_MISSING is found only by reading).
    public Task<EngineeringValue> ReadSetpointAsync(CygNetConnection connection, CygNetFacilityTag facility,
        SetpointQuantity target, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(target);
        cancellationToken.ThrowIfCancellationRequested();
        if (string.Equals(facility.Id, NoValueWell, StringComparison.OrdinalIgnoreCase))
            throw new CygNetReadException("CYGNET_SETPOINT_DEVICE_NOT_FOUND", "CygNet has no device for this facility.");
        if (string.Equals(target.ElementId, NoGroupElement, StringComparison.Ordinal))
            throw new CygNetReadException("EXECUTION_INPUT_SETPOINT_MISSING", "The declared element is not in this data group's transaction.");
        var now = _clock.GetUtcNow();
        return Task.FromResult(new EngineeringValue(target.ToString(), 82m, "%",
            now.AddDays(-1), "Uncertain", CygNetDataGroupSetpoint.Source, now, CygNetDataGroupSetpoint.TimestampKind));
    }
}
