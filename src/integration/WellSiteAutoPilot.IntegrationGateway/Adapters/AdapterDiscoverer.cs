using System.Net.Http.Json;
using WellSiteAutoPilot.Integration.Contracts.Providers;
using WellSiteAutoPilot.Integration.CygNet.Adapter;
using WellSiteAutoPilot.Integration.ForeSite;
using WellSiteAutoPilot.Integration.PetroVisor;

namespace WellSiteAutoPilot.IntegrationGateway.Adapters;

/// <summary>Lists what an adapter's system holds. One branch per adapter that can discover, next to its descriptor.</summary>
public sealed partial class AdapterDiscoverer(
    IHttpClientFactory clients, IPetroVisorSessionFactory petroVisorSessions, ICygNetClient cygNet,
    ILogger<AdapterDiscoverer>? log = null)
{
    /// <summary>ForeSite returns every well in one response and can be slow, so discovery gets more time than a test.</summary>
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(120);

    [LoggerMessage(Level = LogLevel.Error, Message = "CygNet discovery failed unexpectedly.")]
    private static partial void LogDiscoveryFailed(ILogger logger, Exception exception);

    public async Task<DiscoveryResult> DiscoverAsync(
        AdapterDescriptor descriptor, IReadOnlyDictionary<string, string?> settings, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        ArgumentNullException.ThrowIfNull(settings);
        var actingAs = $"{Environment.UserDomainName}\\{Environment.UserName}";
        if (AdapterSettingsValidator.Validate(descriptor, settings).Count > 0)
            return new(false, [], ["The saved settings are no longer valid for this adapter."], actingAs);
        if (descriptor.Key != ForeSiteAdapter.Key && descriptor.Key != PetroVisorAdapter.Key && descriptor.Key != CygNetAdapter.Key &&
            descriptor.Key != AdapterReadRules.SimulatorKey)
            return new(false, [], ["This adapter cannot list what it holds yet."], actingAs);

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(Timeout);
        if (descriptor.Key == AdapterReadRules.SimulatorKey)
            return await DiscoverSimulatorAsync(settings["baseUrl"]!, actingAs, timeout.Token);
        if (descriptor.Key == CygNetAdapter.Key)
        {
            var connection = CygNetAdapter.ReadConnection(settings, out var problem);
            return connection is null
                ? new(false, [], [problem!], actingAs)
                : await CygNetAdapter.DiscoverAsync(cygNet, connection, actingAs, null,
                    exception => { if (log is not null) LogDiscoveryFailed(log, exception); }, timeout.Token);
        }
        if (descriptor.Key == PetroVisorAdapter.Key)
        {
            var address = PetroVisorAdapter.DiscoveryAddress(settings[PetroVisorAdapter.EndpointSetting]!);
            if (PetroVisorAdapter.AddressProblem(address) is { } problem)
                return new(false, [], [problem], petroVisorSessions.Identity);
            var reader = new PetroVisorSdkEntityReader(petroVisorSessions, address, PetroVisorAdapter.IdentityAddress(settings));
            return await PetroVisorAdapter.DiscoverAsync(
                reader, settings[PetroVisorAdapter.WorkspaceSetting]!.Trim(), petroVisorSessions.Identity, timeout.Token);
        }

        using var client = clients.CreateClient(AdapterConnectionTester.WindowsClientName);
        client.BaseAddress = ForeSiteAdapter.BaseAddress(settings[ForeSiteAdapter.BaseUrlSetting]!);
        client.Timeout = Timeout + TimeSpan.FromSeconds(5);
        return await ForeSiteAdapter.DiscoverAsync(client, actingAs, timeout.Token);
    }

    private async Task<DiscoveryResult> DiscoverSimulatorAsync(string baseUrl, string actingAs, CancellationToken cancellationToken)
    {
        try
        {
            using var client = clients.CreateClient("adapter-test");
            var wells = await client.GetFromJsonAsync<string[]>(new Uri(new Uri(baseUrl.Trim().TrimEnd('/') + "/"), "api/sim/v1/assets"),
                cancellationToken) ?? [];
            return new(true, wells.Select(well => new DiscoveredAsset(well, well, AdapterReadRules.SimulatorResourceKind, null,
                new Dictionary<string, string>())).ToArray(), [], actingAs);
        }
        catch (HttpRequestException)
        {
            return new(false, [], ["The simulator could not be reached at that address."], actingAs);
        }
    }
}
