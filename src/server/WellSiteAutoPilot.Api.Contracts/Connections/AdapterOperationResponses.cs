namespace WellSiteAutoPilot.Api.Contracts.Connections;

/// <summary>
/// <paramref name="ServesNamedPoints"/> is true when the adapter reads any point the provider names, so the listed
/// quantities are suggestions and an author may enter another name.
/// <paramref name="ServesSetpoints"/> is true when the adapter can read a controller setpoint, so the module
/// author may declare one directly by group, ordinal and element id; see SetpointQuantity.
/// <paramref name="ServesAlarmCounts"/> is true when the adapter can read the count of active alarms, for the
/// whole well or one alarm type, so the module author may declare that input directly; see ForeSiteAlarmContract.
/// </summary>
public sealed record AdapterOperationsResponse(string AdapterKey, string DisplayName, string Description,
    IReadOnlyList<AdapterOperationResponse> Operations, IReadOnlyList<AdapterCapabilityGroupResponse> Capabilities,
    bool ServesNamedPoints = false, bool ServesSetpoints = false, bool ServesAlarmCounts = false);
public sealed record AdapterOperationFieldResponse(string Name, string DataType, bool Required, string Description);
public sealed record AdapterOperationSchemaResponse(string Id, IReadOnlyList<AdapterOperationFieldResponse> Fields, string DataType);
public sealed record AdapterOperationLimitsResponse(int MaximumQuantities, int MaximumValueBytes, int MaximumReplyBytes,
    int? TimeoutSeconds, int? MaximumWindowDays, int? MaximumSamples, int? MaximumSourceBytes);
/// <summary>
/// One read the adapter declares. <paramref name="QuantityPattern"/>, when set, makes it a family of readings: any quantity whose
/// whole name matches it is read this way, and <paramref name="Quantity"/> is an example, not a reading to offer by itself.
/// </summary>
public sealed record AdapterOperationResponse(string Key, string DisplayName, string Description, string Capability,
    string CapabilityId, string ContractVersion, string Effect, AdapterOperationSchemaResponse Request,
    AdapterOperationSchemaResponse Response, string TimestampSemantics, string QualitySemantics,
    AdapterOperationLimitsResponse Limits, string? Quantity, string? ResourceKind, string? Unit, string? StructuredSchemaId, AdapterOperationSchemaResponse? StructuredResponse, AdapterOperationDocumentationResponse? Documentation,
    string? StructuredJsonSchema = null, string? QuantityPattern = null);

/// <summary>Connection readiness only. It does not authorize asset reads or assert that an individual point exists.</summary>
public sealed record ConnectionOperationsResponse(Guid ConnectionId, int ConnectionRevision, string AdapterKey,
    string State, string Reason, IReadOnlyList<string> OperationKeys);

/// <summary>Metadata eligibility only. This response authorizes no execution and contains no source IDs/settings/values.</summary>
public sealed record AssetOperationsResponse(Guid ConnectionId, int ConnectionRevision, Guid AssetId, string AdapterKey,
    string ConnectionState, IReadOnlyList<AssetOperationEligibilityResponse> Operations);
public sealed record AssetOperationEligibilityResponse(string Key, string ContractVersion, AssetOperationEligibilityState State, string Reason);

public sealed record AdapterWorkflowStepResponse(string Key, string Description, string? ProviderApi,
    string? Requirement, string? OnFailure);
public sealed record AdapterWorkflowGuideResponse(string Key, string DisplayName, string Purpose, string Readiness,
    IReadOnlyList<string> OperationKeys, IReadOnlyList<AdapterWorkflowStepResponse> Steps, string ContractVersion);
public sealed record AdapterCapabilityGroupResponse(string Key, string DisplayName, string Description,
    string ContractVersion, IReadOnlyList<string> OperationKeys,
    IReadOnlyList<AdapterWorkflowGuideResponse>? Workflows = null);
public sealed record AdapterOperationDocumentationResponse(string Invocation, string ExecutionBoundary,
    string RequestExampleJson, string ResponseExampleJson, string? ProviderReference = null);
