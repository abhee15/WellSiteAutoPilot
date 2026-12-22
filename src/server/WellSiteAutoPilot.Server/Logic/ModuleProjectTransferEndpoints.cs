using WellSiteAutoPilot.Api.Contracts.Logic;
using WellSiteAutoPilot.Application.Logic.Projects;
using WellSiteAutoPilot.Http;
using WellSiteAutoPilot.Server.Security;

namespace WellSiteAutoPilot.Server.Logic;

/// <summary>
/// Download and import of module projects, kept out of Program.cs and away from the draft endpoints (ADR-013). Both need
/// the same permission as editing a draft; the transfer service keeps drafts private to their author.
/// </summary>
internal static class ModuleProjectTransferEndpoints
{
    public const string ArchiveContentType = "application/zip";

    public static RouteGroupBuilder MapModuleProjectTransfer(this RouteGroupBuilder v1)
    {
        ArgumentNullException.ThrowIfNull(v1);

        v1.MapGet("/guided-module-drafts/{id:guid}/project",
            async (Guid id, string? format, ModuleProjectTransferService transfers, RequestAccessContext access,
                CancellationToken cancellationToken) =>
            {
                // "rules" (the default) imports back as a draft; "dotnet" and "python" are code projects written from the rules.
                var download = await transfers.DownloadAsync(id, access.Subject, ModuleProjectDownloadFormats.Parse(format),
                    cancellationToken);
                return Results.File(download.Content, ArchiveContentType, download.FileName);
            })
            .WithName("DownloadGuidedModuleProject").RequireAuthorization(WellSitePolicies.GuidedDraftManage)
            .Produces(StatusCodes.Status200OK, contentType: ArchiveContentType)
            .Produces<WellSiteProblemDetails>(StatusCodes.Status400BadRequest, "application/problem+json")
            .Produces<WellSiteProblemDetails>(StatusCodes.Status404NotFound, "application/problem+json");

        v1.MapPost("/guided-module-drafts/import",
            async Task<IResult> (HttpRequest request, ModuleProjectTransferService transfers, RequestAccessContext access,
                HttpContext context, CancellationToken cancellationToken) =>
            {
                if (Unreadable(request) is { } refused) return refused;
                var imported = await transfers.ImportAsync(request.Body, access.Subject, access.CreateActor(context), cancellationToken);
                return Results.Created($"/api/v1/guided-module-drafts/{imported.Draft.Id:D}", ToResponse(imported));
            })
            .WithName("ImportGuidedModuleProject").RequireAuthorization(WellSitePolicies.GuidedDraftManage)
            .Accepts<IFormFile>("application/octet-stream")
            .Produces<ModuleProjectImportResponse>(StatusCodes.Status201Created)
            .Produces<WellSiteProblemDetails>(StatusCodes.Status400BadRequest, "application/problem+json")
            .Produces<WellSiteProblemDetails>(StatusCodes.Status415UnsupportedMediaType, "application/problem+json");

        // A code draft's next revision, from a newer copy of its project: changes to code written offline come back here.
        v1.MapPut("/guided-module-drafts/{id:guid}/project",
            async Task<IResult> (Guid id, int expectedRevision, HttpRequest request, ModuleProjectTransferService transfers,
                RequestAccessContext access, HttpContext context, CancellationToken cancellationToken) =>
            {
                if (Unreadable(request) is { } refused) return refused;
                var updated = await transfers.UpdateCodeAsync(id, expectedRevision, request.Body, access.Subject,
                    access.CreateActor(context), cancellationToken);
                return Results.Ok(ToResponse(updated));
            })
            .WithName("UpdateGuidedModuleCodeProject").RequireAuthorization(WellSitePolicies.GuidedDraftManage)
            .Accepts<IFormFile>("application/octet-stream")
            .Produces<ModuleProjectImportResponse>(StatusCodes.Status200OK)
            .Produces<WellSiteProblemDetails>(StatusCodes.Status400BadRequest, "application/problem+json")
            .Produces<WellSiteProblemDetails>(StatusCodes.Status404NotFound, "application/problem+json")
            .Produces<WellSiteProblemDetails>(StatusCodes.Status409Conflict, "application/problem+json")
            .Produces<WellSiteProblemDetails>(StatusCodes.Status415UnsupportedMediaType, "application/problem+json");

        return v1;
    }

    private static IResult? Unreadable(HttpRequest request)
    {
        if (!string.Equals(request.ContentType?.Split(';')[0].Trim(), "application/octet-stream", StringComparison.OrdinalIgnoreCase))
            return Results.Problem(statusCode: StatusCodes.Status415UnsupportedMediaType,
                title: "Send the module project's .zip file as application/octet-stream.");
        // Refused before the body is read when the client says how large it is; the archive reader enforces the same limit
        // while it reads, for a body sent without a length.
        if (request.ContentLength > ModuleProjectArchive.MaximumArchiveBytes) throw ModuleProjectArchive.TooLarge();
        return null;
    }

    private static ModuleProjectImportResponse ToResponse(ModuleProjectImport imported) =>
        new(imported.Draft.Id, imported.Draft.Revision, imported.Draft.Content.Manifest.DisplayName, imported.Ignored,
            imported.UnservedInputs.Select(item =>
                new ModuleProjectUnservedInputResponse(item.InputId, item.Quantity, item.Reason, item.Explanation)).ToArray());
}
