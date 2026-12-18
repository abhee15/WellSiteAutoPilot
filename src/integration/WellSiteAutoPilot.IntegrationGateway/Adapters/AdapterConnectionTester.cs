using WellSiteAutoPilot.Integration.Contracts.Providers;

namespace WellSiteAutoPilot.IntegrationGateway.Adapters;

/// <summary>Tries a connection's settings against the outside system through the adapter's own registration.</summary>
public sealed class AdapterConnectionTester(AdapterCatalog catalog, IServiceProvider services)
{
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    /// <summary>The plain client adapters use to reach their systems.</summary>
    public const string ClientName = "adapter-test";

    /// <summary>The client that presents the Gateway's own Windows identity.</summary>
    public const string WindowsClientName = "adapter-test-windows";

    public async Task<AdapterTestResult> TestAsync(
        AdapterDescriptor descriptor, IReadOnlyDictionary<string, string?> settings, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        ArgumentNullException.ThrowIfNull(settings);
        if (AdapterSettingsValidator.Validate(descriptor, settings).Count > 0)
            return new(AdapterTestOutcomes.NeedsAttention, "The saved settings are no longer valid for this adapter.",
                BuiltInAdapterConnections.ActingAs());

        return catalog.FindRegistration(descriptor.Key)?.Test is { } test
            ? await test(settings, services, cancellationToken)
            : new(AdapterTestOutcomes.NeedsAttention, "This adapter cannot be tested yet.", BuiltInAdapterConnections.ActingAs());
    }
}
