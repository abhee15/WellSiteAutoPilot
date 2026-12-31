namespace WellSiteAutoPilot.Api.Contracts.Security;

/// <param name="Permissions">Permission keys the client uses to show or hide work areas and actions.</param>
/// <param name="RoleNames">
/// Names of the roles the person holds right now, shown in their own account summary. Display data only: clients
/// decide nothing from these names, and the server reauthorizes every action.
/// </param>
public sealed record CurrentUserResponse(Guid UserId, string IdentityName, string? DisplayName,
    bool IsActive, IReadOnlyCollection<string> Permissions, IReadOnlyCollection<string> RoleNames);

/// <param name="ActiveDirectGrantCount">
/// Active role grants assigned to this user directly. Access that comes through a Windows
/// group is proven at sign-in and is not counted here.
/// </param>
public sealed record SecurityUserResponse(Guid UserId, string IdentityName, string? DisplayName,
    bool IsActive, DateTimeOffset CreatedAtUtc, DateTimeOffset LastSeenAtUtc, int ActiveDirectGrantCount);

/// <summary>Protected, server-filtered directory page; direct counts exclude group-derived access.</summary>
public sealed record SecurityUserDirectoryPageResponse(
    IReadOnlyCollection<SecurityUserResponse> Items, string? NextCursor);

/// <summary>
/// The Scheduler read-authority deployment setting (ADR-010): the service principal, if any, that scheduled runs
/// act as when reading live provider data. <paramref name="Source"/> is "Database" when an administrator has saved
/// or cleared it here, "Configuration" when it still falls back to the deployment configuration file or environment
/// (dev-only), or "Unset" when nothing is configured at all.
/// </summary>
public sealed record SchedulerReadAuthorityResponse(string Mode, Guid? ServicePrincipalUserId, string? ServicePrincipalIdentityName,
    bool ServicePrincipalIsActive, string Source, DateTimeOffset? UpdatedAtUtc, Guid? UpdatedByUserId);

/// <summary>Sets (or clears, with a null <see cref="ServicePrincipalUserId"/>) the Scheduler read-authority setting.</summary>
public sealed record SetSchedulerReadAuthorityRequest(Guid? ServicePrincipalUserId);
