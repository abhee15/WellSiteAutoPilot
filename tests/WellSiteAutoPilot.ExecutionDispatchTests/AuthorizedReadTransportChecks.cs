using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using NATS.Client.Core;
using WellSiteAutoPilot.Application.Connections;
using WellSiteAutoPilot.Application.Executions;
using WellSiteAutoPilot.Failures;
using WellSiteAutoPilot.Infrastructure.Messaging;
using WellSiteAutoPilot.Integration.Contracts.Providers;
using WellSiteAutoPilot.Messaging.Contracts.Execution;
using WellSiteAutoPilot.Messaging.Nats;
using WellSiteAutoPilot.Tests.Shared;
using WellSiteAutoPilot.Worker.DotNet.Execution;

internal static class AuthorizedReadTransportChecks
{
    public static async Task RunAsync()
    {
        await using var connection = new NatsConnection(NatsConnectionOptions.Create(
            Environment.GetEnvironmentVariable("WSA_NATS_URL") ?? "nats://127.0.0.1:4222",
            Environment.GetEnvironmentVariable("WSA_NATS_TOKEN")));
        await connection.ConnectAsync();
        var repository = new Reads();
        var gateway = new Gateway();
        var services = new ServiceCollection().AddSingleton<IExecutionReadRepository>(repository)
            .AddSingleton<IExecutionMeasurementGateway>(gateway)
            .AddSingleton<IAdapterReadRuleSource>(new FixedReadRuleSource(AdapterReadRuleSet.From([new AdapterDescriptor("acme", "Acme", "Made up for this check.", 1, [], [],
                ReadFailures: [new("ACME_READING_EMPTY", AdapterReadFailureMeaning.NoValue), new("ACME_READING_BAD", AdapterReadFailureMeaning.InvalidValue)])])));
        await using var provider = services.BuildServiceProvider();
        using var consumer = new ExecutionMeasurementReadConsumer(provider.GetRequiredService<IServiceScopeFactory>(), connection,
            NullLogger<ExecutionMeasurementReadConsumer>.Instance);
        await consumer.StartAsync(CancellationToken.None);
        await connection.PingAsync();
        using var http = new HttpClient { BaseAddress = new Uri("http://127.0.0.1:1") };
        var client = new GatewayDataClient(http, connection);
        var input = new ExecutionInputBindingV2("fillage", Guid.NewGuid(), "forged-provider", "forged-id", "forged-quantity",
            "Current", "%", 60, false, "{}", new(repository.Plan, Guid.NewGuid(), 999, Guid.NewGuid(), "forged-kind"));
        EngineeringValue? value = null;
        // Wait for subscription registration without a fixed CI timing assumption.
        for (var attempt = 0; attempt < 25 && value is null; attempt++)
        {
            try { value = await client.GetCurrentAsync(repository.Execution, input); }
            catch (NatsNoRespondersException) { await Task.Delay(20); }
        }
        if (value?.Value != 82 || value.Quantity != "PumpFillage" || gateway.Last?.ExternalId != "42" ||
            gateway.Last.ConnectionRevision != 1 || repository.ReadCount != 1)
            throw new InvalidOperationException("The worker supplied routing authority or read plan RPC failed.");
        try
        {
            await client.GetCurrentAsync(Guid.NewGuid(), input);
            throw new InvalidOperationException("Mismatched execution was accepted.");
        }
        catch (WellSiteAutoPilotException error) when (error.Code == "EXECUTION_READ_PLAN_INVALID" && !error.Message.Contains("private", StringComparison.Ordinal)) { }
        if (gateway.ReadCount != 1) throw new InvalidOperationException("Rejected plan reached the Gateway.");

        // The Server, not the worker, says whether a refusal means "no value": from the adapter's own declared codes and the
        // platform's input codes. Only that answer reaches the engine as NotFound, which is all it may leave an optional input out on.
        foreach (var (code, kind) in new[] { ("ACME_READING_EMPTY", FailureKind.NotFound), ("EXECUTION_INPUT_SETPOINT_MISSING", FailureKind.NotFound),
                     ("ACME_READING_BAD", FailureKind.DependencyUnavailable), ("ACME_UNAVAILABLE", FailureKind.DependencyUnavailable),
                     ("FORESITE_MEASUREMENT_MISSING", FailureKind.DependencyUnavailable) })
        {
            gateway.Failure = code;
            try
            {
                await client.GetCurrentAsync(repository.Execution, input);
                throw new InvalidOperationException($"A refused read ({code}) returned a value.");
            }
            catch (WellSiteAutoPilotException error) when (error.Code == code)
            {
                if (error.Kind != kind) throw new InvalidOperationException($"{code} from the acme adapter reached the worker as {error.Kind}, not {kind}.");
            }
        }
        // ADR-014: the provider's own words cross the broker beside the code, for "no value" and failures alike; the safe detail stays.
        foreach (var (code, kind) in new[] { ("ACME_READING_EMPTY", FailureKind.NotFound), ("ACME_UNAVAILABLE", FailureKind.DependencyUnavailable) })
        {
            gateway.Failure = code;
            gateway.ProviderMessage = "Controller link is down.";
            try
            {
                await client.GetCurrentAsync(repository.Execution, input);
                throw new InvalidOperationException($"A refused read ({code}) returned a value.");
            }
            catch (WellSiteAutoPilotException error) when (error.Code == code && error.Kind == kind)
            {
                if (error.ProviderMessage != "Controller link is down." || error.Message.Contains("fixture", StringComparison.Ordinal))
                    throw new InvalidOperationException($"{code} lost the provider's message or carried the Server's detail to the worker.");
            }
        }
        gateway.ProviderMessage = null;
        await consumer.StopAsync(CancellationToken.None);
        Console.WriteLine("Authenticated broker read RPC uses durable IDs only, ignores forged routing, returns safe failures and excludes settings from worker replies; " +
                          "a refusal reaches the engine as \"no value\" only when the adapter declares its code so.");
    }
    private sealed class Reads : IExecutionReadRepository
    {
        public Guid Execution { get; } = Guid.NewGuid();
        public Guid Plan { get; } = Guid.NewGuid();
        public int ReadCount { get; private set; }
        public Task<AuthorizedExecutionRead> ResolveReadAsync(Guid executionId, Guid readPlanId, CancellationToken cancellationToken = default)
        {
            if (executionId != Execution || readPlanId != Plan)
                throw new WellSiteAutoPilotException("EXECUTION_READ_PLAN_INVALID", FailureKind.Authorization, "private details");
            ReadCount++;
            return Task.FromResult(new AuthorizedExecutionRead("acme", Guid.NewGuid(), 1, "42", "PumpFillage",
                new Dictionary<string, string?> { ["baseUrl"] = "http://private/", ["credentialReference"] = "private" }));
        }
    }
    private sealed class Gateway : IExecutionMeasurementGateway
    {
        public AuthorizedExecutionRead? Last { get; private set; }
        public int ReadCount { get; private set; }
        public string? Failure { get; set; }
        public string? ProviderMessage { get; set; }
        public Task<EngineeringValue> GetCurrentAsync(AuthorizedExecutionRead read, CancellationToken cancellationToken = default)
        {
            Last = read;
            ReadCount++;
            if (Failure is not null) throw new WellSiteAutoPilotException(Failure, FailureKind.DependencyUnavailable, "The fixture refused this read.")
                { ProviderMessage = ProviderMessage };
            return Task.FromResult(new EngineeringValue(read.Quantity, 82, "%", DateTimeOffset.UtcNow, "Good", "fixture"));
        }
    }
}
