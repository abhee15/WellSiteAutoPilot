using WellSiteAutoPilot.Application.Logic;
using WellSiteAutoPilot.Application.Logic.Projects;
using WellSiteAutoPilot.Http;
using WellSiteAutoPilot.Server.Security;

namespace WellSiteAutoPilot.Server.Connections;

/// <summary>
/// The adapter file (adapter.json) of an installed adapter that modules can be written for: the same generated stub a downloaded
/// module project carries, written from the installed descriptor (ADR-013), so a project can be started offline from what this
/// deployment actually has installed. Read-only metadata: no provider read, settings or asset identities.
/// </summary>
internal static class AdapterFileEndpoints
{
    public const string ContentType = "application/json";

    public static RouteGroupBuilder MapAdapterFile(this RouteGroupBuilder v1)
    {
        ArgumentNullException.ThrowIfNull(v1);

        v1.MapGet("/connections/adapters/{adapterKey}/adapter-file",
            async (string adapterKey, GuidedProviderCatalogue catalogue, CancellationToken cancellationToken) =>
                await catalogue.FindAsync(adapterKey, cancellationToken) is { } provider
                    ? Results.File(ModuleProjectFormat.WriteAdapterStub(ModuleProjectAdapterStub.From(provider)).Content.ToArray(),
                        ContentType, ModuleProjectFormat.AdapterFileName)
                    : Results.NotFound())
            .WithName("DownloadAdapterFile").RequireAuthorization(WellSitePolicies.ConnectionsRead)
            .Produces(StatusCodes.Status200OK, contentType: ContentType)
            .Produces(StatusCodes.Status404NotFound)
            .Produces<WellSiteProblemDetails>(StatusCodes.Status503ServiceUnavailable, "application/problem+json");

        return v1;
    }
}
