using System.Net;
using System.Text;
using System.Text.Json;
using WellSiteAutoPilot.Failures;
using WellSiteAutoPilot.Messaging.Contracts.Execution;
using WellSiteAutoPilot.Worker.DotNet.Execution;

internal static class FailureDiagnosticChecks
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    public static async Task RunAsync(ExecutionRequestedV2 request, DateTimeOffset now)
    {
        foreach (var (kind, expected) in new[] { ("ControllerScan", "EXECUTION_INPUT_STALE"),
            ("UnverifiedScan", "EXECUTION_INPUT_TIMESTAMP_UNVERIFIED") })
        {
            using var http = new HttpClient(new BadMeasurement(now.AddMinutes(-10), kind)) { BaseAddress = new Uri("http://fixture") };
            var engine = new ModuleExecutionEngine(new GatewayDataClient(http), new BuiltInLogicModuleResolver());
            var many = request with { ModuleId = "weatherford.sample-shadow-read", Inputs = Enumerable.Range(0, 100).Select(i => request.Inputs.First() with
                { RequirementId = "input-" + i, MaximumAgeSeconds = 60 }).ToArray() };
            try
            {
                await engine.ExecuteObservedAsync(many, "diagnostic-bounds", now);
                throw new InvalidOperationException("Stale inputs reached the module.");
            }
            catch (WellSiteAutoPilotException error) when (error.Code == expected)
            {
                var observations = error.Data.Values.OfType<ExecutionInputDiagnosticV1[]>().Single();
                var json = JsonSerializer.Serialize(observations, JsonOptions);
                if (observations.Length != 64 || observations.Any(item => item.Value != 80 || item.OutcomeCode != expected || item.TimestampKind != kind || item.Quality != "Good") ||
                    json.Contains("SECRET", StringComparison.Ordinal) || json.Contains("providerMapping", StringComparison.Ordinal))
                    throw new InvalidOperationException("Failed-input diagnostics lost observations, bounds or secret exclusion.");
            }
        }
        await ProviderMessagesAsync(request, now);
        await UnitMismatchAsync(request, now);
        Console.WriteLine("Failed-input evidence preserves stale values and reasons, the unit a refused reading came in, caps observations at 64 and excludes raw provider metadata.");
    }

    /// <summary>
    /// ADR-014, gap 42: a refused read's provider message reaches the run's evidence beside its code, normalized, and within a
    /// budget that never crowds out a row (the stored evidence is dropped whole above 32 KiB).
    /// </summary>
    private static async Task ProviderMessagesAsync(ExecutionRequestedV2 request, DateTimeOffset now)
    {
        var refusing = new RefusingReader("Failed to execute UIS command GETSPDATA on well 10.\r\n" + new string('m', 700));
        var engine = new ModuleExecutionEngine(refusing, new BuiltInLogicModuleResolver());
        var many = request with { ModuleId = "weatherford.sample-shadow-read", Inputs = Enumerable.Range(0, 64).Select(i => request.Inputs.First() with
            { RequirementId = "input-" + i }).ToArray() };
        try
        {
            await engine.ExecuteObservedAsync(many, "provider-messages", now);
            throw new InvalidOperationException("Refused inputs reached the module.");
        }
        catch (WellSiteAutoPilotException error) when (error.Code == "FORESITE_SETPOINTS_ERROR")
        {
            var observations = error.Data.Values.OfType<ExecutionInputDiagnosticV1[]>().Single();
            var carried = observations.Where(item => item.ProviderMessage is not null).ToArray();
            var json = JsonSerializer.Serialize(observations, JsonOptions);
            if (observations.Length != 64 || observations.Any(item => item.OutcomeCode != "FORESITE_SETPOINTS_ERROR") ||
                carried.Length == 0 || carried.Length == 64 ||
                carried.Any(item => item.ProviderMessage!.Length != ProviderMessages.MaximumLength ||
                    !item.ProviderMessage.StartsWith("Failed to execute UIS command GETSPDATA on well 10. mmm", StringComparison.Ordinal)) ||
                json.Length > 32768)
                throw new InvalidOperationException("Provider messages must reach the evidence normalized and within budget: " +
                    carried.Length + " carried, " + json.Length + " bytes.");
        }
    }

    /// <summary>
    /// Gap 62: a reading refused only for its unit keeps the unit the provider reported, so run details can say what it came in.
    /// The worker never states the declared unit; the Server adds that from the run's own snapshot.
    /// </summary>
    private static async Task UnitMismatchAsync(ExecutionRequestedV2 request, DateTimeOffset now)
    {
        var engine = new ModuleExecutionEngine(new ReportingReader("second", now), new BuiltInLogicModuleResolver());
        var one = request with { ModuleId = "weatherford.sample-shadow-read", Inputs = [request.Inputs.First() with { CanonicalUnit = "s" }] };
        try
        {
            await engine.ExecuteObservedAsync(one, "unit-mismatch", now);
            throw new InvalidOperationException("A reading in the wrong unit reached the module.");
        }
        catch (WellSiteAutoPilotException error) when (error.Code == "EXECUTION_INPUT_UNIT_MISMATCH")
        {
            var observation = error.Data.Values.OfType<ExecutionInputDiagnosticV1[]>().Single().Single();
            if (observation is not { Unit: "second", Value: 42m, OutcomeCode: "EXECUTION_INPUT_UNIT_MISMATCH", DeclaredUnit: null })
                throw new InvalidOperationException("A unit mismatch must keep the reported unit and leave the declared unit to the Server: " +
                    JsonSerializer.Serialize(observation, JsonOptions));
        }
    }

    private sealed class ReportingReader(string unit, DateTimeOffset now) : IExecutionInputReader
    {
        public Task<WellSiteAutoPilot.Integration.Contracts.Providers.EngineeringValue> GetCurrentAsync(Guid executionId,
            ExecutionInputBindingV2 input, CancellationToken cancellationToken = default) =>
            Task.FromResult(new WellSiteAutoPilot.Integration.Contracts.Providers.EngineeringValue(input.Quantity, 42m, unit,
                now.AddSeconds(-5), "Good", "fixture", now));

        public Task<WellSiteAutoPilot.Integration.Contracts.Providers.EngineeringValue> GetCurrentAsync(string assetExternalId,
            string quantity, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    private sealed class RefusingReader(string providerMessage) : IExecutionInputReader
    {
        public Task<WellSiteAutoPilot.Integration.Contracts.Providers.EngineeringValue> GetCurrentAsync(Guid executionId,
            ExecutionInputBindingV2 input, CancellationToken cancellationToken = default) =>
            throw new WellSiteAutoPilotException("FORESITE_SETPOINTS_ERROR", FailureKind.DependencyUnavailable,
                "The authorized execution input could not be acquired.") { ProviderMessage = providerMessage };

        public Task<WellSiteAutoPilot.Integration.Contracts.Providers.EngineeringValue> GetCurrentAsync(string assetExternalId,
            string quantity, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }
    private sealed class BadMeasurement(DateTimeOffset time, string timestampKind) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(new
            { quantity = "PumpFillage", value = 80, unit = "%", timestampUtc = time, quality = "Good", source = "SECRET-provider-response", timestampKind, retrievedAtUtc = time.AddMinutes(10) }, JsonOptions),
                Encoding.UTF8, "application/json") });
    }
}
