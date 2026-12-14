using WellSiteAutoPilot.Application.Security;
using WellSiteAutoPilot.Failures;

namespace WellSiteAutoPilot.Application.Scheduling;

public enum SchedulerReadAuthoritySource
{
    /// <summary>Nothing has ever been configured: schedules run with no delegated read authority.</summary>
    Unset,

    /// <summary>Resolved from the deployment configuration file or environment (dev-only path, no admin override saved).</summary>
    Configuration,

    /// <summary>Resolved from the admin-editable deployment setting stored in the database (ADR-010).</summary>
    Database
}

public sealed record SchedulerReadAuthorityStatus(
    ReadAuthorityMode Mode,
    Guid? ServicePrincipalUserId,
    string? ServicePrincipalIdentityName,
    bool ServicePrincipalIsActive,
    SchedulerReadAuthoritySource Source,
    DateTimeOffset? UpdatedAtUtc,
    Guid? UpdatedByUserId);

/// <summary>
/// Reads and administers the Scheduler read-authority deployment setting (ADR-010) behind the
/// <c>security.manage</c> permission, reusing the same <see cref="IUserIdentityRepository"/> that the resolver
/// itself consults so the status screen and the resolved authority can never disagree.
/// </summary>
public sealed class SchedulerReadAuthoritySettingService(
    ISchedulerReadAuthoritySettingRepository settings,
    IUserIdentityRepository identities,
    ScheduledReadAuthorityOptions options)
{
    public async Task<SchedulerReadAuthorityStatus> GetStatusAsync(CancellationToken cancellationToken = default)
    {
        var stored = await settings.GetAsync(cancellationToken);
        return await ToStatusAsync(stored, cancellationToken);
    }

    public async Task<SchedulerReadAuthorityStatus> SetAsync(Guid? servicePrincipalUserId, Guid changedByUserId,
        string changedByIdentity, CancellationToken cancellationToken = default)
    {
        if (servicePrincipalUserId is { } id)
        {
            var identity = await identities.GetIdentityAsync(id, cancellationToken);
            if (identity is null || !identity.IsActive)
                throw new WellSiteAutoPilotException("SCHEDULER_READ_AUTHORITY_PRINCIPAL_INVALID", FailureKind.Validation,
                    "The selected user is not an active security user.");
        }

        await settings.SetAsync(servicePrincipalUserId, changedByUserId, changedByIdentity, cancellationToken);
        return await GetStatusAsync(cancellationToken);
    }

    private async Task<SchedulerReadAuthorityStatus> ToStatusAsync(SchedulerReadAuthoritySetting? stored,
        CancellationToken cancellationToken)
    {
        var effectivePrincipalId = stored is not null ? stored.ServicePrincipalUserId : options.ServicePrincipalUserId;
        var source = stored is not null
            ? SchedulerReadAuthoritySource.Database
            : options.ServicePrincipalUserId is not null
                ? SchedulerReadAuthoritySource.Configuration
                : SchedulerReadAuthoritySource.Unset;
        var identity = effectivePrincipalId is { } id ? await identities.GetIdentityAsync(id, cancellationToken) : null;
        return new SchedulerReadAuthorityStatus(options.Mode, effectivePrincipalId, identity?.IdentityName, identity?.IsActive ?? false,
            source, stored?.UpdatedAtUtc, stored?.UpdatedByUserId);
    }
}
