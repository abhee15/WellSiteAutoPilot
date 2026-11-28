using System.Net;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using WellSiteAutoPilot.Application.Executions;
using WellSiteAutoPilot.Failures;
using WellSiteAutoPilot.Http.ServiceCallers;
using WellSiteAutoPilot.Integration.Contracts.Providers;
using WellSiteAutoPilot.Server.Connections;

internal static class GatewayMeasurementFailureChecks
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static async Task RunAsync()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            { [ServiceCallerClient.KeyConfigurationName] = "fixture-caller-key" }).Build();
        var read = new AuthorizedExecutionRead("foresite", Guid.NewGuid(), 1, "42", "PumpFillage",
            new Dictionary<string, string?> { ["baseUrl"] = "http://private-fixture" });
        foreach (var (status, body, expected) in new[]
        {
            (HttpStatusCode.BadGateway, "<html>private upstream login</html>", "EXECUTION_READ_GATEWAY_FAILED"),
            (HttpStatusCode.Forbidden, "", "EXECUTION_READ_GATEWAY_FAILED"),
            (HttpStatusCode.BadRequest, "{\"code\":\"FORESITE_MEASUREMENT_MISSING\",\"detail\":\"private upstream text\"}", "FORESITE_MEASUREMENT_MISSING"),
            (HttpStatusCode.BadRequest, "{\"code\":\"private upstream text\"}", "EXECUTION_READ_GATEWAY_FAILED"),
            (HttpStatusCode.OK, "<html>private login</html>", "EXECUTION_READ_GATEWAY_INVALID"),
            (HttpStatusCode.OK, "null", "EXECUTION_READ_GATEWAY_INVALID")
        })
        {
            using var http = new HttpClient(new ResponseHandler(status, body)) { BaseAddress = new Uri("http://gateway/") };
            await ExpectAsync(new GatewayAdapterClient(http, configuration), read, expected);
        }
        foreach (var timeout in new[] { false, true })
        {
            using var http = new HttpClient(new TransportFailure(timeout)) { BaseAddress = new Uri("http://gateway/") };
            await ExpectAsync(new GatewayAdapterClient(http, configuration), read,
                timeout ? FailureCodes.DependencyTimeout : FailureCodes.DependencyUnavailable);
        }
        await WindowReadAsync(configuration);
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();
        using var cancelledHttp = new HttpClient(new TransportFailure(true)) { BaseAddress = new Uri("http://gateway/") };
        try { await new GatewayAdapterClient(cancelledHttp, configuration).GetCurrentAsync(read, cancelled.Token); }
        catch (OperationCanceledException) { Console.WriteLine("Gateway measurement failures preserve safe dependency codes and caller cancellation."); return; }
        throw new InvalidOperationException("Caller cancellation was converted into a Gateway failure.");
    }

    private static async Task ExpectAsync(GatewayAdapterClient client, AuthorizedExecutionRead read, string expected)
    {
        try { await client.GetCurrentAsync(read); }
        catch (WellSiteAutoPilotException error) when (error.Code == expected &&
            !error.Message.Contains("private", StringComparison.Ordinal) &&
            !error.Message.Contains("fixture-caller-key", StringComparison.Ordinal)) { return; }
        throw new InvalidOperationException("Gateway measurement failure was not safely classified as " + expected);
    }

    private static async Task WindowReadAsync(IConfiguration configuration)
    {
        var now = new DateTimeOffset(2026, 10, 27, 12, 0, 0, TimeSpan.Zero);
        var read = new AuthorizedExecutionRead("foresite", Guid.NewGuid(), 1, "42", "PumpFillage",
            new Dictionary<string, string?> { ["baseUrl"] = "http://private-fixture" }, WindowMinutes: 60, Aggregation: "max");
        var window = new HistoricalReadResult("PumpFillage", "foresite:trends", null, "Raw", now.AddHours(-1), now,
            [new("PumpFillage", 40m, "%", now.AddMinutes(-30), "Unknown", "foresite:trends"),
             new("PumpFillage", 55m, "%", now.AddMinutes(-10), "Unknown", "foresite:trends")], false, []);
        var handler = new HistoryHandler(JsonSerializer.Serialize(window, Json));
        using var http = new HttpClient(handler) { BaseAddress = new Uri("http://gateway/") };
        var value = await new GatewayAdapterClient(http, configuration, new FixedClock(now)).GetCurrentAsync(read);
        if (value.Value != 55m || value.TimestampUtc != now.AddMinutes(-10) || value.Quality != "Uncertain" || handler.Calls != 1)
            throw new InvalidOperationException("A history read must call the Gateway window route once and reduce it to one value.");
        if (!handler.Body.Contains("\"startUtc\":\"2026-10-27T11:00:00+00:00\"", StringComparison.Ordinal))
            throw new InvalidOperationException("The history read did not ask for the declared window ending now.");
        using var empty = new HttpClient(new HistoryHandler(JsonSerializer.Serialize(window with { Samples = [] },
            Json))) { BaseAddress = new Uri("http://gateway/") };
        await ExpectAsync(new GatewayAdapterClient(empty, configuration, new FixedClock(now)), read, "EXECUTION_INPUT_HISTORY_EMPTY");
    }

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class HistoryHandler(string body) : HttpMessageHandler
    {
        public int Calls { get; private set; }
        public string Body { get; private set; } = "";

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.RequestUri!.AbsolutePath != "/api/internal/v1/adapters/foresite/history")
                throw new InvalidOperationException("A history read used the wrong Gateway route.");
            Calls++;
            Body = await request.Content!.ReadAsStringAsync(cancellationToken);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json") };
        }
    }
    private sealed class ResponseHandler(HttpStatusCode status, string body) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.RequestUri!.AbsolutePath != "/api/internal/v1/adapters/foresite/current" ||
                request.Headers.Authorization?.Parameter != ServiceCaller.Server + ":fixture-caller-key")
                throw new InvalidOperationException("Measurement acquisition lost the authenticated Gateway endpoint.");
            return Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body) });
        }
    }
    private sealed class TransportFailure(bool timeout) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return timeout ? throw new TaskCanceledException("private timeout text") : throw new HttpRequestException("private transport text");
        }
    }
}
