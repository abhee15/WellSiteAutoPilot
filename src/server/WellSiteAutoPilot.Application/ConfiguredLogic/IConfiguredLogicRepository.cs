using WellSiteAutoPilot.Application.Scheduling;
using WellSiteAutoPilot.Application.Security;
using WellSiteAutoPilot.Domain.ConfiguredLogic;

namespace WellSiteAutoPilot.Application.ConfiguredLogic;

public interface IConfiguredLogicRepository
{
    Task SetRevisionValidatedAuthorizedAsync(ConfiguredLogicRevision reviewedRevision, AccessSubject subject,
        SecurityActorContext actor, CancellationToken cancellationToken = default);

    Task ActivateRevisionAuthorizedAsync(ConfiguredLogicRevision reviewedRevision, Guid? expectedActiveRevisionId,
        AccessSubject subject, SecurityActorContext actor, CancellationToken cancellationToken = default);

    /// <summary>
    /// Deletes a Draft revision. When it is the configuration's only revision, the whole (never-activated)
    /// Configured Logic definition is deleted with it.
    /// </summary>
    Task DeleteRevisionAuthorizedAsync(ConfiguredLogicRevision draftRevision, AccessSubject subject,
        SecurityActorContext actor, CancellationToken cancellationToken = default);

    /// <summary>
    /// Applies a live schedule change under the same grant, scope and audit rules as revision activation. The actor is
    /// recorded as the author; the request's own author is ignored.
    /// </summary>
    Task<ConfiguredLogicScheduleState> ApplyScheduleChangeAuthorizedAsync(ConfiguredLogicScheduleChangeRequest request,
        AccessSubject subject, SecurityActorContext actor, CancellationToken cancellationToken = default);

    Task AddAuthorizedAsync(ConfiguredLogicDefinition definition, AccessSubject subject, SecurityActorContext actor,
        CancellationToken cancellationToken = default);

    Task UpdateDraftAuthorizedAsync(ConfiguredLogicRevision revision, int expectedDraftVersion,
        AccessSubject subject, SecurityActorContext actor, CancellationToken cancellationToken = default);

    Task AddRevisionAuthorizedAsync(ConfiguredLogicRevision revision, AccessSubject subject, SecurityActorContext actor,
        CancellationToken cancellationToken = default);

    Task<ConfiguredLogicDefinition?> GetAuthorizedAsync(AccessSubject subject, Guid id,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyCollection<ConfiguredLogicDefinition>> ListAuthorizedAsync(AccessSubject subject, int limit,
        int offset = 0, CancellationToken cancellationToken = default);

    Task AddAsync(
        ConfiguredLogicDefinition configuredLogic,
        SecurityActorContext? actor = null,
        CancellationToken cancellationToken = default);

    Task AddRevisionAsync(
        ConfiguredLogicRevision revision,
        SecurityActorContext? actor = null,
        CancellationToken cancellationToken = default);

    Task<ConfiguredLogicDefinition?> GetAsync(
        Guid configuredLogicId,
        CancellationToken cancellationToken = default);

    Task<ConfiguredLogicDefinition?> GetInScopeAsync(
        Guid configuredLogicId,
        IReadOnlyCollection<Guid> allowedAssetIds,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyCollection<ConfiguredLogicDefinition>> ListAsync(
        int limit,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyCollection<ConfiguredLogicDefinition>> ListInScopeAsync(
        int limit,
        IReadOnlyCollection<Guid> allowedAssetIds,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// One page of the active scheduled configurations, ordered by name then id. Pass the last item of the previous
    /// page as <paramref name="after"/> to continue; an empty page means the end.
    /// </summary>
    Task<IReadOnlyCollection<ConfiguredLogicDefinition>> ListActiveScheduledAsync(
        int limit,
        ConfiguredLogicPageCursor? after = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// The active configurations whose live revision is bound to this View -- shown on the View's edit page so a
    /// membership change can say which configurations it affects. Visibility follows the same per-user Asset scope
    /// as <see cref="ListAuthorizedAsync"/>; a configuration whose bound assets the caller cannot see is omitted.
    /// </summary>
    Task<IReadOnlyCollection<ConfiguredLogicDefinition>> ListReferencingViewAuthorizedAsync(AccessSubject subject,
        Guid viewId, CancellationToken cancellationToken = default);

    /// <summary>
    /// The View's current member Asset IDs, read directly (no per-user visibility filtering): a run-time
    /// caller needs the deployment's true membership, not what one person can see. Used to make a run "follow
    /// the View" instead of the Asset IDs frozen into the revision at its last save. Throws if the View no
    /// longer exists.
    /// </summary>
    Task<IReadOnlyList<Guid>> GetViewMemberAssetIdsAsync(Guid viewId, CancellationToken cancellationToken = default);

    Task SetRevisionValidatedAsync(
        Guid configuredLogicId,
        Guid revisionId,
        DateTimeOffset validatedAtUtc,
        SecurityActorContext? actor = null,
        int expectedDraftVersion = 0,
        CancellationToken cancellationToken = default);

    Task ActivateRevisionAsync(
        Guid configuredLogicId,
        Guid revisionId,
        DateTimeOffset activatedAtUtc,
        Guid? expectedActiveRevisionId,
        SecurityActorContext? actor = null,
        CancellationToken cancellationToken = default);
}

/// <summary>Position after which the next page of a name-ordered configured logic list continues.</summary>
public sealed record ConfiguredLogicPageCursor(string Name, Guid Id);
