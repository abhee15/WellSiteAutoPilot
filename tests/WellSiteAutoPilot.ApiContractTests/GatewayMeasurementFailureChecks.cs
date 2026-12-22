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
        await ProviderMessageAsync(configuration, read);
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

    /// <summary>
    /// ADR-014: the provider's own message crosses the Server/Gateway boundary beside a typed code, normalized again here;
    /// the problem's detail never does, and an untyped failure keeps no message.
    /// </summary>
    private static async Task ProviderMessageAsync(IConfiguration configuration, AuthorizedExecutionRead read)
    {
        const string said = "Failed to execute UIS command GETSPDATA on well 10 (UNIT05.UIS::AEPOC_00001).";
        var typed = JsonSerializer.Serialize(new { code = "FORESITE_SETPOINTS_ERROR", detail = "private upstream text",
            providerMessage = said + "\r\n\u202E" + new string('x', 600) }, Json);
        var error = await RefusalAsync(configuration, read, HttpStatusCode.ServiceUnavailable, typed);
        if (error is not { Code: "FORESITE_SETPOINTS_ERROR", ProviderMessage: { } message } ||
            !message.StartsWith(said + " xxx", StringComparison.Ordinal) || message.Length != ProviderMessages.MaximumLength ||
            message.Contains('\u202E', StringComparison.Ordinal) || error.Message.Contains("private", StringComparison.Ordinal))
            throw new InvalidOperationException("A typed Gateway refusal must carry the provider's message, normalized, and not its detail.");

        var untyped = JsonSerializer.Serialize(new { code = "not a code", providerMessage = said }, Json);
        if (await RefusalAsync(configuration, read, HttpStatusCode.BadRequest, untyped) is not
            { Code: "EXECUTION_READ_GATEWAY_FAILED", ProviderMessage: null })
            throw new InvalidOperationException("An untyped Gateway refusal must not carry a provider message.");
        var silent = JsonSerializer.Serialize(new { code = "FORESITE_MEASUREMENT_MISSING" }, Json);
        if (await RefusalAsync(configuration, read, HttpStatusCode.BadRequest, silent) is not { ProviderMessage: null })
            throw new InvalidOperationException("A refusal the provider said nothing about must have no provider message.");
    }

    private static async Task<WellSiteAutoPilotException?> RefusalAsync(IConfiguration configuration, AuthorizedExecutionRead read,
        HttpStatusCode status, string body)
    {
        using var http = new HttpClient(new ResponseHandler(status, body)) { BaseAddress = new Uri("http://gateway/") };
        try { await new GatewayAdapterClient(http, configuration).GetCurrentAsync(read); }
        catch (WellSiteAutoPilotException error) { return error; }
        return null;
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
            new Dictionary<string, string?> { ["baseUrl"] = "http://private-fixture" }, WindowMinutes: 60, Aggregation: "max",
            AsOfUtc: now);
        var window = new HistoricalReadResult("PumpFillage", "foresite:trends", null, "Raw", now.AddHours(-1), now,
            [Sample(40m, now.AddMinutes(-50)), Sample(45m, now.AddMinutes(-30)), Sample(55m, now.AddMinutes(-10))], false, []);
        var handler = new HistoryHandler(JsonSerializer.Serialize(window, Json));
        using var http = new HttpClient(handler) { BaseAddress = new Uri("http://gateway/") };
        var value = await new GatewayAdapterClient(http, configuration, new FixedClock(now)).GetCurrentAsync(read);
        if (value.Value != 55m || value.TimestampUtc != now.AddMinutes(-10) || value.Quality != "Uncertain" || handler.Calls != 1 ||
            value.History != new HistoryProvenance(now.AddHours(-1), now, 3, 0, 3000, now.AddMinutes(-50), now.AddMinutes(-10)))
            throw new InvalidOperationException("A history read must call the Gateway window route once and reduce it to one value with its provenance.");
        if (!handler.Body.Contains("\"startUtc\":\"2026-10-27T11:00:00+00:00\"", StringComparison.Ordinal))
            throw new InvalidOperationException("The history read did not ask for the window ending at the pinned as-of time.");

        var later = new HistoryHandler(JsonSerializer.Serialize(window, Json));
        using var retried = new HttpClient(later) { BaseAddress = new Uri("http://gateway/") };
        var again = await new GatewayAdapterClient(retried, configuration, new FixedClock(now.AddMinutes(20))).GetCurrentAsync(read);
        if (later.Body != handler.Body || again.History != value.History)
            throw new InvalidOperationException("A retry later in time must read the same window the run pinned.");
        await ExpectAsync(new GatewayAdapterClient(retried, configuration), read with { AsOfUtc = null }, "EXECUTION_READ_PLAN_INVALID");

        var paged = new HistoryHandler(
            JsonSerializer.Serialize(window with { Samples = window.Samples.Take(2).ToArray(), Truncated = true,
                NextStartUtc = now.AddMinutes(-30).AddSeconds(1) }, Json),
            JsonSerializer.Serialize(window with { StartUtc = now.AddMinutes(-30).AddSeconds(1), Samples = window.Samples.Skip(2).ToArray() }, Json));
        using var pagedHttp = new HttpClient(paged) { BaseAddress = new Uri("http://gateway/") };
        var combined = await new GatewayAdapterClient(pagedHttp, configuration, new FixedClock(now)).GetCurrentAsync(read);
        if (combined.Value != 55m || combined.History!.SampleCount != 3 || paged.Calls != 2 ||
            !paged.Body.Contains("\"startUtc\":\"2026-10-27T11:30:01+00:00\"", StringComparison.Ordinal))
            throw new InvalidOperationException("A truncated page must be followed from the provider's resume instant.");

        using var truncated = new HttpClient(new HistoryHandler(JsonSerializer.Serialize(window with { Truncated = true }, Json)))
            { BaseAddress = new Uri("http://gateway/") };
        await ExpectAsync(new GatewayAdapterClient(truncated, configuration, new FixedClock(now)), read, "EXECUTION_INPUT_HISTORY_TRUNCATED");
        using var sparse = new HttpClient(new HistoryHandler(JsonSerializer.Serialize(window with { Samples = window.Samples.Take(2).ToArray() },
            Json))) { BaseAddress = new Uri("http://gateway/") };
        await ExpectAsync(new GatewayAdapterClient(sparse, configuration, new FixedClock(now)), read, "EXECUTION_INPUT_HISTORY_SPARSE");
        using var empty = new HttpClient(new HistoryHandler(JsonSerializer.Serialize(window with { Samples = [] },
            Json))) { BaseAddress = new Uri("http://gateway/") };
        await ExpectAsync(new GatewayAdapterClient(empty, configuration, new FixedClock(now)), read, "EXECUTION_INPUT_HISTORY_EMPTY");
    }

    private static EngineeringValue Sample(decimal value, DateTimeOffset at) => new("PumpFillage", value, "%", at, "Unknown", "foresite:trends");

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class HistoryHandler(params string[] bodies) : HttpMessageHandler
    {
        public int Calls { get; private set; }
        public string Body { get; private set; } = "";

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.RequestUri!.AbsolutePath != "/api/internal/v1/adapters/foresite/history")
                throw new InvalidOperationException("A history read used the wrong Gateway route.");
            Body = await request.Content!.ReadAsStringAsync(cancellationToken);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(bodies[Math.Min(Calls++, bodies.Length - 1)], System.Text.Encoding.UTF8, "application/json")
            };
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
