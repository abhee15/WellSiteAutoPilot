using System.Net;
using System.Text;
using WellSiteAutoPilot.Failures;
using WellSiteAutoPilot.Integration.Contracts.Providers;
using WellSiteAutoPilot.Integration.ForeSite;
using WellSiteAutoPilot.IntegrationGateway.Providers;

// The read budget is the operation's declared Limits.TimeoutSeconds; the clock is manual so no check waits.
internal static class ReadBudgetChecks
{
    private const string Setpoints = """
        {"WellId":776,"SetPointsList":[{"ElementId":"POLoadSP","UnitKey":"%","Value":"30","IsHidden":false}],"ErrorMessage":"success"}
        """;

    public static async Task RunAsync()
    {
        var setpoint = ForeSiteAdapter.CurrentReadTimeout(AdapterReadRules.EngineeringSetpointCapability);
        if (setpoint != TimeSpan.FromSeconds(20) || ForeSiteAdapter.CurrentReadTimeout(null) != TimeSpan.FromSeconds(ForeSiteAdapter.DefaultReadTimeoutSeconds))
            throw new InvalidOperationException("A current read's budget must come from its declared operation limits.");
        if (ForeSiteAdapter.Descriptor.ReadOperations().Any(operation => operation.Limits.TimeoutSeconds > MeasurementReadBudgets.GatewayMaximumSeconds) ||
            !(TimeSpan.FromSeconds(MeasurementReadBudgets.GatewayMaximumSeconds) < MeasurementReadBudgets.ServerDeadline &&
              MeasurementReadBudgets.ServerDeadline < MeasurementReadBudgets.WorkerDeadline))
            throw new InvalidOperationException("Gateway budget must stay below the Server deadline, which must stay below the Worker's.");

        var slowSetpoint = await ReadAfter(TimeSpan.FromSeconds(7), AdapterReadRules.EngineeringSetpointCapability, "SetPoints:POLoadSP");
        if (slowSetpoint.Error is not null || slowSetpoint.Value?.Value != 30m)
            throw new InvalidOperationException("A 7 second setpoint answer must be accepted within its 20 second budget.");

        var slowScalar = await ReadAfter(TimeSpan.FromSeconds(7), null, "PumpFillage");
        if (slowScalar.Error is not { Code: "FORESITE_READ_TIMEOUT", Kind: FailureKind.DependencyTimeout })
            throw new InvalidOperationException("A 7 second answer must time out a 6 second operation as a dependency timeout.");
        Console.WriteLine("ForeSite read budgets: per-operation timeout from the descriptor, layer ordering and timeout classification passed.");
    }

    private static async Task<(EngineeringValue? Value, WellSiteAutoPilotException? Error)> ReadAfter(TimeSpan delay, string? capability, string quantity)
    {
        var clock = new ManualClock();
        var handler = new Slow();
        using var pool = new ForeSiteConnectionMeasurements(new Factory(handler), clock);
        var request = new ConnectionMeasurementRequest(Guid.NewGuid(), 1, new() { ["baseUrl"] = "http://a/prefix" }, "776", quantity, capability);
        var read = pool.ReadAsync(request, CancellationToken.None);
        await handler.Started.Task;
        clock.Advance(delay);
        handler.Release.TrySetResult();
        try { return (await read, null); }
        catch (WellSiteAutoPilotException error) { return (null, error); }
    }

    private sealed class Factory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }

    private sealed class Slow : HttpMessageHandler
    {
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("CreateToken", StringComparison.Ordinal))
                return new HttpResponseMessage(HttpStatusCode.OK);
            Started.TrySetResult();
            await Release.Task.WaitAsync(cancellationToken);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Setpoints, Encoding.UTF8, "application/json") };
        }
    }

    private sealed class ManualClock : TimeProvider
    {
        private readonly List<Timer> _timers = [];
        private DateTimeOffset _now = new(2026, 11, 28, 0, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => _now;

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var timer = new Timer(callback, state, _now + dueTime);
            _timers.Add(timer);
            return timer;
        }

        public void Advance(TimeSpan span)
        {
            _now += span;
            foreach (var timer in _timers.Where(timer => timer.Due <= _now && !timer.Fired).ToArray()) timer.Fire();
        }

        private sealed class Timer(TimerCallback callback, object? state, DateTimeOffset due) : ITimer
        {
            public DateTimeOffset Due { get; } = due;
            public bool Fired { get; private set; }
            public void Fire() { Fired = true; callback(state); }
            public bool Change(TimeSpan dueTime, TimeSpan period) => false;
            public void Dispose() => Fired = true;
            public ValueTask DisposeAsync() { Dispose(); return ValueTask.CompletedTask; }
        }
    }
}
