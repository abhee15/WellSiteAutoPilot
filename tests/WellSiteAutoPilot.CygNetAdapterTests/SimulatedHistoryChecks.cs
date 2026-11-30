using System.Net;
using System.Net.Http.Json;
using WellSiteAutoPilot.Integration.Contracts.Providers;
using WellSiteAutoPilot.Integration.CygNet.Adapter;
using WellSiteAutoPilot.IntegrationGateway.Adapters;
using WellSiteAutoPilot.IntegrationGateway.Providers;

internal static class SimulatedHistoryChecks
{
    public static async Task RunAsync()
    {
        var start = new DateTimeOffset(2026, 3, 1, 0, 0, 0, TimeSpan.Zero);
        var samples = Enumerable.Range(0, 3).Select(index => new EngineeringValue("RodLoad", 100 + index, "lb",
            start.AddMinutes(30 * index), "Good", "simulator")).ToArray();
        string? requested = null;
        using var http = new HttpClient(new Handler(request =>
        {
            requested = request.RequestUri!.PathAndQuery;
            return request.RequestUri.AbsolutePath.Contains("NOPOINT", StringComparison.Ordinal)
                ? new HttpResponseMessage(HttpStatusCode.NotFound)
                : new HttpResponseMessage { Content = JsonContent.Create(samples) };
        })) { BaseAddress = new Uri("http://sim.test") };
        var client = new SimulatedCygNetClient(http);
        var connection = new CygNetConnection(1, "SITE", "UIS");
        var provider = new CygNetHistoricalDataProvider(client, connection);

        var page = await provider.ReadHistoryAsync(new("SITE.UIS::WELL_1", "RodLoad", start, start.AddHours(2), 2));
        Check(page is { Truncated: true, Aggregation: "Raw" } && page.Samples.Count == 2 && page.NextStartUtc == start.AddMinutes(60) &&
            page.Samples.All(sample => sample.Source == "cygnet:simulator:WELL_1") && requested!.Contains("max=2", StringComparison.Ordinal),
            "A full simulated window did not report truncation and the next start.");
        var whole = await provider.ReadHistoryAsync(new("SITE.UIS::WELL_1", "RodLoad", start, start.AddHours(2), 5));
        Check(whole is { Truncated: false, NextStartUtc: null } && whole.Samples.Count == 3, "A short simulated window was reported as truncated.");
        Check(new AdapterCatalog(client).Find("cygnet-com")!.ReadOperations().Any(operation => operation.CapabilityId == "engineering.history"),
            "The simulated CygNet did not publish history operations.");
        Console.WriteLine("Simulated CygNet history: truncation, paging and descriptor checks passed.");
    }

    private static void Check(bool passed, string message)
    {
        if (!passed) throw new InvalidOperationException(message);
    }

    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(respond(request));
    }
}
