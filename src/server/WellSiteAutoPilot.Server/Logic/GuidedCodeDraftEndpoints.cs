using WellSiteAutoPilot.Api.Contracts.Logic;
using WellSiteAutoPilot.Application.Logic;
using WellSiteAutoPilot.Http;
using WellSiteAutoPilot.Server.Security;

namespace WellSiteAutoPilot.Server.Logic;

/// <summary>
/// Submitting a code draft, one written offline and imported, for review. The app builds the package from the draft's own
/// source, so a .NET draft that doesn't build is refused here with the compiler's errors. A code draft is read, downloaded,
/// withdrawn and deleted through the same endpoints as any draft.
/// </summary>
internal static class GuidedCodeDraftEndpoints
{
    public static RouteGroupBuilder MapGuidedCodeDrafts(this RouteGroupBuilder v1)
    {
        ArgumentNullException.ThrowIfNull(v1);

        v1.MapPost("/guided-module-drafts/{id:guid}/code-submit",
            async (Guid id, SubmitGuidedCodeRequest request, GuidedModuleDraftService drafts, RequestAccessContext access,
                HttpContext context, CancellationToken cancellationToken) =>
            {
                var receipt = await drafts.SubmitCodeAsync(id, request.ExpectedRevision, access.Subject, access.CreateActor(context),
                    cancellationToken);
                return new GuidedModuleSubmissionResponse(receipt.DraftId, receipt.Revision, receipt.PackageSha256, receipt.SubmittedAtUtc);
            })
            .WithName("SubmitGuidedModuleCode").RequireAuthorization(WellSitePolicies.GuidedDraftManage)
            .Produces<GuidedModuleSubmissionResponse>()
            .Produces<WellSiteProblemDetails>(StatusCodes.Status400BadRequest, "application/problem+json")
            .Produces<WellSiteProblemDetails>(StatusCodes.Status404NotFound, "application/problem+json")
            .Produces<WellSiteProblemDetails>(StatusCodes.Status409Conflict, "application/problem+json");

        return v1;
    }
}
