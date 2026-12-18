using WellSiteAutoPilot.Application.Connections;
using WellSiteAutoPilot.Failures;
using WellSiteAutoPilot.Integration.Contracts.Providers;

/// <summary>
/// The Server's read rules come from the adapters the Gateway describes (no adapter list of its own): which adapters are in the
/// set, how a rule is picked for an object's resource kind, and how the shared cache reads them again and survives a Gateway
/// that is down.
/// </summary>
internal static class AdapterReadRuleSetChecks
{
    private const string MeterKind = "multiflow.meter";
    private const string TankKind = "multiflow.tank";

    public static async Task RunAsync()
    {
        SetChecks();
        await CacheChecksAsync();
        Console.WriteLine("Adapter read rule set checks passed.");
    }

    private static void SetChecks()
    {
        var multi = Describe("MultiFlow", [Read("current.flow-rate", "FlowRate", MeterKind), Read("current.level", "TankLevel", TankKind)]);
        var rules = AdapterReadRuleSet.From([multi, null, Describe(" ", [Read("current.x", "X", "blank.kind")])]);
        Check(rules.IsAvailable && rules.For("multiflow") is { Count: 2 } && rules.For(" ") is null && rules.For(null) is null,
            "An adapter with two readable asset types did not get one rule for each, or a keyless descriptor was kept.");
        // The asset's source object picks the rule: a meter serves flow rate and not tank level, and the other way round.
        Check(rules.For("MULTIFLOW", MeterKind) is { } meter && meter.AllowsCurrentRead("FlowRate", null, null) &&
            !meter.AllowsCurrentRead("TankLevel", null, null) &&
            rules.For("multiflow", TankKind) is { } tank && tank.AllowsCurrentRead("TankLevel", null, null) &&
            !tank.AllowsCurrentRead("FlowRate", null, null),
            "A rule was not picked by the source object's resource kind, or the adapter key was matched case-sensitively.");
        Check(rules.For("multiflow", "multiflow.METER") is null && rules.For("multiflow", null) is null && rules.For("other", MeterKind) is null,
            "A rule was found for a resource kind or adapter the descriptors do not name.");

        // Two descriptors claiming one key: which rule applies would be a guess, so the adapter is left out, whatever the order.
        var twice = AdapterReadRuleSet.From([multi, multi with { DisplayName = "Another" }, Describe("Other", [Read("current.y", "Y", "other.well")])]);
        Check(twice.For("multiflow") is null && twice.For("other", "other.well") is not null &&
            AdapterReadRuleSet.From([multi, multi, multi]).For("multiflow") is null,
            "An adapter key two descriptors claim was given a rule.");
        // A descriptor with nothing readable gets no rule, so the Server never pins a read for it.
        Check(AdapterReadRuleSet.From([Describe("Silent", [])]).For("silent") is null && AdapterReadRuleSet.Empty.For("multiflow") is null,
            "An adapter with no readable asset type, or the empty set, gave a rule.");

        var unavailable = AdapterReadRuleSet.Unavailable(() => new WellSiteAutoPilotException("GATEWAY_DOWN", FailureKind.DependencyUnavailable, "down"));
        Check(!unavailable.IsAvailable && Fails(() => unavailable.For("multiflow"), "GATEWAY_DOWN") &&
            Fails(() => unavailable.For("multiflow", MeterKind), "GATEWAY_DOWN"),
            "Rules that could not be read answered a lookup instead of failing with the reason.");
        // Whether an adapter is known to read never throws: rules that could not be read know no adapter, so an input that
        // needs no rule stays unpinned (the worker refuses it) instead of failing a dispatch that never reads.
        Check(rules.KnownToRead("MultiFlow") && !rules.KnownToRead("other") && !rules.KnownToRead(null) &&
            !unavailable.KnownToRead("multiflow") && !AdapterReadRuleSet.Empty.KnownToRead("multiflow"),
            "Whether an adapter is known to read was answered wrongly, or threw for rules that could not be read.");
    }

    private static async Task CacheChecksAsync()
    {
        var clock = new ManualClock(new DateTimeOffset(2026, 12, 17, 12, 0, 0, TimeSpan.Zero));
        var cache = new AdapterReadRuleCache(clock);
        var reads = 0;
        Exception? failure = null;
        var described = Describe("MultiFlow", [Read("current.flow-rate", "FlowRate", MeterKind)]);
        Task<IReadOnlyList<AdapterDescriptor>> List(CancellationToken token)
        {
            reads++;
            return failure is null ? Task.FromResult<IReadOnlyList<AdapterDescriptor>>([described]) : Task.FromException<IReadOnlyList<AdapterDescriptor>>(failure);
        }

        var first = await cache.GetAsync(List);
        clock.Now += AdapterReadRuleCache.Freshness - TimeSpan.FromSeconds(1);
        Check(reads == 1 && ReferenceEquals(first, await cache.GetAsync(List)) && first.For("multiflow", MeterKind) is not null,
            "Fresh rules were read from the Gateway again.");
        // An adapter installed on the Gateway is used once the rules are older than their freshness, without a restart.
        described = Describe("MultiFlow", [Read("current.flow-rate", "FlowRate", MeterKind), Read("current.level", "TankLevel", TankKind)]);
        clock.Now += TimeSpan.FromSeconds(1);
        Check((await cache.GetAsync(List)).For("multiflow", TankKind) is not null && reads == 2, "Stale rules were not read again.");

        // A Gateway that is down: the failure is kept only briefly, and a lookup fails with the Gateway's own reason.
        clock.Now += AdapterReadRuleCache.Freshness;
        failure = new WellSiteAutoPilotException(FailureCodes.DependencyTimeout, FailureKind.DependencyTimeout, "The gateway timed out.", true);
        var down = await cache.GetAsync(List);
        Check(reads == 3 && !down.IsAvailable && Fails(() => down.For("multiflow"), FailureCodes.DependencyTimeout) &&
            Fails(() => down.For("multiflow"), FailureCodes.DependencyTimeout),
            "A Gateway failure was not deferred to the lookup with its own reason, each time.");
        clock.Now += AdapterReadRuleCache.RetryAfter - TimeSpan.FromSeconds(1);
        await cache.GetAsync(List);
        Check(reads == 3, "A Gateway that just failed was asked again on the next request.");
        failure = new HttpRequestException("refused");
        clock.Now += TimeSpan.FromSeconds(1);
        var unknown = await cache.GetAsync(List);
        Check(reads == 4 && Fails(() => unknown.For("multiflow"), FailureCodes.DependencyUnavailable),
            "An unexpected Gateway failure was not reported as the Gateway being unavailable.");
        failure = null;
        clock.Now += AdapterReadRuleCache.RetryAfter;
        Check((await cache.GetAsync(List)).For("multiflow", MeterKind) is not null && reads == 5, "The rules were not read again once the Gateway was back.");

        // The caller's own cancellation is not a Gateway failure: it is thrown, and nothing is kept.
        clock.Now += AdapterReadRuleCache.Freshness;
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();
        failure = new OperationCanceledException(cancelled.Token);
        try
        {
            await cache.GetAsync(List, cancelled.Token);
            throw new InvalidOperationException("A cancelled read of the rules was not thrown.");
        }
        catch (OperationCanceledException) { }
        failure = null;
        Check((await cache.GetAsync(List)).IsAvailable && reads == 7, "A cancelled read was kept as the Gateway's answer.");

        var source = new GatewayAdapterReadRuleSource(new AdapterCatalogueChecks.Gateway([described]), new AdapterReadRuleCache(clock));
        Check((await source.GetAsync()).For("multiflow", TankKind) is not null, "The Gateway source did not read the adapter list.");
    }

    private static AdapterDescriptor Describe(string name, IReadOnlyList<AdapterOperationDescriptor> reads) => new(
        name.Trim().ToLowerInvariant() is { Length: > 0 } key ? key : name, name, "A test-only adapter.", 1, [],
        [new ProviderCapability(ProviderCapabilityKind.CurrentData, "Current values")], Operations: reads);

    private static AdapterOperationDescriptor Read(string key, string quantity, string resourceKind) =>
        EngineeringOperationSchemas.Current(key, quantity, "Test read.", quantity, resourceKind, null, "UTC", "Source quality", 6);

    private static bool Fails(Action lookup, string code)
    {
        try { lookup(); }
        catch (WellSiteAutoPilotException error) when (error.Code == code) { return true; }
        return false;
    }

    private static void Check(bool valid, string message) { if (!valid) throw new InvalidOperationException(message); }

    private sealed class ManualClock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;

        public override DateTimeOffset GetUtcNow() => Now;
    }
}
