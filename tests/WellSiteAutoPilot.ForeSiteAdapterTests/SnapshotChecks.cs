using System.Net;
using System.Text;
using WellSiteAutoPilot.Failures;
using WellSiteAutoPilot.Integration.Contracts.Providers;
using WellSiteAutoPilot.Integration.ForeSite;
using WellSiteAutoPilot.IntegrationGateway.Providers;

internal static class SnapshotChecks
{
    private const string Units = "\"Units\":{\"CurrentPumpFillage\":{\"UnitKey\":\"%\"},\"AveragePumpFillage\":{\"UnitKey\":\"%\"}," +
        "\"RunTimeYesterday\":{\"UnitKey\":\"s\"},\"TubingPressure\":{\"UnitKey\":\"psia\"}},";

    private const string Complete = """
        {"Units":{"CurrentPumpFillage":{"UnitKey":"%"},"AveragePumpFillage":{"UnitKey":"%"},
            "RunTimeYesterday":{"UnitKey":"s"},"TubingPressure":{"UnitKey":"psia"}},
         "Value":{"CurrentPumpFillage":0,"AveragePumpFillage":100,
          "RunTimeYesterday":43200,"CyclesYesterday":310,"TubingPressure":-5.5,
          "LastGoodScanTime":"2026-10-27T00:00:00-05:00",
          "LastScanTime":"2026-10-27T08:30:00Z","CommStatus":"Failed",
          "WellTest_WaterCut":45}}
        """;

    public static async Task RunAsync()
    {
        var backend = new Backend();
        using var pool = new ForeSiteConnectionMeasurements(backend, TimeProvider.System);
        var request = new ConnectionMeasurementRequest(Guid.NewGuid(), 1,
            new Dictionary<string, string?> { ["baseUrl"] = "http://fs.example/prefix" },
            "42", "PumpFillage");

        var result = await pool.ReadSnapshotAsync(request,
            ["PumpFillage", "AveragePumpFillage"], CancellationToken.None);
        Check(result.Count == 2 && result["PumpFillage"].Value == 0 &&
            result["AveragePumpFillage"].Value == 100, "Snapshot lost zero or valid maximum.");
        var first = result["PumpFillage"];
        var second = result["AveragePumpFillage"];
        Check(first.Unit == "%" && second.Unit == "%" &&
            first.TimestampUtc == new DateTimeOffset(2026, 10, 27, 5, 0, 0, TimeSpan.Zero) &&
            first.TimestampUtc == second.TimestampUtc &&
            first.TimestampKind == "ControllerScan" && second.TimestampKind == "ControllerScan" &&
            first.Quality == "Good" && second.Quality == "Good" &&
            first.RetrievedAtUtc is not null && first.RetrievedAtUtc == second.RetrievedAtUtc,
            "Snapshot values were not acquired with identical scan provenance and retrieval time.");
        Check(backend.Tokens == 1 && backend.StatusCalls == 1 &&
            backend.Paths.SequenceEqual(["/prefix/TokenService/CreateToken", "/prefix/Surveillance/well/42"]) &&
            backend.Methods.All(method => method == HttpMethod.Get),
            "Snapshot made duplicate status calls, escaped its prefix or used an unsafe method.");

        // The original current scalar path must retain the same behavior.
        var scalar = await pool.ReadAsync(request, CancellationToken.None);
        Check(scalar.Value == first.Value && scalar.TimestampUtc == first.TimestampUtc &&
            backend.StatusCalls == 2, "Existing scalar current read changed.");

        async Task RejectAsync(IReadOnlyCollection<string> quantities, string code, bool sourceRead)
        {
            var prior = backend.StatusCalls;
            try { await pool.ReadSnapshotAsync(request, quantities, CancellationToken.None); }
            catch (WellSiteAutoPilotException error) when (error.Code == code)
            {
                Check(sourceRead == (backend.StatusCalls == prior + 1),
                    "A rejected request performed an unexpected provider read.");
                return;
            }
            throw new InvalidOperationException("Snapshot accepted invalid requirement: " + code);
        }

        // Any catalogued quantity is served with its own unit, in one acquisition; a count has no unit block.
        var many = await pool.ReadSnapshotAsync(request,
            ["RunTimeYesterday", "CyclesYesterday", "TubingPressure"], CancellationToken.None);
        Check(many["RunTimeYesterday"] is { Value: 43200, Unit: "s" } && many["CyclesYesterday"] is { Value: 310, Unit: "count" } &&
            many["TubingPressure"] is { Value: -5.5m, Unit: "psia" } &&
            many.Values.Select(item => item.TimestampUtc).Distinct().Count() == 1,
            "Catalogued quantities lost their unit, sign or shared acquisition time.");

        await RejectAsync([], "FORESITE_SNAPSHOT_QUANTITY_LIMIT", false);
        await RejectAsync(["PumpFillage", "PumpFillage"], "FORESITE_SNAPSHOT_QUANTITY_DUPLICATE", false);
        await RejectAsync(["PumpFillage", "WaterCut"], "FORESITE_QUANTITY_UNSUPPORTED", false);
        await RejectAsync(["PumpFillage", "Extra"], "FORESITE_QUANTITY_UNSUPPORTED", false);

        // A quantity the document does not carry stays missing; it is never zero.
        await RejectAsync(["MotorAmps"], "FORESITE_MEASUREMENT_MISSING", true);
        // Another unit system is refused rather than converted, and so is a value with no stated unit.
        backend.Payload = Complete.Replace("\"UnitKey\":\"psia\"", "\"UnitKey\":\"kPa\"");
        await RejectAsync(["TubingPressure"], "FORESITE_UNIT_MISMATCH", true);
        backend.Payload = Complete.Replace("\"TubingPressure\":{\"UnitKey\":\"psia\"}", "\"TubingPressure\":null");
        await RejectAsync(["TubingPressure"], "FORESITE_UNIT_MISMATCH", true);
        // Only percentages are bounded to 0-100.
        backend.Payload = Complete.Replace("\"CurrentPumpFillage\":0", "\"CurrentPumpFillage\":100.5");
        await RejectAsync(["PumpFillage"], "FORESITE_MEASUREMENT_INVALID", true);

        backend.Payload = "{" + Units + "\"Value\":{\"CurrentPumpFillage\":80,\"LastGoodScanTime\":\"2026-10-27T05:00:00Z\"}}";
        await RejectAsync(["PumpFillage", "AveragePumpFillage"], "FORESITE_MEASUREMENT_MISSING", true);
        backend.Payload = "{" + Units + "\"Value\":{\"CurrentPumpFillage\":80,\"AveragePumpFillage\":101,\"LastGoodScanTime\":\"2026-10-27T05:00:00Z\"}}";
        await RejectAsync(["PumpFillage", "AveragePumpFillage"], "FORESITE_MEASUREMENT_INVALID", true);
        backend.Payload = "{" + Units + "\"Value\":{\"CurrentPumpFillage\":80,\"AveragePumpFillage\":50,\"LastScanTime\":\"2026-10-27T08:00:00Z\"}}";
        await RejectAsync(["PumpFillage", "AveragePumpFillage"], "FORESITE_TIMESTAMP_INVALID", true);
        backend.Payload = "{" + Units + "\"Value\":{\"CurrentPumpFillage\":80,\"AveragePumpFillage\":50,\"LastGoodScanTime\":\"2026-10-27T05:00:00\"}}";
        await RejectAsync(["PumpFillage", "AveragePumpFillage"], "FORESITE_TIMESTAMP_INVALID", true);

        backend.Payload = Complete;
        // Discovery reads the whole catalogue once and reports each field, so one gap never hides the others.
        var before = backend.StatusCalls;
        var catalogue = ForeSiteSurveillanceCatalogue.All.Select(item => item.Quantity).ToArray();
        var snapshotRequest = new AdapterCurrentSnapshotRequest(request.ConnectionId, request.ConnectionRevision, request.Settings,
            request.ExternalId, ForeSiteAdapter.WellResourceKind, catalogue);
        var report = await pool.ReadCurrentSnapshotAsync(snapshotRequest, CancellationToken.None);
        AdapterCurrentObservation Seen(string quantity) => report.Observations.Single(item => item.Quantity == quantity);
        Check(backend.StatusCalls == before + 1 && report.AssetExternalId == "42" &&
            report.Observations.Count == ForeSiteSurveillanceCatalogue.All.Count &&
            Seen("PumpFillage") is { Status: "Observed", Unit: "%" } && Seen("TubingPressure") is { Status: "Observed", Unit: "psia" } &&
            Seen("CyclesYesterday") is { Status: "Observed", Unit: "count" } && Seen("MotorAmps") is { Status: "NoValue", Unit: null } &&
            AdapterCurrentSnapshots.Answers(report, "42", catalogue),
            "Discovery did not report observed, counted and missing fields from one read.");
        backend.Payload = Complete.Replace("\"UnitKey\":\"psia\"", "\"UnitKey\":\"kPa\"")
            .Replace("\"AveragePumpFillage\":100", "\"AveragePumpFillage\":101");
        report = await pool.ReadCurrentSnapshotAsync(snapshotRequest, CancellationToken.None);
        Check(Seen("TubingPressure") is { Status: "UnitMismatch", Unit: "kPa" } && Seen("AveragePumpFillage") is { Status: "Invalid", Unit: null } &&
            Seen("PumpFillage").Status == "Observed", "Discovery hid a unit mismatch or invalid value, or let it spoil other fields.");

        // Only the requested readings are reported, still from one status read; a repeated or unknown one is refused unread.
        before = backend.StatusCalls;
        report = await pool.ReadCurrentSnapshotAsync(snapshotRequest with { Quantities = ["PumpFillage", "MotorAmps"] }, CancellationToken.None);
        Check(backend.StatusCalls == before + 1 && AdapterCurrentSnapshots.Answers(report, "42", ["PumpFillage", "MotorAmps"]),
            "A partial snapshot read more than once or reported readings it was not asked for.");
        foreach (var (quantities, code) in new (string[], string)[]
                 {
                     (new[] { "PumpFillage", "PumpFillage" }, "FORESITE_SNAPSHOT_QUANTITY_DUPLICATE"),
                     (new[] { "Extra" }, "FORESITE_QUANTITY_UNSUPPORTED"),
                     (Array.Empty<string>(), "FORESITE_SNAPSHOT_QUANTITY_LIMIT")
                 })
        {
            before = backend.StatusCalls;
            try
            {
                await pool.ReadCurrentSnapshotAsync(snapshotRequest with { Quantities = quantities }, CancellationToken.None);
                throw new InvalidOperationException("Snapshot description accepted " + code);
            }
            catch (WellSiteAutoPilotException error) when (error.Code == code && backend.StatusCalls == before) { }
        }

        backend.Payload = Complete;
        var later = await pool.ReadSnapshotAsync(request with { ConnectionRevision = 2 },
            ["AveragePumpFillage", "PumpFillage"], CancellationToken.None);
        Check(later.Count == 2 && backend.Tokens == 2,
            "Snapshot reused a retired session after the connection revision changed.");

        using var canceled = new CancellationTokenSource();
        await canceled.CancelAsync();
        try
        {
            await pool.ReadSnapshotAsync(request, ["PumpFillage"], canceled.Token);
            throw new InvalidOperationException("Cancelled snapshot read was accepted.");
        }
        catch (OperationCanceledException) { }

        Console.WriteLine("ForeSite shared status snapshot: single acquisition, provenance, zero, errors, session revision and cancellation passed.");
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private sealed class Backend : IHttpClientFactory
    {
        public int Tokens { get; set; }
        public int StatusCalls { get; set; }
        public string Payload { get; set; } = Complete;
        public List<string> Paths { get; } = [];
        public List<HttpMethod> Methods { get; } = [];
        public HttpClient CreateClient(string name) => new(new Handler(this));
    }

    private sealed class Handler(Backend backend) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            backend.Paths.Add(request.RequestUri!.AbsolutePath);
            backend.Methods.Add(request.Method);
            if (request.RequestUri.AbsolutePath == "/prefix/TokenService/CreateToken")
            {
                backend.Tokens++;
                var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{}") };
                response.Headers.TryAddWithoutValidation("Set-Cookie", "session=abc; Path=/prefix");
                return Task.FromResult(response);
            }
            Check(request.RequestUri.AbsolutePath == "/prefix/Surveillance/well/42",
                "Snapshot requested a different well or provider route.");
            Check(request.Headers.TryGetValues("Cookie", out var cookie) &&
                cookie.Single().Contains("session=abc", StringComparison.Ordinal),
                "Snapshot did not reuse the authenticated session.");
            backend.StatusCalls++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(backend.Payload, Encoding.UTF8, "application/json")
            });
        }
    }
}
