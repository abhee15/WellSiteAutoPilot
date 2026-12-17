using System.Text.Json.Serialization;

namespace WellSiteAutoPilot.Api.Contracts.Logic;

public sealed record GuidedThresholdDefinitionRequest(string Parameter, decimal Default, string OutcomeCode, string Title, string Detail);

/// <summary>A null Definition saves a contract-only draft: a typed manifest with no logic to preview or submit.</summary>
public sealed record SaveGuidedModuleDraftRequest(string ManifestJson, GuidedThresholdDefinitionRequest? Definition, int? ExpectedRevision,
    IReadOnlyList<GuidedSampleCaseRequest>? SampleCases = null, IReadOnlyList<GuidedSourceHintRequest>? SourceHints = null,
    string? RulesJson = null, string? ScenariosJson = null);

/// <summary>Where an author wants an input read from: a preference unless Required. Parameters is a JSON object as text.</summary>
public sealed record GuidedSourceHintRequest(string InputId, string ExternalSource);

/// <summary>An authored sample. ExpectedOutcome is the author's assertion: null for none, NONE for not triggered, else the rule outcome code.</summary>
public sealed record GuidedSampleCaseRequest(string Name, decimal? Value, decimal? CasingPsi, decimal? TubingPsi, string? ExpectedOutcome);

public sealed record GuidedModuleDraftResponse(Guid Id, int Revision, string ManifestJson, GuidedThresholdDefinitionRequest? Definition,
    IReadOnlyList<GuidedSampleCaseRequest>? SampleCases = null, IReadOnlyList<GuidedSourceHintRequest>? SourceHints = null,
    string? RulesJson = null, string? ScenariosJson = null, DateTimeOffset? UpdatedAtUtc = null, bool Submitted = false,
    GuidedModuleReviewSummaryResponse? LatestReview = null);

public sealed record GuidedModuleReviewSummaryResponse(int Revision, string Status, DateTimeOffset SubmittedAtUtc,
    DateTimeOffset? DecidedAtUtc = null, string? DecisionBy = null, string? Reason = null);

public sealed record GuidedProviderResponse(string AdapterKey, string DisplayName, bool CurrentValuesOnly,
    IReadOnlyList<GuidedExternalSourceResponse> ExternalSources);

public sealed record GuidedExternalSourceResponse(string Key, string DisplayName);

/// <summary>
/// Static, asset-independent guidance for the reading picker: ForeSite's own published knowledge of which well
/// types report a reading. Advisory only (P222/P226): the author has no asset yet, so nothing here is checked
/// against a real well until configuration time. There is no equivalent setpoint guidance: a typed setpoint
/// declaration (group/ordinal/element, P223/P225/P229) has no fixed catalogue to compare against pre-authoring —
/// it is checked only against the real asset's data groups at configuration time.
/// </summary>
public sealed record GuidedAuthoringGuidanceResponse(IReadOnlyList<GuidedReadingGuidanceResponse> Readings);

/// <summary>A ForeSite surveillance quantity and the well types it is ever reported for.</summary>
public sealed record GuidedReadingGuidanceResponse(string Quantity, IReadOnlyList<string> WellTypes);

/// <summary>A catalogue entry for a working example module. Starting one makes a new draft from it.</summary>
public sealed record GuidedModuleSampleResponse(string Id, string Title, string Summary, string AdapterKey, string Category,
    IReadOnlyList<string> Tags, IReadOnlyList<string> Showcases, IReadOnlyList<string> Limitations);

public sealed record GuidedPressureReadingRequest(decimal? CasingPsi, decimal? TubingPsi);

public sealed record PreviewGuidedModuleDraftRequest(int ExpectedRevision, decimal? Value, string ParametersJson, GuidedPressureReadingRequest? Pressure = null);

public sealed record GuidedModulePreviewResponse(int Revision, string PackageSha256, string? OutcomeCode,
    string? FailureCode, string? RecommendationTitle, string? RecommendationDetail, decimal? DifferentialPsi = null,
    string? ObservedOutcome = null);

public sealed record GuidedModuleReviewItemResponse(Guid DraftId, int Revision, string DisplayName, DateTimeOffset SubmittedAtUtc);

public sealed record GuidedModuleReviewResponse(Guid DraftId, int Revision, string PackageSha256, DateTimeOffset SubmittedAtUtc,
    string ReviewedManifestJson, GuidedThresholdDefinitionRequest? Definition, IReadOnlyList<GuidedModuleReviewCaseResponse> Cases,
    string? RulesJson = null, string? RulesEvidenceJson = null, string Status = "InReview",
    DateTimeOffset? DecidedAtUtc = null, string? DecisionBy = null, string? Reason = null);

public sealed record GuidedModuleReviewCaseResponse(decimal? Value, string? OutcomeCode, string? FailureCode,
    GuidedPressureReadingRequest? Pressure = null, decimal? DifferentialPsi = null);

public sealed record ApproveGuidedModuleSubmissionRequest(string PackageSha256, string Reason);

public sealed record RequestGuidedModuleChangesRequest(string Reason);

public sealed record SubmitGuidedModuleDraftRequest(int ExpectedRevision, IReadOnlyList<decimal?>? Readings,
    IReadOnlyList<GuidedPressureReadingRequest>? PressureReadings = null);

public sealed record GuidedModuleSubmissionResponse(Guid DraftId, int Revision, string PackageSha256, DateTimeOffset SubmittedAtUtc);

public sealed record GuidedLivePreviewRequest(int ExpectedRevision, Guid AssetId);

public sealed record GuidedAssetCompatibilityResponse(IReadOnlyList<GuidedInputCompatibilityResponse> Inputs);

public sealed record GuidedInputCompatibilityResponse(string InputId, string Quantity, string Status, string? ReasonCode,
    long? AgeSeconds = null, int? MaximumAgeSeconds = null);

public sealed record GuidedRulesLivePreviewResponse(int Revision, string? FailureCode, GuidedRulesPreviewResponse? Result,
    IReadOnlyList<GuidedLiveReadingResponse> Readings);

public sealed record GuidedLivePreviewResponse(int Revision, string PackageSha256, string? OutcomeCode, string? FailureCode,
    decimal? DifferentialPsi, IReadOnlyList<GuidedLiveReadingResponse> Readings);

public sealed record GuidedLiveReadingResponse(string InputId, string Quantity, decimal? Value, string Unit,
    DateTimeOffset TimestampUtc, string Quality, string? TimestampKind, GuidedLiveHistoryResponse? History = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Text = null);

public sealed record GuidedLiveHistoryResponse(DateTimeOffset WindowStartUtc, DateTimeOffset WindowEndUtc, int SampleCount,
    int ExcludedSampleCount, int CoveredSeconds, DateTimeOffset FirstSampleUtc, DateTimeOffset LastSampleUtc);

public sealed record GuidedHistoryPreviewRequest(int ExpectedRevision, Guid AssetId, string InputId,
    DateTimeOffset? StartUtc, DateTimeOffset? EndUtc, int MaximumSamples, GuidedSiteHistoryWindowRequest? SiteWindow = null);

public sealed record GuidedSiteHistoryWindowRequest(string EndLocal, string TimeZoneId, int DurationMinutes);

public sealed record GuidedHistoryPreviewResponse(string Quantity, DateTimeOffset StartUtc, DateTimeOffset EndUtc,
    bool Truncated, IReadOnlyList<GuidedHistorySampleResponse> Samples);

public sealed record GuidedHistorySampleResponse(decimal Value, string Unit, DateTimeOffset TimestampUtc, string Quality);

public sealed record GuidedQuantityDiscoveryRequest(int ExpectedRevision, Guid AssetId, string Capability,
    DateTimeOffset? StartUtc = null, DateTimeOffset? EndUtc = null, GuidedSiteHistoryWindowRequest? SiteWindow = null);

public sealed record GuidedQuantitySourcesRequest(int ExpectedRevision, Guid AssetId);

public sealed record GuidedQuantitySourcesResponse(IReadOnlyList<string> Sources);

public sealed record GuidedQuantityDiscoveryResponse(bool Supported, IReadOnlyList<GuidedDiscoveredQuantityResponse> Quantities,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? EvidenceStatus,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] GuidedReportedWellTestResponse? WellTest);

public sealed record GuidedReportedWellTestResponse(DateTimeOffset? SampleDate, DateTimeOffset? TestEndDate,
    string? Status, string? Classification, string? Validation);

public sealed record GuidedDiscoveredQuantityResponse(string Quantity, string? Unit, string Status);

public sealed record GuidedProductionDaysPreviewRequest(int ExpectedRevision, Guid AssetId, DateTimeOffset StartUtc, DateTimeOffset EndUtc,
    string? Quantity = null);

public sealed record GuidedProductionDaysPreviewResponse(string? Unit, DateTimeOffset RetrievedAtUtc,
    IReadOnlyList<GuidedProductionDayResponse> Days);

public sealed record GuidedProductionDayResponse(DateTimeOffset Start, DateTimeOffset End, decimal? Value);

public sealed record GuidedSurfaceCardsPreviewResponse(string? Quality, DateTimeOffset? RetrievedAtUtc,
    IReadOnlyList<GuidedSurfaceCardResponse> Cards);

public sealed record GuidedSurfaceCardResponse(string Id, string Kind, string CapturedAtUtc,
    string PositionUnit, string LoadUnit, IReadOnlyList<decimal> Position, IReadOnlyList<decimal> Load);

/// <summary>A named number: an input reading or a setting value typed in to try a module's rules. A true or false setting is 1 or 0.</summary>
public sealed record GuidedRuleValue(string Name, decimal Value);

/// <summary>A named choice: the value of an enum input or an enum setting typed in to try a module's rules.</summary>
public sealed record GuidedRuleText(string Name, string Value);

/// <summary>
/// Values typed in to try a module's rules. <paramref name="PreviousState"/> is what the last completed run left, by state
/// name, in the same form a saved scenario keeps it (<see cref="GuidedRulesCaseRequest.PreviousState"/>), so previous() and
/// hasPrevious() can be tried; left out, the run is the first of its day.
/// </summary>
public sealed record PreviewGuidedRulesRequest(int ExpectedRevision, IReadOnlyList<GuidedRuleValue> Values,
    IReadOnlyList<GuidedRuleValue>? Settings = null, IReadOnlyList<GuidedRuleText>? TextValues = null,
    IReadOnlyList<GuidedRuleText>? TextSettings = null, IReadOnlyDictionary<string, string>? PreviousState = null);

public sealed record GuidedRulesProposalResponse(string Setpoint, decimal RequestedValue, decimal SuggestedValue,
    string? Unit, bool Limited, string Reason,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? ReasonCode = null);

public sealed record GuidedRulesTraceResponse(string Kind, string Id, string Detail);

/// <summary>
/// <paramref name="Reason"/> and <paramref name="ReasonCode"/> are the engine's rendered reason for this outcome,
/// whether or not it carries a setpoint <paramref name="Proposal"/>: a report-only rule, a held group and an
/// audit failure all have one, same as a rule that proposes a setpoint (whose own copy on Proposal is identical).
/// <paramref name="State"/> is the state this run leaves for the next one, by state name, in the form a saved scenario's
/// ExpectedState asserts it; it includes the day each once-per rule last decided.
/// </summary>
public sealed record GuidedRulesPreviewResponse(int Revision, string OutcomeCode, string? RuleId, string? Title,
    GuidedRulesProposalResponse? Proposal, IReadOnlyList<GuidedRuleValue> Calculations,
    IReadOnlyList<GuidedRulesTraceResponse> Trace, string? Reason = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? ReasonCode = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyDictionary<string, string>? State = null);

/// <summary>
/// A saved scenario. PreviousState is what the last run left, by state name; ExpectedGroupStatus (proposed, held or NONE),
/// ExpectedGroup (the setpoints the group changes and their values) and ExpectedState (state the run leaves) are optional assertions.
/// </summary>
public sealed record GuidedRulesCaseRequest(string Name, IReadOnlyList<GuidedRuleValue> Values,
    IReadOnlyList<GuidedRuleValue>? Settings = null, string? ExpectedOutcome = null,
    IReadOnlyList<GuidedRuleText>? TextValues = null, IReadOnlyList<GuidedRuleText>? TextSettings = null,
    IReadOnlyDictionary<string, string>? PreviousState = null, string? ExpectedGroupStatus = null,
    IReadOnlyDictionary<string, decimal>? ExpectedGroup = null, IReadOnlyDictionary<string, string>? ExpectedState = null);

public sealed record SubmitGuidedRulesRequest(int ExpectedRevision, IReadOnlyList<GuidedRulesCaseRequest> Cases);

/// <summary>
/// An input of the module as its rules read it: the name an expression uses, its unit, its kind (number or enum),
/// whether a run needs it, and the values of an enum input.
/// </summary>
public sealed record GuidedRulesInputResponse(string Name, string? Unit,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Kind = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool? Required = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<string>? Values = null);

/// <summary>Rules text as typed, not yet saved, with the inputs the module declares now.</summary>
public sealed record ValidateGuidedRulesRequest(string RulesJson, IReadOnlyList<GuidedRulesInputResponse> Inputs);

/// <summary>A problem in rules text. Start and End are character offsets inside the expression at Path, when known.</summary>
public sealed record GuidedRulesDiagnosticResponse(string Code, string Severity, string Message, string Path, int? Start, int? End);

public sealed record GuidedRulesParameterSymbolResponse(string Name, string? Unit, decimal? Default, decimal? Minimum, decimal? Maximum,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Kind = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<string>? Values = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? DefaultValue = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool? Optional = null);

public sealed record GuidedRulesCalculationSymbolResponse(string Name, string? Unit, string Expression);

public sealed record GuidedRulesFunctionResponse(string Name, string Signature, string Summary, int MinimumArguments, int MaximumArguments);

public sealed record GuidedRulesOperatorResponse(string Symbol, string Summary);

/// <summary>The names, functions and operators an editor can offer and explain, taken from the same code that checks them.</summary>
public sealed record GuidedRulesCatalogueResponse(IReadOnlyList<GuidedRulesInputResponse> Inputs,
    IReadOnlyList<GuidedRulesParameterSymbolResponse> Parameters, IReadOnlyList<GuidedRulesCalculationSymbolResponse> Calculations,
    IReadOnlyList<GuidedRulesFunctionResponse> Functions, IReadOnlyList<GuidedRulesOperatorResponse> Operators);

public sealed record GuidedRulesDiagnosticsResponse(IReadOnlyList<GuidedRulesDiagnosticResponse> Diagnostics,
    GuidedRulesCatalogueResponse Catalogue);
