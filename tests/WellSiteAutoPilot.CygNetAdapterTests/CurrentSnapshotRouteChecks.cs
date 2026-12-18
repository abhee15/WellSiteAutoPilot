using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using WellSiteAutoPilot.Failures;
using WellSiteAutoPilot.Http;
using WellSiteAutoPilot.Http.ServiceCallers;
using WellSiteAutoPilot.Integration.Contracts.Providers;
using WellSiteAutoPilot.IntegrationGateway.Adapters;

/// <summary>
/// The Gateway's current-values snapshot route works for any adapter: one with only a single-value read is read a few values
/// at a time and each failure is reported by the meaning the adapter declares; one with a snapshot read of its own is used
/// and its answer checked; nothing outside the description's named current readings is ever read.
/// </summary>
internal static class CurrentSnapshotRouteChecks
{
    private const string MeterKind = "meter.unit";

    public static async Task RunAsync()
    {
        const string serverKey = "snapshot-route-server";
        var inFlight = 0;
        var mostInFlight = 0;
        var singleReads = 0;
        var meter = new AdapterRegistration(Describe("meter"), [])
        {
            Current = async (request, _, token) =>
            {
                Interlocked.Increment(ref singleReads);
                var now = Interlocked.Increment(ref inFlight);
                InterlockedMax(ref mostInFlight, now);
                try
                {
                    await Task.Delay(50, token);
                    return request.Quantity switch
                    {
                        "Pressure" => Value(request.Quantity, 50m, "psi"),
                        "Flow" => Value(request.Quantity, 12m, "m3/d"),
                        "Volume" => Value(request.Quantity, null, "bbl"),
                        "Level" => throw Refused("METER_EMPTY"),
                        "Temperature" => throw Refused("METER_BAD"),
                        "Density" => throw Refused("METER_NOT_HERE"),
                        "Speed" => throw Refused("METER_DOWN"),
                        "Torque" => await Hang(token),
                        _ => throw new InvalidOperationException("Read a reading the request did not name: " + request.Quantity)
                    };
                }
                finally
                {
                    Interlocked.Decrement(ref inFlight);
                }
            }
        };
        var batches = 0;
        AdapterCurrentSnapshot? batchAnswer = null;
        var batch = new AdapterRegistration(Describe("batch"), [])
        {
            Current = (_, _, _) => throw new InvalidOperationException("A snapshot was read one value at a time though the adapter reads them together."),
            CurrentSnapshot = (request, _, _) =>
            {
                batches++;
                return Task.FromResult(batchAnswer ?? new AdapterCurrentSnapshot(request.ExternalId,
                    [.. request.Quantities.Select(quantity => new AdapterCurrentObservation(quantity, "psi", AdapterCurrentObservation.Observed))],
                    DateTimeOffset.UtcNow));
            }
        };
        var catalog = new AdapterCatalog(null, [meter, batch]);

        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Configuration["Security:Callers:server:Verifier"] = ServiceCallerKeys.VerifierFor(serverKey);
        builder.Configuration["Security:Callers:worker:Verifier"] = ServiceCallerKeys.VerifierFor("snapshot-route-worker");
        builder.Services.AddServiceCallerAuthentication(builder.Configuration);
        builder.Services.AddWellSiteHttpErrorHandling();
        builder.Services.AddSingleton(catalog);
        await using var app = builder.Build();
        app.UseWellSiteHttpErrorHandling();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapGroup("/api/internal/v1").MapRegisteredAdapterReads();
        await app.StartAsync();
        using var http = new HttpClient { BaseAddress = new Uri(app.Services.GetRequiredService<IServer>()
            .Features.Get<IServerAddressesFeature>()!.Addresses.Single()) };

        string[] all = ["Pressure", "Flow", "Volume", "Level", "Temperature", "Density", "Speed", "Torque"];
        var request = new AdapterCurrentSnapshotRequest(Guid.NewGuid(), 1, [], "M-1", MeterKind, all);
        var snapshot = await Post("meter", request, HttpStatusCode.OK);
        Check(snapshot is not null && AdapterCurrentSnapshots.Answers(snapshot, "M-1", all), "The snapshot did not answer the request: " + snapshot);
        var seen = snapshot!.Observations.ToDictionary(item => item.Quantity, item => $"{item.Status} {item.Unit ?? "-"}");
        Check(seen["Pressure"] == "Observed psi" && seen["Flow"] == "UnitMismatch m3/d" && seen["Volume"] == "NoValue -" &&
              seen["Level"] == "NoValue -" && seen["Temperature"] == "Invalid -" && seen["Density"] == "NotServed -" &&
              seen["Speed"] == "Unavailable -" && seen["Torque"] == "Unavailable -",
            "Single reads were not classified by the adapter's declared meanings: " + string.Join(", ", seen));
        Check(mostInFlight is > 1 and <= 6, $"Single reads were not run a few at a time ({mostInFlight} at once).");

        // Only named current readings of the object's asset type, each once and within the limit, are ever read.
        var before = singleReads;
        foreach (var refused in new[]
                 {
                     request with { Quantities = ["RUN_HOURS"] },
                     request with { Quantities = ["Pressure", "Pressure"] },
                     request with { Quantities = [] },
                     request with { Quantities = [.. Enumerable.Range(0, AdapterCurrentSnapshots.MaximumQuantities + 1).Select(i => "Pressure" + i)] },
                     request with { ResourceKind = "meter.other" },
                     request with { ExternalId = " " },
                     request with { Settings = new() { ["unexpected"] = "value" } }
                 })
            await Post("meter", refused, HttpStatusCode.BadRequest);
        Check(singleReads == before, "A refused snapshot request still read the adapter.");

        // An adapter that reads values together is asked once, and an answer that does not match the request is refused.
        var together = await Post("batch", request with { Quantities = ["Pressure", "Flow"] }, HttpStatusCode.OK);
        Check(batches == 1 && together is { Observations.Count: 2 }, "The adapter's own snapshot read was not used.");
        batchAnswer = new AdapterCurrentSnapshot("M-1", [new("Pressure", "psi", AdapterCurrentObservation.Observed),
            new("Extra", "psi", AdapterCurrentObservation.Observed)], DateTimeOffset.UtcNow);
        await Post("batch", request with { Quantities = ["Pressure", "Flow"] }, HttpStatusCode.ServiceUnavailable);
        batchAnswer = new AdapterCurrentSnapshot("M-2", [new("Pressure", "psi", AdapterCurrentObservation.Observed)], DateTimeOffset.UtcNow);
        await Post("batch", request with { Quantities = ["Pressure"] }, HttpStatusCode.ServiceUnavailable);
        batchAnswer = new AdapterCurrentSnapshot("M-1", [new("Pressure", null, "Fine")], DateTimeOffset.UtcNow);
        await Post("batch", request with { Quantities = ["Pressure"] }, HttpStatusCode.ServiceUnavailable);

        // An adapter with no current read, or none at all, has no snapshot.
        await Post("petrovisor", request, HttpStatusCode.NotFound);
        await Post("nonexistent", request, HttpStatusCode.NotFound);
        Console.WriteLine("Current values snapshot: any adapter is read a few values at a time by its declared failure meanings; " +
                          "an adapter's own snapshot read is checked; nothing outside its named current readings is read.");

        async Task<AdapterCurrentSnapshot?> Post(string adapter, AdapterCurrentSnapshotRequest body, HttpStatusCode expected)
        {
            using var message = new HttpRequestMessage(HttpMethod.Post, $"/api/internal/v1/adapters/{adapter}/current-snapshot")
            {
                Content = JsonContent.Create(body)
            };
            message.Headers.Authorization = new AuthenticationHeaderValue(ServiceCaller.Scheme, "server:" + serverKey);
            using var response = await http.SendAsync(message);
            Check(response.StatusCode == expected, $"{adapter} snapshot expected {expected}, got {response.StatusCode}.");
            return expected == HttpStatusCode.OK ? await response.Content.ReadFromJsonAsync<AdapterCurrentSnapshot>() : null;
        }
    }

    private static AdapterDescriptor Describe(string key)
    {
        AdapterOperationDescriptor Current(string quantity, string? unit, int timeoutSeconds = 5) =>
            EngineeringOperationSchemas.Current("current." + quantity.ToLowerInvariant(), quantity, "A made-up meter reading.", quantity,
                MeterKind, unit, "Meter clock in UTC.", "Every reading is Good.", timeoutSeconds);
        return new AdapterDescriptor(key, "Meter " + key, "Made up for this check.", 1, [],
            [new ProviderCapability(ProviderCapabilityKind.CurrentData, "Meter readings")],
            Operations:
            [
                Current("Pressure", "psi"), Current("Flow", "bbl/d"), Current("Volume", "bbl"), Current("Level", "ft"),
                Current("Temperature", "degF"), Current("Density", null), Current("Speed", "rpm"), Current("Torque", "ft-lb", 1),
                Current("RUN_HOURS", null) with { Key = "current.tag", QuantityPattern = AdapterReadRules.PointNamePattern }
            ],
            AssetTypes: [new AdapterAssetType(MeterKind, new AdapterAssetNoun("meter", "meters"))],
            ReadFailures:
            [
                new AdapterReadFailure("METER_EMPTY", AdapterReadFailureMeaning.NoValue),
                new AdapterReadFailure("METER_BAD", AdapterReadFailureMeaning.InvalidValue),
                new AdapterReadFailure("METER_NOT_HERE", AdapterReadFailureMeaning.NotServed)
            ]);
    }

    private static EngineeringValue Value(string quantity, decimal? value, string unit) =>
        new(quantity, value, unit, DateTimeOffset.UtcNow, "Good", "meter");

    private static WellSiteAutoPilotException Refused(string code) =>
        new(code, FailureKind.DependencyUnavailable, "The meter refused the read.");

    private static async Task<EngineeringValue> Hang(CancellationToken token)
    {
        await Task.Delay(Timeout.Infinite, token);
        throw new InvalidOperationException("Unreachable.");
    }

    private static void InterlockedMax(ref int target, int value)
    {
        int current;
        while (value > (current = Volatile.Read(ref target)) &&
               Interlocked.CompareExchange(ref target, value, current) != current) { }
    }

    private static void Check(bool passed, string message)
    {
        if (!passed) throw new InvalidOperationException(message);
    }
}
