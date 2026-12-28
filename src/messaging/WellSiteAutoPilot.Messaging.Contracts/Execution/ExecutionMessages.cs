namespace WellSiteAutoPilot.Messaging.Contracts.Execution;

public sealed record ExecutionRequestedV1(
    Guid ExecutionId,
    Guid LogicInstanceId,
    string ModuleId,
    string ModuleVersion,
    Guid ConfigurationRevisionId,
    Guid AssetId,
    string AssetExternalId,
    string Quantity,
    string Mode,
    DateTimeOffset RequestedAtUtc);

public sealed record ExecutionCompletedV1(
    Guid ExecutionId,
    DateTimeOffset StartedAtUtc,
    DateTimeOffset CompletedAtUtc,
    string ResultCode,
    string? OutputJson);

public sealed record ExecutionFailedV1(
    Guid ExecutionId,
    DateTimeOffset StartedAtUtc,
    DateTimeOffset FailedAtUtc,
    string FailureCode,
    bool RequiresAttention);


public sealed record ExecutionAssetBindingV2(
    string Role,
    Guid AssetId,
    string ParameterOverridesJson);

public sealed record ExecutionInputBindingV2(
    string RequirementId,
    Guid AssetId,
    string ProviderId,
    string ProviderAssetExternalId,
    string Quantity,
    string Access,
    string? CanonicalUnit,
    int? MaximumAgeSeconds,
    bool AllowUncertainQuality,
    string ProviderMappingJson,
    ExecutionReadSourceV3? Source = null, string? RequiredCapability = null, string? SchemaId = null,
    int? WindowMinutes = null, string? Aggregation = null, int? MinimumSamples = null, int? MinimumCoveragePercent = null,
    string? Where = null);

public sealed record ExecutionRequestedV2(
    Guid ExecutionId,
    Guid ConfiguredLogicId,
    Guid ConfigurationRevisionId,
    string ModuleId,
    string ModuleVersion,
    string Mode,
    string ParametersJson,
    IReadOnlyCollection<ExecutionAssetBindingV2> Assets,
    IReadOnlyCollection<ExecutionInputBindingV2> Inputs,
    DateTimeOffset RequestedAtUtc,
    IReadOnlyDictionary<string, string>? PreviousState = null);

public sealed record ExecutionCompletedV2(
    Guid ExecutionId,
    DateTimeOffset StartedAtUtc,
    DateTimeOffset CompletedAtUtc,
    string ResultCode,
    string OutputJson);

public sealed record ExecutionFailedV2(
    Guid ExecutionId,
    DateTimeOffset StartedAtUtc,
    DateTimeOffset FailedAtUtc,
    string FailureCode,
    bool RequiresAttention,
    IReadOnlyCollection<ExecutionInputDiagnosticV1>? InputDiagnostics = null);

/// <summary>
/// One input's evidence on a failed run. <paramref name="Unit"/> is the unit the provider reported with the value.
/// <paramref name="ProviderMessage"/> is what the provider said when it refused the read (ADR-014).
/// <paramref name="DeclaredUnit"/> is the unit the module declares, set by the Server from the run's own snapshot on a
/// unit mismatch only, never taken from the worker (gap 62). Both are additive, so older workers and stored rows simply have none.
/// </summary>
public sealed record ExecutionInputDiagnosticV1(string RequirementId, Guid AssetId, Guid? ConnectionId,
    string Quantity, string? Unit, decimal? Value, DateTimeOffset? TimestampUtc,
    DateTimeOffset? RetrievedAtUtc, string? TimestampKind, string Quality, string OutcomeCode,
    string? ProviderMessage = null, string? DeclaredUnit = null);

public sealed record ExecutionStartedV2(Guid ExecutionId, DateTimeOffset StartedAtUtc);

// Hosted requests require immutable package identity. V1/V2 retain built-in behavior.
// Results still use V2: their shape/semantics do not change with package transport.
public sealed record ExecutionPackageV3(string Sha256, string ReviewedManifestJson);

public sealed record ExecutionRequestedV3(ExecutionRequestedV2 Execution, ExecutionPackageV3 Package);

// Additive V3 input metadata. The opaque reference selects a persisted, server-owned
// read plan; these display fields never authorize routing or carry connection settings.
public sealed record ExecutionReadSourceV3(
    Guid ReadPlanId, Guid ConnectionId, int ConnectionRevision,
    Guid SourceBindingId, string ResourceKind);
