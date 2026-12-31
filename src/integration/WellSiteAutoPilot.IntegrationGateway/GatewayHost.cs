using Asp.Versioning;
using Microsoft.Extensions.Hosting.WindowsServices;
using WellSiteAutoPilot.Http;
using WellSiteAutoPilot.Http.ServiceCallers;
using WellSiteAutoPilot.IntegrationGateway.Adapters;
using WellSiteAutoPilot.Integration.Contracts.Providers;
using WellSiteAutoPilot.Integration.PetroVisor;
using WellSiteAutoPilot.IntegrationGateway.Providers;
using WellSiteAutoPilot.Messaging.Nats;
using WellSiteAutoPilot.Telemetry;

namespace WellSiteAutoPilot.IntegrationGateway;

/// <summary>
/// Composes the Integration Gateway. The service is <see cref="CreateBuilder"/>, then any additions to its services, then
/// <see cref="Build"/>. A host may register further adapters as <see cref="AdapterRegistration"/> services between the two;
/// the catalog checks them like the shipped ones and the Gateway serves them through the same routes.
/// </summary>
public static class GatewayHost
{
    public static WebApplicationBuilder CreateBuilder(string[] args)
    {
        var builder = WebApplication.CreateBuilder(args);

        // The installer writes this service's caller verifiers here; development and CI supply them as configuration.
        builder.Configuration.AddServiceCallerSettingsFile("gateway.keys.json");
        builder.Services.AddServiceCallerAuthentication(builder.Configuration);
        builder.Services.AddSingleton<AdapterCatalog>();
        builder.Services.AddSingleton<ForeSiteConnectionMeasurements>();
        builder.Services.AddSingleton<CygNetConnectionMeasurements>();
        // CygNet connections reach real CygNet systems, one per connection like ForeSite. The Gateway uses the CygNet API already
        // installed on its server; a server without CygNet reports that on each CygNet connection. Development and CI, which have no
        // CygNet, set "CygNet:Simulator:BaseUrl" (or CygNet__Simulator__BaseUrl) to read the provider simulator's CygNet stand-in instead.
        builder.Services.AddSingleton<WellSiteAutoPilot.Integration.CygNet.Adapter.ICygNetClient>(_ =>
        {
            if (builder.Configuration["CygNet:Simulator:BaseUrl"] is { Length: > 0 } simulatorUrl)
                return new SimulatedCygNetClient(new HttpClient { BaseAddress = new Uri(simulatorUrl), Timeout = TimeSpan.FromSeconds(10) });
            // Optional override when CygNet is installed somewhere unusual: "CygNet:LibraryPath" in appsettings or CygNet__LibraryPath.
            WellSiteAutoPilot.Integration.CygNet.CygNetInstallLocator.ConfiguredFolder = builder.Configuration["CygNet:LibraryPath"];
            return OperatingSystem.IsWindows()
                ? new WellSiteAutoPilot.Integration.CygNet.CygNetApiClient()
                : new WellSiteAutoPilot.Integration.CygNet.Adapter.CygNetUnconfiguredClient();
        });
        builder.Services.AddHttpClient(AdapterConnectionTester.ClientName);
        builder.Services.AddHttpClient(AdapterConnectionTester.WindowsClientName)
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { UseDefaultCredentials = true, UseCookies = false });
        builder.Services.AddSingleton<IPetroVisorSessionFactory>(
            PetroVisorKeycloakSessionFactory.IsConfigured(Environment.GetEnvironmentVariable)
                ? new PetroVisorKeycloakSessionFactory(Environment.GetEnvironmentVariable)
                : new PetroVisorPasswordSessionFactory(Environment.GetEnvironmentVariable));
        builder.Services.AddTransient<AdapterConnectionTester>();
        builder.Services.AddTransient<AdapterDiscoverer>();

        builder.Services.AddWindowsService(options =>
        {
            options.ServiceName = "Weatherford.WellSiteAutoPilot.IntegrationGateway";
        });
        builder.Services.AddHealthChecks();
        builder.Services.AddWellSiteTelemetry(builder.Configuration, "wellsite-autopilot-gateway");
        builder.Services.AddWellSiteHttpErrorHandling();
        builder.Services.AddEndpointsApiExplorer();
        builder.Services
            .AddApiVersioning(options =>
            {
                options.ReportApiVersions = true;
                options.ApiVersionReader = new UrlSegmentApiVersionReader();
            })
            .AddApiExplorer(options =>
            {
                options.GroupNameFormat = "'v'VVV";
                options.SubstituteApiVersionInUrl = true;
            });
        builder.Services.AddSwaggerGen(options =>
        {
            options.SwaggerDoc("v1", new()
            {
                Title = "WellSite AutoPilot Integration Gateway API",
                Version = "v1",
                Description = "Internal integration gateway contract."
            });
        });
        builder.Services.AddHttpClient("simulator-current-data", client =>
        {
            client.BaseAddress = new Uri(
                builder.Configuration["Providers:Simulator:BaseUrl"] ??
                "http://127.0.0.1:5091");
            client.Timeout = TimeSpan.FromSeconds(5);
        });
        // Share breaker state without holding a factory-created HttpClient indefinitely.
        builder.Services.AddTransient<SimulatorCurrentDataProvider>(services =>
            new SimulatorCurrentDataProvider(
                services.GetRequiredService<IHttpClientFactory>()
                    .CreateClient("simulator-current-data")));
        builder.Services.AddSingleton<CircuitBreakingCurrentDataProvider>(services =>
            new CircuitBreakingCurrentDataProvider(
                new FactoryCurrentDataProvider(() =>
                    new SimulatorCurrentDataProvider(
                        services.GetRequiredService<IHttpClientFactory>()
                            .CreateClient("simulator-current-data"))),
                services.GetRequiredService<TimeProvider>(),
                builder.Configuration.GetValue("Providers:CircuitBreaker:FailureThreshold", 3),
                TimeSpan.FromSeconds(builder.Configuration.GetValue("Providers:CircuitBreaker:RecoverySeconds", 30))));
        // The command client is deliberately a plain client: no resilience or retry handler may ever be added to it, because a
        // repeated send would apply a command twice. A test pins this.
        builder.Services.AddHttpClient(SimulatorCommandProvider.ClientName, client =>
        {
            client.BaseAddress = new Uri(
                builder.Configuration["Providers:Simulator:BaseUrl"] ??
                "http://127.0.0.1:5091");
            client.Timeout = TimeSpan.FromSeconds(5);
        });
        builder.Services.AddTransient<SimulatorCommandProvider>(services =>
            new SimulatorCommandProvider(
                services.GetRequiredService<IHttpClientFactory>().CreateClient(SimulatorCommandProvider.ClientName)));
        builder.Services.AddSingleton<TimeProvider>(TimeProvider.System);
        builder.Services.AddTransient<CurrentDataProviderRouter>(services =>
        {
            var providers = new List<KeyValuePair<string, ICurrentDataProvider>>
            {
                new KeyValuePair<string, ICurrentDataProvider>(
                    "simulator", services.GetRequiredService<CircuitBreakingCurrentDataProvider>())
            };
            return new CurrentDataProviderRouter(providers, "simulator");
        });
        builder.Services.AddTransient<IProviderHealthProvider>(
            serviceProvider =>
                serviceProvider.GetRequiredService<SimulatorCurrentDataProvider>());
        builder.Services.AddWellSiteMessaging(
            builder.Configuration["Messaging:Nats:Url"] ?? "nats://127.0.0.1:4222",
            builder.Configuration["Messaging:Nats:Token"]);

        return builder;
    }

    public static WebApplication Build(WebApplicationBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        var app = builder.Build();
        // Resolve the catalog now so an invalid adapter description or registration stops the Gateway at start, not on first use.
        _ = app.Services.GetRequiredService<AdapterCatalog>();

        app.UseWellSiteHttpErrorHandling();
        app.UseAuthentication();
        app.UseAuthorization();

        if (app.Environment.IsDevelopment() || app.Configuration.GetValue("Swagger:Enabled", false))
        {
            app.UseSwagger();
            app.UseSwaggerUI(options =>
            {
                options.SwaggerEndpoint("/swagger/v1/swagger.json", "Integration Gateway API v1");
            });
        }

        app.MapHealthChecks("/health/live");
        app.MapHealthChecks("/health/ready");

        var internalApi = app.NewVersionedApi("WellSite AutoPilot Integration Gateway API");
        var v1 = internalApi
            .MapGroup("/api/internal/v{version:apiVersion}")
            .HasApiVersion(1.0);
        v1.MapRegisteredAdapterReads();

        v1.MapGet(
            "/integrations",
            async (
                IProviderHealthProvider provider,
                CancellationToken cancellationToken) =>
            {
                var health = await provider.GetHealthAsync(cancellationToken);

                return Results.Ok(new[]
                {
                    new
                    {
                        id = health.ProviderId,
                        name = health.DisplayName,
                        status = health.State.ToString(),
                        reason = health.Reason
                    }
                });
            })
            .WithName("ListIntegrations")
            .RequireAuthorization(ServiceCaller.DataReadPolicy);

        v1.MapGet("/adapters", (AdapterCatalog catalog) => Results.Ok(catalog.List()))
            .WithName("ListAdapters")
            .RequireAuthorization(ServiceCaller.ServerPolicy)
            .Produces<IReadOnlyList<AdapterDescriptor>>(StatusCodes.Status200OK);

        v1.MapPost(
            "/adapters/{adapterKey}/validate",
            (string adapterKey, AdapterSettingsRequest request, AdapterCatalog catalog) =>
                catalog.Find(adapterKey) is { } descriptor
                    ? Results.Ok(new AdapterValidationResponse(AdapterSettingsValidator.Validate(
                        descriptor, request.Settings ?? new Dictionary<string, string?>())))
                    : Results.NotFound())
            .WithName("ValidateAdapterSettings")
            .RequireAuthorization(ServiceCaller.ServerPolicy)
            .Produces<AdapterValidationResponse>(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status404NotFound);

        v1.MapPost(
            "/adapters/{adapterKey}/test",
            async (string adapterKey, AdapterSettingsRequest request, AdapterCatalog catalog,
                AdapterConnectionTester tester, CancellationToken cancellationToken) =>
                catalog.Find(adapterKey) is { } descriptor
                    ? Results.Ok(await tester.TestAsync(
                        descriptor, request.Settings ?? new Dictionary<string, string?>(), cancellationToken))
                    : Results.NotFound())
            .WithName("TestAdapterConnection")
            .RequireAuthorization(ServiceCaller.ServerPolicy)
            .Produces<AdapterTestResult>(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status404NotFound);

        v1.MapPost(
            "/adapters/{adapterKey}/discover",
            async (string adapterKey, AdapterSettingsRequest request, AdapterCatalog catalog,
                AdapterDiscoverer discoverer, CancellationToken cancellationToken) =>
                catalog.Find(adapterKey) is { } descriptor && descriptor.CanDiscover
                    ? Results.Ok(await discoverer.DiscoverAsync(
                        descriptor, request.Settings ?? new Dictionary<string, string?>(), cancellationToken))
                    : Results.NotFound())
            .WithName("DiscoverAdapterAssets")
            .RequireAuthorization(ServiceCaller.ServerPolicy)
            .Produces<DiscoveryResult>(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status404NotFound);

        // Values the host can offer for a setting (for CygNet, the domains this server's client already knows).
        v1.MapGet("/adapters/{adapterKey}/settings/{fieldKey}/suggestions",
            (string adapterKey, string fieldKey, AdapterCatalog catalog) =>
                AdapterSettingSuggester.Suggest(catalog, adapterKey, fieldKey) is { } suggestions
                    ? Results.Ok(suggestions)
                    : Results.NotFound())
            .WithName("ListAdapterSettingSuggestions")
            .RequireAuthorization(ServiceCaller.ServerPolicy)
            .Produces<IReadOnlyList<AdapterSettingSuggestion>>(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status404NotFound);

        // Control commands. Server caller only: a worker, and therefore any module, can never reach these routes.
        // Only the simulator and ForeSite carry commands; every other adapter answers 404 until its owner supplies a behaviour sheet.
        v1.MapPost(
            "/adapters/{adapterKey}/command",
            async (string adapterKey, GatewayCommandRequest request, AdapterCatalog catalog,
                SimulatorCommandProvider simulator, ForeSiteConnectionMeasurements foreSite, CancellationToken cancellationToken) =>
                request is null || CommandAdapter(catalog, adapterKey, request.Command) is null
                    ? Results.NotFound()
                    : Results.Ok(string.Equals(adapterKey, WellSiteAutoPilot.Integration.ForeSite.ForeSiteAdapter.Key, StringComparison.Ordinal)
                        ? await foreSite.SendCommandAsync(request, cancellationToken)
                        : await simulator.SendAsync(request, cancellationToken)))
            .WithName("SendAdapterCommand")
            .RequireAuthorization(ServiceCaller.ServerPolicy)
            .Produces<GatewayCommandResponse>(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status404NotFound);

        v1.MapPost(
            "/adapters/{adapterKey}/command-readback",
            async (string adapterKey, ConnectionMeasurementRequest request, AdapterCatalog catalog,
                CurrentDataProviderRouter provider, CancellationToken cancellationToken) =>
                request is not null && ReadbackAdapter(catalog, adapterKey, request.Quantity)
                    ? Results.Ok(await provider.GetCurrentAsync("simulator", request.ExternalId, request.Quantity, cancellationToken))
                    : Results.NotFound())
            .WithName("ReadAdapterCommandValue")
            .RequireAuthorization(ServiceCaller.ServerPolicy)
            .Produces<EngineeringValue>(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status404NotFound);

        // The value a ForeSite command's own setpoint holds now, for the step limit. Only a quantity that one of the
        // adapter's commands writes can be read through this route.
        v1.MapPost(
            "/adapters/{adapterKey}/command-current",
            async (string adapterKey, ConnectionMeasurementRequest request, AdapterCatalog catalog,
                ForeSiteConnectionMeasurements foreSite, CancellationToken cancellationToken) =>
                request is not null && CurrentValueAdapter(catalog, adapterKey, request.Quantity)
                    ? Results.Ok(await foreSite.ReadAsync(
                        request with { Capability = AdapterReadRules.EngineeringSetpointCapability }, cancellationToken))
                    : Results.NotFound())
            .WithName("ReadAdapterCommandCurrentValue")
            .RequireAuthorization(ServiceCaller.ServerPolicy)
            .Produces<EngineeringValue>(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status404NotFound);

        // Server-only typed history boundary; no worker or public explorer execution endpoint.
        v1.MapPost("/adapters/foresite/configuration",
            async (ConnectionConfigurationRequest request, ForeSiteConnectionMeasurements provider, CancellationToken cancellationToken) =>
                Results.Ok(await provider.ReadConfigurationAsync(request, cancellationToken)))
            .WithName("ReadAuthorizedForeSiteConfiguration")
            .RequireAuthorization(ServiceCaller.ServerPolicy)
            .Produces<AssetConfigurationResult>(StatusCodes.Status200OK);

        v1.MapGet(
            "/data/current",
            async (
                string assetExternalId,
                string quantity,
                string? providerId,
                CurrentDataProviderRouter provider,
                CancellationToken cancellationToken) =>
                Results.Ok(
                    await provider.GetCurrentAsync(
                        providerId,
                        assetExternalId,
                        quantity,
                        cancellationToken)))
            .WithName("GetCurrentEngineeringValue")
            .RequireAuthorization(ServiceCaller.DataReadPolicy)
            .Produces<EngineeringValue>(StatusCodes.Status200OK)
            .Produces<WellSiteProblemDetails>(
                StatusCodes.Status400BadRequest,
                "application/problem+json")
            .Produces<WellSiteProblemDetails>(
                StatusCodes.Status503ServiceUnavailable,
                "application/problem+json");

        return app;
    }

    // Only the simulator and ForeSite carry commands. A command name the adapter does not define is never sent.
    private static AdapterCommandDefinition? CommandAdapter(AdapterCatalog catalog, string adapterKey, string? command) =>
        adapterKey is "simulator" or WellSiteAutoPilot.Integration.ForeSite.ForeSiteAdapter.Key
            ? catalog.Find(adapterKey)?.Commands?.FirstOrDefault(item => string.Equals(item.Name, command, StringComparison.Ordinal))
            : null;

    private static bool CurrentValueAdapter(AdapterCatalog catalog, string adapterKey, string? quantity) =>
        string.Equals(adapterKey, WellSiteAutoPilot.Integration.ForeSite.ForeSiteAdapter.Key, StringComparison.Ordinal) &&
        !string.IsNullOrWhiteSpace(quantity) &&
        (catalog.Find(adapterKey)?.Commands?.Any(item => string.Equals(item.Quantity, quantity, StringComparison.Ordinal)) ?? false);

    // Only a quantity that one of the adapter's commands names as its read-back can be read through this route.
    private static bool ReadbackAdapter(AdapterCatalog catalog, string adapterKey, string? quantity) =>
        string.Equals(adapterKey, "simulator", StringComparison.Ordinal) &&
        (catalog.Find(adapterKey)?.Commands?.Any(item => string.Equals(item.ReadbackQuantity, quantity, StringComparison.Ordinal)) ?? false);
}
