namespace WellSiteAutoPilot.Integration.Contracts.Providers;

/// <summary>
/// The read rules of the installed adapters, as their own descriptors imply them: one rule for each asset type something can be
/// read from (<see cref="AdapterReadRule.ForAssetTypes"/>). The Server judges a direct read against this set and keeps no list of
/// adapters of its own, so an adapter the Gateway describes can be read from as soon as it is installed. An adapter key that two
/// descriptors claim is left out: which rule applies would be a guess.
/// </summary>
public sealed class AdapterReadRuleSet
{
    private readonly Dictionary<string, IReadOnlyList<AdapterReadRule>> byAdapter;
    private readonly Dictionary<string, AdapterDescriptor> descriptors;
    private readonly Func<Exception>? unavailable;

    private AdapterReadRuleSet(Dictionary<string, IReadOnlyList<AdapterReadRule>> byAdapter,
        Dictionary<string, AdapterDescriptor>? descriptors = null, Func<Exception>? unavailable = null)
    {
        this.byAdapter = byAdapter;
        this.descriptors = descriptors ?? new(StringComparer.OrdinalIgnoreCase);
        this.unavailable = unavailable;
    }

    /// <summary>No adapter: every direct read is refused.</summary>
    public static AdapterReadRuleSet Empty { get; } = new(new(StringComparer.OrdinalIgnoreCase));

    /// <summary>
    /// The rules could not be read. Asking for any adapter's rule throws <paramref name="failure"/>'s exception, so only work that
    /// needs a rule fails, with the reason, and work that needs none (a run of the legacy simulator, a configuration with no
    /// direct source) goes on.
    /// </summary>
    public static AdapterReadRuleSet Unavailable(Func<Exception> failure)
    {
        ArgumentNullException.ThrowIfNull(failure);
        return new(new(StringComparer.OrdinalIgnoreCase), unavailable: failure);
    }

    /// <summary>False when the rules could not be read; then every lookup throws.</summary>
    public bool IsAvailable => unavailable is null;

    public static AdapterReadRuleSet From(IEnumerable<AdapterDescriptor?> descriptors)
    {
        ArgumentNullException.ThrowIfNull(descriptors);
        var byAdapter = new Dictionary<string, IReadOnlyList<AdapterReadRule>>(StringComparer.OrdinalIgnoreCase);
        var byKey = new Dictionary<string, AdapterDescriptor>(StringComparer.OrdinalIgnoreCase);
        var claimedTwice = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var descriptor in descriptors)
        {
            if (descriptor is null || string.IsNullOrWhiteSpace(descriptor.Key)) continue;
            if (claimedTwice.Contains(descriptor.Key) || !byAdapter.TryAdd(descriptor.Key, [.. AdapterReadRule.ForAssetTypes(descriptor).Select(type => type.Rule)]))
            {
                claimedTwice.Add(descriptor.Key);
                byAdapter.Remove(descriptor.Key);
                byKey.Remove(descriptor.Key);
                continue;
            }
            byKey[descriptor.Key] = descriptor;
        }
        foreach (var key in byAdapter.Where(item => item.Value.Count == 0).Select(item => item.Key).ToArray()) byAdapter.Remove(key);
        return new(byAdapter, byKey);
    }

    /// <summary>
    /// True when the adapter is known to have something readable. Unlike <see cref="For(string?)"/> it answers false instead of
    /// throwing when the rules could not be read, so use it only where not knowing leaves an input unpinned: the worker refuses
    /// an unpinned provider read before it reaches any provider, so the answer can only hold a read back, never let one through.
    /// </summary>
    public bool KnownToRead(string? adapterKey) =>
        unavailable is null && adapterKey is not null && byAdapter.ContainsKey(adapterKey);

    /// <summary>The adapter's rules, one for each asset type something can be read from; null when nothing can be read from it.</summary>
    public IReadOnlyList<AdapterReadRule>? For(string? adapterKey)
    {
        if (unavailable is not null) throw unavailable();
        return adapterKey is not null && byAdapter.TryGetValue(adapterKey, out var rules) ? rules : null;
    }

    /// <summary>
    /// What a read failure from the adapter means (see <see cref="AdapterReadFailures"/>). Unlike the rules it never throws: when the
    /// adapters could not be read only the platform's own codes are known, so a provider's "no value" counts as a failed read, which
    /// can hold a run back but never lets a bad read through.
    /// </summary>
    public AdapterReadFailureMeaning? FailureMeaning(string? adapterKey, string? code) =>
        AdapterReadFailures.Meaning(adapterKey is not null && descriptors.TryGetValue(adapterKey, out var descriptor) ? descriptor : null, code);

    /// <summary>The rule for objects of one resource kind of the adapter; null when the adapter reads nothing from that kind.</summary>
    public AdapterReadRule? For(string? adapterKey, string? resourceKind) =>
        resourceKind is null ? null : For(adapterKey)?.FirstOrDefault(rule => string.Equals(rule.ResourceKind, resourceKind, StringComparison.Ordinal));
}
