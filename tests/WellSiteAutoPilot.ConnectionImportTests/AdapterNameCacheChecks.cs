using WellSiteAutoPilot.Application.Connections;
using WellSiteAutoPilot.Integration.Contracts.Providers;
using WellSiteAutoPilot.IntegrationGateway.Adapters;
using WellSiteAutoPilot.IntegrationGateway.Providers;

/// <summary>
/// A provider is named by its own descriptor wherever the app holds only its key, and the names survive a Gateway that is
/// briefly down. Nothing here names a provider for the app: the shipped adapters are checked only as examples of it.
/// </summary>
internal static class AdapterNameCacheChecks
{
    public static async Task RunAsync()
    {
        // Each shipped adapter gives its own proper name, and the names come from the descriptors alone.
        var shipped = AdapterNameCache.From(new AdapterCatalog(new SimulatedCygNetClient(new HttpClient())).List())
            .ToDictionary(name => name.Key, name => name.DisplayName, StringComparer.Ordinal);
        Check(shipped.GetValueOrDefault("foresite") == "ForeSite" && shipped.GetValueOrDefault("cygnet") == "CygNet",
            "A shipped adapter is not named as it names itself: " + string.Join(", ", shipped.Select(pair => pair.Key + "=" + pair.Value)));
        Check(shipped.All(pair => pair.Value.Trim().Length > 0), "A shipped adapter has no name to show.");

        // A provider the app has never heard of is named by its descriptor; duplicates and nameless descriptors are dropped.
        var fake = Describe("fakeflow", "Fake flow");
        var listed = AdapterNameCache.From([fake, Describe("FAKEFLOW", "Other"), Describe("zeta", " "), Describe("alpha", " Alpha meters ")]);
        Check(listed.Select(name => name.Key + "=" + name.DisplayName).SequenceEqual(["alpha=Alpha meters", "fakeflow=Fake flow"]),
            "The names are not one trimmed name per key, in name order: " + string.Join(", ", listed.Select(name => name.Key + "=" + name.DisplayName)));

        var clock = new ManualClock(new DateTimeOffset(2026, 12, 31, 12, 0, 0, TimeSpan.Zero));
        var cache = new AdapterNameCache(clock);
        var reads = 0;
        Exception? failure = new HttpRequestException("refused");
        IReadOnlyList<AdapterDescriptor> installed = [fake];
        Task<IReadOnlyList<AdapterDescriptor>> List(CancellationToken token)
        {
            reads++;
            return failure is null ? Task.FromResult(installed) : Task.FromException<IReadOnlyList<AdapterDescriptor>>(failure);
        }

        // Before the Gateway has ever answered there are no names, and the Gateway is not asked again at once.
        Check((await cache.GetAsync(List)).Count == 0 && reads == 1, "A Gateway that never answered produced names.");
        clock.Now += AdapterNameCache.RetryAfter - TimeSpan.FromSeconds(1);
        await cache.GetAsync(List);
        Check(reads == 1, "A Gateway that just failed was asked again on the next request.");

        failure = null;
        clock.Now += TimeSpan.FromSeconds(1);
        var first = await cache.GetAsync(List);
        Check(reads == 2 && first.Single().DisplayName == "Fake flow", "The names were not read once the Gateway answered.");
        clock.Now += AdapterNameCache.Freshness - TimeSpan.FromSeconds(1);
        Check(ReferenceEquals(first, await cache.GetAsync(List)) && reads == 2, "Fresh names were read from the Gateway again.");

        // An adapter installed on the Gateway is named once the names are older than their freshness, without a restart.
        installed = [fake, Describe("alpha", "Alpha meters")];
        clock.Now += TimeSpan.FromSeconds(1);
        Check((await cache.GetAsync(List)).Count == 2 && reads == 3, "Stale names were not read again.");

        // A Gateway that goes down keeps the names last read, and is asked again only after the retry delay.
        failure = new HttpRequestException("refused");
        clock.Now += AdapterNameCache.Freshness;
        var down = await cache.GetAsync(List);
        Check(reads == 4 && down.Count == 2, "A Gateway failure dropped the names last read.");
        clock.Now += AdapterNameCache.RetryAfter;
        Check((await cache.GetAsync(List)).Count == 2 && reads == 5, "A Gateway that stayed down was not asked again after the delay.");

        // The caller's own cancellation is not a Gateway failure: it is thrown, and the names are kept as they were.
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();
        failure = new OperationCanceledException(cancelled.Token);
        clock.Now += AdapterNameCache.RetryAfter;
        try
        {
            await cache.GetAsync(List, cancelled.Token);
            throw new InvalidOperationException("A cancelled read of the names was not thrown.");
        }
        catch (OperationCanceledException) { }
        failure = null;
        Check((await cache.GetAsync(List)).Count == 2 && reads == 7, "A cancelled read was kept as the Gateway's answer.");
    }

    private static AdapterDescriptor Describe(string key, string name) => new(
        key, name, "A test-only adapter.", 1, [], [new ProviderCapability(ProviderCapabilityKind.CurrentData, "Current values")]);

    private static void Check(bool valid, string message) { if (!valid) throw new InvalidOperationException(message); }

    private sealed class ManualClock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;

        public override DateTimeOffset GetUtcNow() => Now;
    }
}
