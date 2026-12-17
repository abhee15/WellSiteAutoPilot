using WellSiteAutoPilot.Failures;
using WellSiteAutoPilot.Integration.Contracts.Providers;

namespace WellSiteAutoPilot.Application.Connections;

/// <summary>
/// The read rules of the adapters the Gateway has installed, from their descriptors. The Server judges a direct read (pinning a
/// configured execution's sources, checking a direct source) against them instead of a list of adapters of its own.
/// </summary>
public interface IAdapterReadRuleSource
{
    Task<AdapterReadRuleSet> GetAsync(CancellationToken cancellationToken = default);
}

/// <summary>
/// The rules last read from the Gateway, shared by every request. They are read again once they are older than
/// <see cref="Freshness"/>, so an adapter installed or upgraded on the Gateway is used within that time without a Server restart.
/// A failed read is kept for <see cref="RetryAfter"/> only, so a Gateway that is down is not asked on every request, and it is
/// returned as an unavailable set: only work that needs a rule fails, with the Gateway's own reason.
/// </summary>
public sealed class AdapterReadRuleCache(TimeProvider clock)
{
    public static readonly TimeSpan Freshness = TimeSpan.FromSeconds(60);
    public static readonly TimeSpan RetryAfter = TimeSpan.FromSeconds(5);

    private sealed record Snapshot(AdapterReadRuleSet Rules, DateTimeOffset ReadAtUtc);

    private volatile Snapshot? last;

    public async Task<AdapterReadRuleSet> GetAsync(
        Func<CancellationToken, Task<IReadOnlyList<AdapterDescriptor>>> listAdapters, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(listAdapters);
        var now = clock.GetUtcNow();
        if (last is { } cached && now >= cached.ReadAtUtc &&
            now - cached.ReadAtUtc < (cached.Rules.IsAvailable ? Freshness : RetryAfter)) return cached.Rules;
        // Two requests may both read the Gateway when the rules expire; each gets a complete set and the later one is kept.
        AdapterReadRuleSet rules;
        try
        {
            rules = AdapterReadRuleSet.From(await listAdapters(cancellationToken));
        }
        catch (Exception failure) when (failure is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            rules = AdapterReadRuleSet.Unavailable(Reason(failure));
        }
        last = new(rules, clock.GetUtcNow());
        return rules;
    }

    // Each refusal gets its own exception: the set is shared by concurrent requests, and one exception must not be thrown twice.
    private static Func<Exception> Reason(Exception failure) => failure is WellSiteAutoPilotException known
        ? () => new WellSiteAutoPilotException(known.Code, known.Kind, known.SafeDetail, known.Retryable)
        : () => new WellSiteAutoPilotException(FailureCodes.DependencyUnavailable, FailureKind.DependencyUnavailable,
            "The integration gateway's adapters could not be read. Try again shortly.", true);
}

/// <summary>The installed adapters' read rules, through the Gateway's adapter list and the shared cache.</summary>
public sealed class GatewayAdapterReadRuleSource(IGatewayAdapters gateway, AdapterReadRuleCache cache) : IAdapterReadRuleSource
{
    public Task<AdapterReadRuleSet> GetAsync(CancellationToken cancellationToken = default) =>
        cache.GetAsync(gateway.ListAsync, cancellationToken);
}
