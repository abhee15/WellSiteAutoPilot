using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using WellSiteAutoPilot.Http.ServiceCallers;
using WellSiteAutoPilot.Integration.Contracts.Providers;
using WellSiteAutoPilot.IntegrationGateway;
using WellSiteAutoPilot.IntegrationGateway.Adapters;

/// <summary>
/// An adapter a host registers is tested, listed and offered setting values through the Gateway's own composition and
/// routes, exactly like a shipped one, and the catalog refuses a registration whose handlers and description disagree.
/// </summary>
internal static class HostedAdapterChecks
{
    private const string Key = "hosted";

    public static async Task RunAsync()
    {
        RefusesMismatchedRegistrations();
        await AnswersWithoutHandlersAsync();

        const string serverKey = "hosted-adapter-server";
        var tests = 0;
        // GatewayHost also reads an installed gateway.keys.json, if this machine has one, after command-line
        // configuration; on a machine where the Gateway is actually installed that file would otherwise win over
        // the verifiers below and this check would authenticate with the wrong key. Supply them the documented way
        // an installed file is meant to be overridden instead: the Security:Callers:*:Verifier environment variables,
        // which ServiceCallerSettingsFile reads after its installed file and so take precedence over it.
        using var serverVerifierOverride = new EnvironmentVariableScope(
            "Security__Callers__server__Verifier", ServiceCallerKeys.VerifierFor(serverKey));
        using var workerVerifierOverride = new EnvironmentVariableScope(
            "Security__Callers__worker__Verifier", ServiceCallerKeys.VerifierFor("hosted-adapter-worker"));
        var builder = GatewayHost.CreateBuilder(["--urls=http://127.0.0.1:0"]);
        builder.Logging.ClearProviders();
        builder.Services.AddSingleton(new AdapterRegistration(Descriptor(), [])
        {
            Test = (settings, _, _) =>
            {
                tests++;
                return Task.FromResult(new AdapterTestResult(AdapterTestOutcomes.Healthy, "Reached " + settings["site"], "hosted-account"));
            },
            Discover = (settings, _, _) => Task.FromResult(new DiscoveryResult(true,
                [new DiscoveredAsset("unit-1", "Unit 1", "hosted.unit", null, new Dictionary<string, string>())], [], "hosted-account")),
            SuggestSetting = field => field == "site" ? [new AdapterSettingSuggestion("north", "North yard")] : null
        });
        await using var app = GatewayHost.Build(builder);
        await app.StartAsync();
        using var http = new HttpClient { BaseAddress = new Uri(app.Services.GetRequiredService<IServer>()
            .Features.Get<IServerAddressesFeature>()!.Addresses.Single()) };

        var listed = await Send<AdapterDescriptor[]>(HttpMethod.Get, "adapters", null, HttpStatusCode.OK);
        string[] expectedKeys = ["cygnet", Key, "petrovisor", "foresite", "simulator"];
        Check(listed!.Select(item => item.Key).Order(StringComparer.Ordinal)
                .SequenceEqual(expectedKeys.Order(StringComparer.Ordinal)),
            "The Gateway did not list the hosted adapter beside the shipped ones.");

        var settings = new AdapterSettingsRequest(new Dictionary<string, string?> { ["site"] = "north" });
        var tested = await Send<AdapterTestResult>(HttpMethod.Post, $"adapters/{Key}/test", settings, HttpStatusCode.OK);
        Check(tested is { Outcome: AdapterTestOutcomes.Healthy, Message: "Reached north", ActingAs: "hosted-account" } && tests == 1,
            "The hosted adapter's own test did not answer through the Gateway.");
        var invalid = await Send<AdapterTestResult>(HttpMethod.Post, $"adapters/{Key}/test",
            new AdapterSettingsRequest([]), HttpStatusCode.OK);
        Check(invalid!.Outcome == AdapterTestOutcomes.NeedsAttention && tests == 1,
            "Settings the description refuses reached the hosted adapter's own test.");
        var discovered = await Send<DiscoveryResult>(HttpMethod.Post, $"adapters/{Key}/discover", settings, HttpStatusCode.OK);
        Check(discovered is { Complete: true, Items: [{ ExternalId: "unit-1", ProviderType: "hosted.unit" }] },
            "The hosted adapter's own discovery did not answer through the Gateway.");
        var offered = await Send<AdapterSettingSuggestion[]>(HttpMethod.Get, $"adapters/{Key}/settings/site/suggestions", null, HttpStatusCode.OK);
        Check(offered is [{ Value: "north" }], "The hosted adapter's own setting values were not offered.");
        await Send<object>(HttpMethod.Get, $"adapters/{Key}/settings/area/suggestions", null, HttpStatusCode.NotFound);
        await Send<object>(HttpMethod.Post, "adapters/nonexistent/test", settings, HttpStatusCode.NotFound);
        // Commands stay with the adapters whose behaviour sheets the Gateway carries; a registration alone never adds any.
        await Send<object>(HttpMethod.Post, $"adapters/{Key}/command", new GatewayCommandRequest(Guid.NewGuid(), 1, [], "unit-1",
            "STOP", "request-1", 0m, null, []), HttpStatusCode.NotFound);
        await app.StopAsync();
        Console.WriteLine("Hosted adapters: a registration added to the Gateway's composition is tested, listed and offered values like a shipped one.");

        async Task<T?> Send<T>(HttpMethod method, string route, object? body, HttpStatusCode expected)
        {
            using var message = new HttpRequestMessage(method, "/api/internal/v1/" + route);
            if (body is not null) message.Content = JsonContent.Create(body);
            message.Headers.Authorization = new AuthenticationHeaderValue(ServiceCaller.Scheme, "server:" + serverKey);
            using var response = await http.SendAsync(message);
            Check(response.StatusCode == expected, $"{route} expected {expected}, got {response.StatusCode}.");
            return expected == HttpStatusCode.OK ? await response.Content.ReadFromJsonAsync<T>() : default;
        }
    }

    private static AdapterDescriptor Descriptor() => new(Key, "Hosted", "Registered by the host in this test.", 1,
        [
            new AdapterSettingField("site", "Site", "Which yard to reach.", AdapterSettingKind.Text, true, HasSuggestions: true),
            new AdapterSettingField("area", "Area", "Optional area.", AdapterSettingKind.Text, false)
        ],
        [new ProviderCapability(ProviderCapabilityKind.AssetDiscovery, "Units")],
        AssetNoun: new AdapterAssetNoun("unit", "units"));

    private static void RefusesMismatchedRegistrations()
    {
        var descriptor = Descriptor();
        RequireRefused(new AdapterRegistration(descriptor, []) { SuggestSetting = _ => null },
            "An adapter that declares discovery was installed without a way to list what it holds.");
        RequireRefused(new AdapterRegistration(descriptor with { Capabilities = [] }, [])
            {
                Discover = (_, _, _) => Task.FromResult(new DiscoveryResult(true, [], [], null)), SuggestSetting = _ => null
            },
            "An adapter that lists what it holds was installed without declaring discovery.");
        RequireRefused(new AdapterRegistration(descriptor, [])
            {
                Discover = (_, _, _) => Task.FromResult(new DiscoveryResult(true, [], [], null))
            },
            "An adapter that offers setting values was installed without a way to suggest them.");
    }

    private static async Task AnswersWithoutHandlersAsync()
    {
        var quiet = new AdapterDescriptor("quiet", "Quiet", "Registered without a test.", 1,
            [new AdapterSettingField("site", "Site", "Which yard to reach.", AdapterSettingKind.Text, true)], []);
        var catalog = new AdapterCatalog(null, [new AdapterRegistration(quiet, [])]);
        using var services = new ServiceCollection().BuildServiceProvider();
        var settings = new Dictionary<string, string?> { ["site"] = "north" };
        Check((await new AdapterConnectionTester(catalog, services).TestAsync(quiet, settings, CancellationToken.None)).Message ==
              "This adapter cannot be tested yet.", "An adapter without a test was reported as tested.");
        Check((await new AdapterDiscoverer(catalog, services).DiscoverAsync(quiet, settings, CancellationToken.None)) is
              { Complete: false, Items.Count: 0 }, "An adapter without discovery was reported as listing what it holds.");
        Check(AdapterSettingSuggester.Suggest(catalog, "quiet", "site") is null,
            "A setting that does not offer values was offered some.");
    }

    private static void RequireRefused(AdapterRegistration registration, string message)
    {
        try { _ = new AdapterCatalog(null, [registration]); }
        catch (InvalidOperationException) { return; }
        throw new InvalidOperationException(message);
    }

    private static void Check(bool passed, string message)
    {
        if (!passed) throw new InvalidOperationException(message);
    }

    /// <summary>Sets a process environment variable for the scope's lifetime, then restores whatever was there before.</summary>
    private sealed class EnvironmentVariableScope : IDisposable
    {
        private readonly string _name;
        private readonly string? _previous;

        public EnvironmentVariableScope(string name, string value)
        {
            _name = name;
            _previous = Environment.GetEnvironmentVariable(name);
            Environment.SetEnvironmentVariable(name, value);
        }

        public void Dispose() => Environment.SetEnvironmentVariable(_name, _previous);
    }
}
