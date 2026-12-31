using WellSiteAutoPilot.Api.Contracts.Executions;

namespace WellSiteAutoPilot.Api.Contracts.ConfiguredLogic;

public sealed record ConfiguredLogicAssetBindingRequest(
    string Role,
    Guid AssetId,
    string ParameterOverridesJson);

public sealed record ConfiguredLogicDataBindingRequest(
    string RequirementId,
    Guid AssetId,
    string ProviderId,
    string ProviderAssetExternalId,
    string ProviderMappingJson);

public sealed record ResolveConfiguredLogicInputsRequest(
    string ModuleManifestJson,
    IReadOnlyCollection<ConfiguredLogicAssetBindingRequest> AssetBindings,
    ConfiguredLogicViewRequest? View = null);

public sealed record ConfiguredLogicScheduleRequest(
    bool Enabled,
    int CadenceSeconds,
    DateTimeOffset StartAtUtc,
    string TimeZoneId)
{
    public int? Every { get; init; }
    public string? Unit { get; init; }
    public bool SkipMissingMonthDay { get; init; }
    public DateTimeOffset? EndAtUtc { get; init; }
}

public sealed record CreateConfiguredLogicRequest(
    string Name,
    string ModuleManifestJson,
    string ParametersJson,
    IReadOnlyCollection<ConfiguredLogicAssetBindingRequest> AssetBindings,
    IReadOnlyCollection<ConfiguredLogicDataBindingRequest> DataBindings,
    ConfiguredLogicScheduleRequest? Schedule,
    ConfiguredLogicViewRequest? View = null,
    ExecutionMode? Mode = null);

public sealed record CreateConfiguredLogicRevisionRequest(
    string ModuleManifestJson,
    string ParametersJson,
    IReadOnlyCollection<ConfiguredLogicAssetBindingRequest> AssetBindings,
    IReadOnlyCollection<ConfiguredLogicDataBindingRequest> DataBindings,
    ConfiguredLogicScheduleRequest? Schedule,
    ConfiguredLogicViewRequest? View = null,
    ExecutionMode? Mode = null);

public sealed record ConfiguredLogicAssetBindingResponse(
    string Role,
    Guid AssetId,
    string ParameterOverridesJson);

public sealed record ConfiguredLogicDataBindingResponse(
    string RequirementId,
    Guid AssetId,
    string ProviderId,
    string ProviderAssetExternalId,
    string ProviderMappingJson);

/// <summary>How one declared input stands on one selected asset. ReasonCode is set unless Readiness is Ready.</summary>
public sealed record ConfiguredLogicInputCheckResponse(
    string RequirementId,
    Guid AssetId,
    ConfiguredLogicInputReadiness Readiness,
    string? ReasonCode);

/// <summary>
/// The input check for an assignment: the data bindings to save, and every input on every selected asset. An
/// Unsupported input has no binding, so it blocks saving until the module or the asset changes.
/// </summary>
public sealed record ResolveConfiguredLogicInputsResponse(
    IReadOnlyCollection<ConfiguredLogicDataBindingResponse> DataBindings,
    IReadOnlyCollection<ConfiguredLogicInputCheckResponse> Inputs);

public sealed record ConfiguredLogicScheduleResponse(
    bool Enabled,
    int CadenceSeconds,
    DateTimeOffset StartAtUtc,
    string TimeZoneId)
{
    public int? Every { get; init; }
    public string? Unit { get; init; }
    public bool SkipMissingMonthDay { get; init; }
    public DateTimeOffset? EndAtUtc { get; init; }
}

public sealed record ConfiguredLogicRevisionResponse(
    Guid Id,
    int RevisionNumber,
    string ModuleId,
    string ModuleVersion,
    string ModuleManifestJson,
    ExecutionMode Mode,
    string ParametersJson,
    ConfiguredLogicRevisionStatus Status,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset? ValidatedAtUtc,
    DateTimeOffset? ActivatedAtUtc,
    ConfiguredLogicScheduleResponse? Schedule,
    IReadOnlyCollection<ConfiguredLogicAssetBindingResponse> AssetBindings,
    IReadOnlyCollection<ConfiguredLogicDataBindingResponse> DataBindings,
    ConfiguredLogicViewResponse? View = null,
    int DraftVersion = 0);

public sealed record ConfiguredLogicResponse(
    Guid Id,
    string Name,
    Guid? ActiveRevisionId,
    DateTimeOffset CreatedAtUtc,
    IReadOnlyCollection<ConfiguredLogicRevisionResponse> Revisions)
{
    public bool CanManage { get; init; }
    public bool CanRequestShadow { get; init; }
    /// <summary>
    /// When the live revision is next due, from the server clock: null without a live enabled schedule. It is when a run
    /// is due, not a promise that one starts then.
    /// </summary>
    public DateTimeOffset? NextRunAtUtc { get; init; }
    /// <summary>
    /// The schedule in effect for the live revision: what it declares unless a pause or frequency change was made after
    /// activation. Null without a live revision or a schedule. Lists show this, not the revision's declared schedule.
    /// </summary>
    public ConfiguredLogicScheduleResponse? EffectiveSchedule { get; init; }
    /// <summary>The schedule in effect is faster than the logic's adapter allows, so its due runs are skipped.</summary>
    public bool BelowMinimum { get; init; }
}

/// <summary>One active configuration a View membership change would affect, for the View's edit page.</summary>
public sealed record AffectedConfiguredLogicResponse(Guid Id, string Name, string Role);

public sealed record ConfiguredLogicViewRequest(Guid ViewId, int ExpectedRevision, string Role);
public sealed record ConfiguredLogicViewResponse(Guid ViewId, int Revision, Guid ConnectionId, string Role);

/// <summary>Live operational observations, separate from the immutable revision being reviewed.</summary>
public sealed record ConfiguredLogicActivityResponse(Guid? ActiveRevisionId, DateTimeOffset ObservedAtUtc,
    DateTimeOffset? NextScheduledAtUtc, ExecutionResponse[] RecentRuns, ConfiguredLogicFanOutSummaryResponse? FanOut = null);

/// <summary>
/// A configuration's current coverage, shown as "N wells: X healthy, Y failed": the active revision's live
/// targets (the View's current members when View-bound, otherwise its fixed asset bindings) and each target's
/// most recent run outcome. Only present once the configuration covers more than one well -- a single-asset
/// configuration's status is already visible from its one run. PendingCount also covers a well the caller
/// cannot see: its latest outcome is never revealed, only that it has not yet shown a healthy or failed run.
/// AddedSinceLastRunAssetIds/RemovedSinceLastRunAssetIds compare the View's current membership against the
/// wells actually covered by the most recent run batch (only set when the active revision is View-bound and
/// at least one run has happened); both are empty when nothing has changed or there is no prior run to diff.
/// Both lists only name wells the caller may read; a well the caller cannot see is counted, never named.
/// </summary>
public sealed record ConfiguredLogicFanOutSummaryResponse(
    int MemberCount, int HealthyCount, int FailedCount, int PendingCount,
    IReadOnlyList<Guid>? AddedSinceLastRunAssetIds = null, IReadOnlyList<Guid>? RemovedSinceLastRunAssetIds = null,
    // Each asset the caller may read, with its own latest run (none yet: no run fields), failures first, at most 50.
    IReadOnlyList<ConfiguredLogicAssetRunResponse>? Assets = null);

/// <summary>One asset of a configuration that runs once per asset, and its own latest run, if any.</summary>
public sealed record ConfiguredLogicAssetRunResponse(Guid AssetId, Guid? ExecutionId, ExecutionStatus? Status,
    DateTimeOffset? RequestedAtUtc);

/// <summary>Pause or resume the live schedule. The reviewed version is sent in If-Match.</summary>
public sealed record ChangeConfiguredLogicScheduleStateRequest(string? Reason);

/// <summary>
/// Change how often the live schedule runs. The reviewed version is sent in If-Match. CadenceSeconds is always the
/// total seconds the client computed; Every/Unit/SkipMissingMonthDay/EndAtUtc are the same calendar-recurrence shape
/// ConfiguredLogicScheduleRequest already models, present only when the new frequency is calendar-based (Days,
/// Weeks or Months) rather than a plain interval.
/// </summary>
public sealed record ChangeConfiguredLogicScheduleFrequencyRequest(int CadenceSeconds, string? Reason)
{
    public int? Every { get; init; }
    public string? Unit { get; init; }
    public bool SkipMissingMonthDay { get; init; }
    public DateTimeOffset? EndAtUtc { get; init; }
}

public sealed record ConfiguredLogicScheduleChangeResponse(
    Guid Id,
    int Version,
    ConfiguredLogicScheduleChangeKind Kind,
    ConfiguredLogicScheduleResponse Schedule,
    string ChangedBy,
    DateTimeOffset ChangedAtUtc,
    string? Reason);

/// <summary>
/// One logic's schedule: what the live revision declares, what is running now, and the changes made since. Saved
/// revisions never change, so a pause or frequency change shows here and not in the revision.
/// </summary>
public sealed record ConfiguredLogicScheduleControlResponse(
    Guid ConfiguredLogicId,
    Guid? ActiveRevisionId,
    string Version,
    ConfiguredLogicScheduleResponse? Declared,
    ConfiguredLogicScheduleResponse? Effective,
    bool DiffersFromRevision,
    DateTimeOffset? NextRunAtUtc,
    int MinimumCadenceSeconds,
    int MaximumCadenceSeconds,
    bool BelowMinimum,
    bool CanManage,
    IReadOnlyCollection<ConfiguredLogicScheduleChangeResponse> Changes,
    ConfiguredLogicScheduleBlockedResponse? LastBlocked = null);

/// <summary>A scheduled start the scheduler refused, with the stable reason code.</summary>
public sealed record ConfiguredLogicScheduleBlockedResponse(
    DateTimeOffset? ScheduledForUtc,
    DateTimeOffset ObservedAtUtc,
    string ReasonCode);
