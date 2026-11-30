using System.Diagnostics;
using WellSiteAutoPilot.Failures;
using WellSiteAutoPilot.Integration.Contracts.Providers;
using WellSiteAutoPilot.Integration.CygNet.Adapter;
using WellSiteAutoPilot.IntegrationGateway.Providers;

// A read's budget is its operation's declared Limits.TimeoutSeconds; a client that never answers must fail inside it.
internal static class ReadBudgetChecks
{
    private static readonly Dictionary<string, string?> Settings = new() { ["domain"] = "1", ["siteService"] = "SITE.UIS" };

    public static async Task RunAsync()
    {
        var client = new Hanging();
        var operations = CygNetAdapter.Describe(client).ReadOperations();
        if (operations.Any(operation => operation.Limits.TimeoutSeconds is null or > MeasurementReadBudgets.GatewayMaximumSeconds) ||
            operations.Where(operation => operation.Capability is ProviderCapabilityKind.CurrentData or ProviderCapabilityKind.HistoricalData)
                .Any(operation => operation.Limits.TimeoutSeconds != CygNetAdapter.ReadTimeoutSeconds))
            throw new InvalidOperationException("CygNet current and history operations must declare the read budget and none may exceed the Gateway maximum.");
        if (CygNetAdapter.ReadTimeout(client, "current.pumpfillage") != TimeSpan.FromSeconds(CygNetAdapter.ReadTimeoutSeconds) ||
            CygNetAdapter.ReadTimeout(client, "history.pumpfillage") != TimeSpan.FromSeconds(CygNetAdapter.ReadTimeoutSeconds))
            throw new InvalidOperationException("The read budget must come from the operation descriptor.");

        var measurements = new CygNetConnectionMeasurements(client);
        var start = new DateTimeOffset(2026, 11, 1, 0, 0, 0, TimeSpan.Zero);
        var clock = Stopwatch.StartNew();
        var current = Capture(() => measurements.ReadAsync(
            new(Guid.NewGuid(), 1, Settings, "SITE.UIS::WELL_001", "PumpFillage"), CancellationToken.None));
        var history = Capture(() => measurements.ReadHistoryAsync(new(Guid.NewGuid(), 1, Settings,
            new("SITE.UIS::WELL_001", "PumpFillage", start, start.AddHours(1), 10)), CancellationToken.None));
        var errors = await Task.WhenAll(current, history);
        var margin = TimeSpan.FromSeconds(MeasurementReadBudgets.LayerMarginSeconds);
        if (errors.Any(error => error is not { Code: "CYGNET_READ_TIMEOUT", Kind: FailureKind.DependencyTimeout }) ||
            clock.Elapsed < TimeSpan.FromSeconds(CygNetAdapter.ReadTimeoutSeconds) - margin ||
            clock.Elapsed > TimeSpan.FromSeconds(CygNetAdapter.ReadTimeoutSeconds) + margin)
            throw new InvalidOperationException($"A hanging CygNet read must time out as a dependency timeout inside its budget (took {clock.Elapsed}).");
        Console.WriteLine("CygNet read budgets: per-operation timeout from the descriptor, current and history timeouts passed.");
    }

    private static async Task<WellSiteAutoPilotException?> Capture(Func<Task> read)
    {
        try { await read(); return null; }
        catch (WellSiteAutoPilotException error) { return error; }
    }

    private sealed class Hanging : ICygNetClient, ICygNetHistoryClient
    {
        public Task<IReadOnlyList<CygNetFacilityTag>> CheckAsync(CygNetConnection connection, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<CygNetFacilityList> ListFacilitiesAsync(CygNetConnection connection, CancellationToken cancellationToken) => throw new NotSupportedException();

        public async Task<EngineeringValue> ReadCurrentAsync(CygNetConnection connection, CygNetFacilityTag facility, string quantity, CancellationToken cancellationToken)
        {
            await Task.Delay(Timeout.Infinite, cancellationToken);
            throw new InvalidOperationException("Unreachable.");
        }

        public async Task<HistoricalReadResult> ReadHistoryAsync(CygNetConnection connection, CygNetFacilityTag facility, HistoricalReadRequest request, CancellationToken cancellationToken)
        {
            await Task.Delay(Timeout.Infinite, cancellationToken);
            throw new InvalidOperationException("Unreachable.");
        }
    }
}
