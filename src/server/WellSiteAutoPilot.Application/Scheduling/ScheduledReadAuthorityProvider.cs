using WellSiteAutoPilot.Application.Security;

namespace WellSiteAutoPilot.Application.Scheduling;

/// <summary>
/// Which identity a scheduled live read runs as (P235, ADR-010). The mode is a deployment-wide configuration
/// value; it is never re-derived per occurrence and never silently substituted for the other mode.
/// </summary>
public enum ReadAuthorityMode
{
    /// <summary>Scheduled reads run under the Integration Gateway's own account (the same Windows identity that
    /// already calls ForeSite/CygNet). The per-asset grant check is skipped; every structural pin check
    /// (active configuration, Asset owner/source binding, connection enabled at the pinned revision, read-plan
    /// expiry/revocation) still applies. This is the default, so a fresh install can run scheduled live reads
    /// with nothing configured.</summary>
    Gateway,

    /// <summary>Scheduled reads act as one designated security user (the Scheduler service principal). Reads are
    /// also checked against that principal's scoped grants, exactly as before this mode existed. Opt-in, for
    /// deployments that must restrict which assets a schedule can reach.</summary>
    ServicePrincipal,
}

/// <summary>
/// Designated service principal a schedule acts as for live provider reads. It is a normal security user
/// (<c>security.users</c>) whose scoped grants bound what schedules may read; there is no ambient authority.
/// </summary>
public sealed class ScheduledReadAuthorityOptions
{
    public const string SectionName = "Scheduler:ReadAuthority";

    public ReadAuthorityMode Mode { get; set; } = ReadAuthorityMode.Gateway;

    public Guid? ServicePrincipalUserId { get; set; }
}

/// <summary>Outcome of resolving the delegated read authority for one scheduled occurrence.</summary>
public sealed record DelegatedReadAuthority(AccessSubject? Subject, Guid? PrincipalId, string? RefusalCode, ReadAuthorityMode Mode)
{
    /// <summary>Audit actor identity for this authority: the explicit scheduler actor in Gateway mode, or the
    /// resolved principal in ServicePrincipal mode. Never omitted so every audit row names who acted.</summary>
    public string ActorIdentity => Mode == ReadAuthorityMode.Gateway ? GatewayActorIdentity : $"service-principal:{PrincipalId}";

    public const string GatewayActorIdentity = "system:scheduler";

    /// <summary>No principal resolved; the occurrence proceeds under the Gateway's own account.</summary>
    public static DelegatedReadAuthority Gateway { get; } = new(null, null, null, ReadAuthorityMode.Gateway);
}

public interface IScheduledReadAuthorityProvider
{
    Task<DelegatedReadAuthority> ResolveAsync(Guid configuredLogicId, Guid revisionId, DateTimeOffset scheduledForUtc,
        CancellationToken cancellationToken = default);

    Task RecordUseAsync(Guid configuredLogicId, Guid revisionId, DateTimeOffset scheduledForUtc, DelegatedReadAuthority authority,
        Guid executionId, CancellationToken cancellationToken = default);
}

public interface IDelegatedAuthorityAuditWriter
{
    Task WriteAsync(DateTimeOffset atUtc, string action, string actorIdentity, Guid configuredLogicId,
        object details, CancellationToken cancellationToken = default);
}

/// <summary>
/// The deployment-level override of the Scheduler service principal (ADR-010): administrator-editable through the
/// Configuration page, stored in the database and audited. The configuration file or environment value
/// (<see cref="ScheduledReadAuthorityOptions"/>) remains the fallback and the development path when no override
/// has ever been saved.
/// </summary>
public sealed record SchedulerReadAuthoritySetting(Guid? ServicePrincipalUserId, DateTimeOffset UpdatedAtUtc, Guid? UpdatedByUserId);

public interface ISchedulerReadAuthoritySettingRepository
{
    /// <summary>Null means no override has ever been saved; the caller should fall back to configuration.
    /// A non-null setting with a null <see cref="SchedulerReadAuthoritySetting.ServicePrincipalUserId"/> means an
    /// administrator explicitly cleared it, which also overrides configuration.</summary>
    Task<SchedulerReadAuthoritySetting?> GetAsync(CancellationToken cancellationToken = default);

    /// <summary>Stores the override (or clears it with a null principal), auditing the change in the same
    /// transaction. The caller must already have verified the principal, if any, is an active user.</summary>
    Task SetAsync(Guid? servicePrincipalUserId, Guid changedByUserId, string changedByIdentity,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// In <see cref="ReadAuthorityMode.Gateway"/> (the default), resolves no principal: the occurrence proceeds under
/// the Gateway's own account and skips the per-asset grant check, while every structural pin check still applies.
/// In <see cref="ReadAuthorityMode.ServicePrincipal"/> (opt-in), re-evaluates the service principal on every
/// occurrence (fail closed): deactivating the user, removing the configuration or clearing it revokes the
/// delegation immediately; grants themselves are re-checked by the read-plan pinning step. Every refusal or use
/// is audited in both modes.
/// </summary>
public sealed class ScheduledReadAuthorityProvider(
    ScheduledReadAuthorityOptions options,
    IUserIdentityRepository identities,
    IDelegatedAuthorityAuditWriter audit,
    TimeProvider timeProvider,
    ISchedulerReadAuthoritySettingRepository? settingRepository = null) : IScheduledReadAuthorityProvider
{
    public const string PrincipalRevoked = "SCHEDULER_READ_AUTHORITY_REVOKED";

    public async Task<DelegatedReadAuthority> ResolveAsync(Guid configuredLogicId, Guid revisionId,
        DateTimeOffset scheduledForUtc, CancellationToken cancellationToken = default)
    {
        if (options.Mode == ReadAuthorityMode.Gateway)
        {
            return DelegatedReadAuthority.Gateway;
        }

        var stored = settingRepository is null ? null : await settingRepository.GetAsync(cancellationToken);
        var configuredPrincipalId = stored is not null ? stored.ServicePrincipalUserId : options.ServicePrincipalUserId;
        if (configuredPrincipalId is not { } principalId || principalId == Guid.Empty)
        {
            return new DelegatedReadAuthority(null, null, null, ReadAuthorityMode.ServicePrincipal);
        }

        var identity = await identities.GetIdentityAsync(principalId, cancellationToken);
        if (identity is null || !identity.IsActive)
        {
            var refusedActor = $"service-principal:{principalId}";
            await audit.WriteAsync(timeProvider.GetUtcNow(), "scheduler.delegation.refused", refusedActor, configuredLogicId,
                new { RevisionId = revisionId, ScheduledForUtc = scheduledForUtc, Reason = identity is null ? "principal-missing" : "principal-inactive" },
                cancellationToken);
            return new DelegatedReadAuthority(null, principalId, PrincipalRevoked, ReadAuthorityMode.ServicePrincipal);
        }

        return new DelegatedReadAuthority(new AccessSubject(principalId), principalId, null, ReadAuthorityMode.ServicePrincipal);
    }

    public Task RecordUseAsync(Guid configuredLogicId, Guid revisionId, DateTimeOffset scheduledForUtc, DelegatedReadAuthority authority,
        Guid executionId, CancellationToken cancellationToken = default) =>
        audit.WriteAsync(timeProvider.GetUtcNow(), "scheduler.delegation.used", authority.ActorIdentity, configuredLogicId,
            new { RevisionId = revisionId, ScheduledForUtc = scheduledForUtc, ExecutionId = executionId }, cancellationToken);
}
