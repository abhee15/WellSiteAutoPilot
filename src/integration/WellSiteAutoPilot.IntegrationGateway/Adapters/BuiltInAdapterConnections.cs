using System.Net.Http.Json;
using WellSiteAutoPilot.Integration.Contracts.Providers;
using WellSiteAutoPilot.Integration.CygNet.Adapter;
using WellSiteAutoPilot.Integration.ForeSite;
using WellSiteAutoPilot.Integration.PetroVisor;

namespace WellSiteAutoPilot.IntegrationGateway.Adapters;

/// <summary>
/// How each shipped adapter tests a connection and lists what its system holds. The catalog attaches these to the shipped
/// registrations; nothing else in the Gateway names an adapter to reach its system.
/// </summary>
internal static partial class BuiltInAdapterConnections
{
    /// <summary>The account the Gateway acts as when an adapter presents the Gateway's own identity.</summary>
    internal static string ActingAs() => $"{Environment.UserDomainName}\\{Environment.UserName}";

    public static async Task<AdapterTestResult> TestSimulatorAsync(
        IReadOnlyDictionary<string, string?> settings, IServiceProvider services, CancellationToken cancellationToken)
    {
        var actingAs = ActingAs();
        var address = new Uri(SimulatorBase(settings), "health/ready");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(AdapterConnectionTester.Timeout);
        try
        {
            using var client = services.GetRequiredService<IHttpClientFactory>().CreateClient(AdapterConnectionTester.ClientName);
            using var response = await client.GetAsync(address, timeout.Token);
            return response.IsSuccessStatusCode
                ? new(AdapterTestOutcomes.Healthy, "The simulator answered and reports it is ready.", actingAs)
                : new(AdapterTestOutcomes.NeedsAttention,
                    $"The simulator answered but is not ready (status {(int)response.StatusCode}).", actingAs);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new(AdapterTestOutcomes.Unreachable, "The simulator did not answer in time.", actingAs);
        }
        catch (HttpRequestException)
        {
            return new(AdapterTestOutcomes.Unreachable, "The simulator could not be reached at that address.", actingAs);
        }
    }

    public static async Task<DiscoveryResult> DiscoverSimulatorAsync(
        IReadOnlyDictionary<string, string?> settings, IServiceProvider services, CancellationToken cancellationToken)
    {
        var actingAs = ActingAs();
        try
        {
            using var client = services.GetRequiredService<IHttpClientFactory>().CreateClient(AdapterConnectionTester.ClientName);
            var wells = await client.GetFromJsonAsync<string[]>(new Uri(SimulatorBase(settings), "api/sim/v1/assets"),
                cancellationToken) ?? [];
            return new(true, wells.Select(well => new DiscoveredAsset(well, well, AdapterReadRules.SimulatorResourceKind, null,
                new Dictionary<string, string>())).ToArray(), [], actingAs);
        }
        catch (HttpRequestException)
        {
            return new(false, [], ["The simulator could not be reached at that address."], actingAs);
        }
    }

    public static async Task<AdapterTestResult> TestForeSiteAsync(
        IReadOnlyDictionary<string, string?> settings, IServiceProvider services, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(AdapterConnectionTester.Timeout);
        // The client presents the Gateway's own Windows identity, which is what ForeSite will see in use.
        using var client = services.GetRequiredService<IHttpClientFactory>().CreateClient(AdapterConnectionTester.WindowsClientName);
        client.BaseAddress = ForeSiteAdapter.BaseAddress(settings[ForeSiteAdapter.BaseUrlSetting]!);
        return await ForeSiteAdapter.CheckAsync(client, ActingAs(), timeout.Token);
    }

    public static async Task<DiscoveryResult> DiscoverForeSiteAsync(
        IReadOnlyDictionary<string, string?> settings, IServiceProvider services, CancellationToken cancellationToken)
    {
        using var client = services.GetRequiredService<IHttpClientFactory>().CreateClient(AdapterConnectionTester.WindowsClientName);
        client.BaseAddress = ForeSiteAdapter.BaseAddress(settings[ForeSiteAdapter.BaseUrlSetting]!);
        client.Timeout = AdapterDiscoverer.Timeout + TimeSpan.FromSeconds(5);
        return await ForeSiteAdapter.DiscoverAsync(client, ActingAs(), cancellationToken);
    }

    public static async Task<AdapterTestResult> TestPetroVisorAsync(
        IReadOnlyDictionary<string, string?> settings, IServiceProvider services, CancellationToken cancellationToken)
    {
        var sessions = services.GetRequiredService<IPetroVisorSessionFactory>();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(AdapterConnectionTester.Timeout);
        var address = PetroVisorAdapter.DiscoveryAddress(settings[PetroVisorAdapter.EndpointSetting]!);
        if (PetroVisorAdapter.AddressProblem(address) is { } problem)
            return new(AdapterTestOutcomes.NeedsAttention, problem, sessions.Identity);
        var reader = new PetroVisorSdkEntityReader(sessions, address, PetroVisorAdapter.IdentityAddress(settings));
        return await PetroVisorAdapter.CheckAsync(
            reader, settings[PetroVisorAdapter.WorkspaceSetting]!.Trim(), sessions.Identity, timeout.Token);
    }

    public static async Task<DiscoveryResult> DiscoverPetroVisorAsync(
        IReadOnlyDictionary<string, string?> settings, IServiceProvider services, CancellationToken cancellationToken)
    {
        var sessions = services.GetRequiredService<IPetroVisorSessionFactory>();
        var address = PetroVisorAdapter.DiscoveryAddress(settings[PetroVisorAdapter.EndpointSetting]!);
        if (PetroVisorAdapter.AddressProblem(address) is { } problem)
            return new(false, [], [problem], sessions.Identity);
        var reader = new PetroVisorSdkEntityReader(sessions, address, PetroVisorAdapter.IdentityAddress(settings));
        return await PetroVisorAdapter.DiscoverAsync(
            reader, settings[PetroVisorAdapter.WorkspaceSetting]!.Trim(), sessions.Identity, cancellationToken);
    }

    public static async Task<AdapterTestResult> TestCygNetAsync(
        IReadOnlyDictionary<string, string?> settings, IServiceProvider services, CancellationToken cancellationToken)
    {
        var actingAs = ActingAs();
        var connection = CygNetAdapter.ReadConnection(settings, out var problem);
        if (connection is null) return new(AdapterTestOutcomes.NeedsAttention, problem!, actingAs);
        var log = services.GetService<ILogger<AdapterConnectionTester>>();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(AdapterConnectionTester.Timeout);
        try
        {
            return await CygNetAdapter.CheckAsync(services.GetRequiredService<ICygNetClient>(), connection, actingAs, null,
                exception => { if (log is not null) LogTestFailed(log, exception); }, timeout.Token);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new(AdapterTestOutcomes.Unreachable, new CygNetConnectionException(connection.Domain).Message, actingAs);
        }
    }

    public static async Task<DiscoveryResult> DiscoverCygNetAsync(
        IReadOnlyDictionary<string, string?> settings, IServiceProvider services, CancellationToken cancellationToken)
    {
        var actingAs = ActingAs();
        var connection = CygNetAdapter.ReadConnection(settings, out var problem);
        if (connection is null) return new(false, [], [problem!], actingAs);
        var log = services.GetService<ILogger<AdapterDiscoverer>>();
        return await CygNetAdapter.DiscoverAsync(services.GetRequiredService<ICygNetClient>(), connection, actingAs, null,
            exception => { if (log is not null) LogDiscoveryFailed(log, exception); }, cancellationToken);
    }

    private static Uri SimulatorBase(IReadOnlyDictionary<string, string?> settings) =>
        new(settings["baseUrl"]!.Trim().TrimEnd('/') + "/");

    [LoggerMessage(Level = LogLevel.Error, Message = "CygNet connection test failed unexpectedly.")]
    private static partial void LogTestFailed(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Error, Message = "CygNet discovery failed unexpectedly.")]
    private static partial void LogDiscoveryFailed(ILogger logger, Exception exception);
}
