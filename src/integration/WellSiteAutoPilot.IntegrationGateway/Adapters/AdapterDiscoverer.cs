using WellSiteAutoPilot.Integration.Contracts.Providers;

namespace WellSiteAutoPilot.IntegrationGateway.Adapters;

/// <summary>Lists what an adapter's system holds through the adapter's own registration.</summary>
public sealed class AdapterDiscoverer(AdapterCatalog catalog, IServiceProvider services)
{
    /// <summary>ForeSite returns every well in one response and can be slow, so discovery gets more time than a test.</summary>
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(120);

    public async Task<DiscoveryResult> DiscoverAsync(
        AdapterDescriptor descriptor, IReadOnlyDictionary<string, string?> settings, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        ArgumentNullException.ThrowIfNull(settings);
        var actingAs = BuiltInAdapterConnections.ActingAs();
        if (AdapterSettingsValidator.Validate(descriptor, settings).Count > 0)
            return new(false, [], ["The saved settings are no longer valid for this adapter."], actingAs);
        if (catalog.FindRegistration(descriptor.Key)?.Discover is not { } discover)
            return new(false, [], ["This adapter cannot list what it holds yet."], actingAs);

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(Timeout);
        return await discover(settings, services, timeout.Token);
    }
}
