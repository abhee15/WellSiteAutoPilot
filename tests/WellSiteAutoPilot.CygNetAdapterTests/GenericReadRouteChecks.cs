using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using WellSiteAutoPilot.Http;
using WellSiteAutoPilot.Http.ServiceCallers;
using WellSiteAutoPilot.Integration.Contracts.Providers;
using WellSiteAutoPilot.IntegrationGateway.Adapters;

/// <summary>An adapter registered only in the Gateway is reachable through the generic current and history routes.</summary>
internal static class GenericReadRouteChecks
{
    public static async Task RunAsync()
    {
        const string serverKey = "generic-route-server";
        var fake = new AdapterRegistration(
            new AdapterDescriptor("fake", "Fake", "Registered only in this test.", 1, [], []), [])
        {
            Current = (request, _, _) => new(new EngineeringValue(request.Quantity, 7m, "psi", DateTimeOffset.UnixEpoch, "Good", "fake")),
            History = (request, _, _) => Task.FromResult(new HistoricalReadResult(request.Read.Quantity, "fake", null, "Raw",
                request.Read.StartUtc, request.Read.EndUtc, [], false, []))
        };
        var catalog = new AdapterCatalog(null, [fake]);

        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Configuration["Security:Callers:server:Verifier"] = ServiceCallerKeys.VerifierFor(serverKey);
        builder.Configuration["Security:Callers:worker:Verifier"] = ServiceCallerKeys.VerifierFor("generic-route-worker");
        builder.Services.AddServiceCallerAuthentication(builder.Configuration);
        builder.Services.AddWellSiteHttpErrorHandling();
        builder.Services.AddSingleton(catalog);
        await using var app = builder.Build();
        app.UseWellSiteHttpErrorHandling();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapGroup("/api/internal/v1").MapRegisteredAdapterReads();
        await app.StartAsync();
        using var http = new HttpClient { BaseAddress = new Uri(app.Services.GetRequiredService<IServer>()
            .Features.Get<IServerAddressesFeature>()!.Addresses.Single()) };

        var current = new ConnectionMeasurementRequest(Guid.NewGuid(), 1, [], "A", "Pressure");
        var history = new ConnectionHistoryRequest(Guid.NewGuid(), 1, [],
            new("A", "Pressure", DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch.AddHours(1)));

        var value = await Post<EngineeringValue>("fake", "current", current, HttpStatusCode.OK);
        Check(value is { Quantity: "Pressure", Value: 7m }, "A Gateway-only adapter did not serve a current value.");
        Check((await Post<HistoricalReadResult>("fake", "history", history, HttpStatusCode.OK))?.Source == "fake",
            "A Gateway-only adapter did not serve history.");
        await Post<EngineeringValue>("petrovisor", "current", current, HttpStatusCode.NotFound);
        await Post<HistoricalReadResult>("petrovisor", "history", history, HttpStatusCode.NotFound);
        await Post<EngineeringValue>("nonexistent", "current", current, HttpStatusCode.NotFound);
        Console.WriteLine("Generic read routes: a Gateway-only adapter serves current and history; adapters without a handler answer 404.");

        async Task<T?> Post<T>(string adapter, string route, object body, HttpStatusCode expected)
        {
            using var message = new HttpRequestMessage(HttpMethod.Post, $"/api/internal/v1/adapters/{adapter}/{route}")
            {
                Content = JsonContent.Create(body)
            };
            message.Headers.Authorization = new AuthenticationHeaderValue(ServiceCaller.Scheme, "server:" + serverKey);
            using var response = await http.SendAsync(message);
            Check(response.StatusCode == expected, $"{adapter}/{route} expected {expected}, got {response.StatusCode}.");
            return expected == HttpStatusCode.OK ? await response.Content.ReadFromJsonAsync<T>() : default;
        }
    }

    private static void Check(bool passed, string message)
    {
        if (!passed) throw new InvalidOperationException(message);
    }
}
