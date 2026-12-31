using WellSiteAutoPilot.Integration.Contracts.Providers;

namespace WellSiteAutoPilot.Application.Connections;

/// <summary>An installed adapter's key and the name it gives itself in its descriptor, such as "foresite" and "ForeSite".</summary>
public sealed record AdapterName(string Key, string DisplayName);

/// <summary>
/// The names the installed adapters give themselves, so a screen that holds only an adapter key (a draft's provider, a
/// connection's system, the source of a reading) can name the provider as the adapter does. Nothing here names an adapter:
/// a provider installed on the Gateway is named by its own descriptor.
/// The names are read from the Gateway again once they are older than <see cref="Freshness"/>. A read that fails keeps the
/// names last read and is tried again after <see cref="RetryAfter"/>, so a Gateway that is briefly down does not turn every
/// provider name back into its key. Before the first successful read the list is empty.
/// </summary>
public sealed class AdapterNameCache(TimeProvider clock)
{
    public static readonly TimeSpan Freshness = TimeSpan.FromSeconds(60);
    public static readonly TimeSpan RetryAfter = TimeSpan.FromSeconds(5);

    private sealed record Snapshot(IReadOnlyList<AdapterName> Names, DateTimeOffset ReadAtUtc, bool Failed);

    private volatile Snapshot? last;

    public async Task<IReadOnlyList<AdapterName>> GetAsync(
        Func<CancellationToken, Task<IReadOnlyList<AdapterDescriptor>>> listAdapters, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(listAdapters);
        var now = clock.GetUtcNow();
        if (last is { } cached && now >= cached.ReadAtUtc &&
            now - cached.ReadAtUtc < (cached.Failed ? RetryAfter : Freshness)) return cached.Names;
        // Two requests may both read the Gateway when the names expire; each gets a complete list and the later one is kept.
        Snapshot next;
        try
        {
            next = new(From(await listAdapters(cancellationToken)), clock.GetUtcNow(), false);
        }
        catch (Exception failure) when (failure is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            next = new(last?.Names ?? [], clock.GetUtcNow(), true);
        }
        last = next;
        return next.Names;
    }

    /// <summary>One name per adapter key (keys compare without case), in name order. A descriptor without a name is left out.</summary>
    public static IReadOnlyList<AdapterName> From(IEnumerable<AdapterDescriptor> descriptors)
    {
        ArgumentNullException.ThrowIfNull(descriptors);
        return
        [
            .. descriptors
                .Where(descriptor => !string.IsNullOrWhiteSpace(descriptor.Key) && !string.IsNullOrWhiteSpace(descriptor.DisplayName))
                .DistinctBy(descriptor => descriptor.Key.Trim(), StringComparer.OrdinalIgnoreCase)
                .Select(descriptor => new AdapterName(descriptor.Key.Trim(), descriptor.DisplayName.Trim()))
                .OrderBy(name => name.DisplayName, StringComparer.OrdinalIgnoreCase)
                .ThenBy(name => name.Key, StringComparer.Ordinal),
        ];
    }
}
