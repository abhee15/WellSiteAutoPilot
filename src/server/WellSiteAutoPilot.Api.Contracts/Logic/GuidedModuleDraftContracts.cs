using System.Text.Json.Serialization;

namespace WellSiteAutoPilot.Api.Contracts.Logic;

/// <summary>A draft's typed contract and, once written, its rules and saved scenarios. Only a draft with rules can be tried or submitted.</summary>
public sealed record SaveGuidedModuleDraftRequest(string ManifestJson, int? ExpectedRevision,
    IReadOnlyList<GuidedSourceHintRequest>? SourceHints = null, string? RulesJson = null, string? ScenariosJson = null);

/// <summary>Where an author wants an input read from: a preference unless Required. Parameters is a JSON object as text.</summary>
public sealed record GuidedSourceHintRequest(string InputId, string ExternalSource);

/// <summary>
/// A draft. A rules draft carries its rules and scenarios; a code draft, written offline and imported, carries
/// <see cref="CodeRuntime"/> (DotNet or Python) and, when one draft is read, its source in <see cref="CodeFiles"/>.
/// </summary>
public sealed record GuidedModuleDraftResponse(Guid Id, int Revision, string ManifestJson,
    IReadOnlyList<GuidedSourceHintRequest>? SourceHints = null,
    string? RulesJson = null, string? ScenariosJson = null, DateTimeOffset? UpdatedAtUtc = null, bool Submitted = false,
    GuidedModuleReviewSummaryResponse? LatestReview = null, string? CodeRuntime = null,
    IReadOnlyList<GuidedModuleCodeFileResponse>? CodeFiles = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] GuidedModuleOriginResponse? Origin = null);

/// <summary>
/// What a module was made from (Kind <c>Sample</c>: the sample's id and title; Kind <c>Module</c>: the copied module's id, name
/// and version), shown beside it as its history. It is never the module's identity, which stays its own opaque module id.
/// </summary>
public sealed record GuidedModuleOriginResponse(string Kind, string SourceId, string SourceTitle,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? SourceVersion = null);

/// <summary>One source file of a code draft, by its path inside the project's code folder.</summary>
public sealed record GuidedModuleCodeFileResponse(string Path, string Text);

public sealed record SubmitGuidedCodeRequest(int ExpectedRevision);

public sealed record GuidedModuleReviewSummaryResponse(int Revision, string Status, DateTimeOffset SubmittedAtUtc,
    DateTimeOffset? DecidedAtUtc = null, string? DecisionBy = null, string? Reason = null);

public sealed record GuidedProviderResponse(string AdapterKey, string DisplayName, bool CurrentValuesOnly,
    IReadOnlyList<GuidedExternalSourceResponse> ExternalSources);

public sealed record GuidedExternalSourceResponse(string Key, string DisplayName);

/// <summary>
/// A catalogue entry for a working example module. Starting one makes a new draft from it. <paramref name="Setpoints"/> are
/// the controller setpoints it reads, where the controller it was written for keeps them; the author confirms or changes
/// each when starting it.
/// </summary>
public sealed record GuidedModuleSampleResponse(string Id, string Title, string Summary, string AdapterKey, string Category,
    IReadOnlyList<string> Tags, IReadOnlyList<string> Showcases, IReadOnlyList<string> Limitations,
    IReadOnlyList<GuidedSampleSetpointResponse> Setpoints);

/// <summary>One setpoint a sample reads: its input, the name its rules use, and the group, ordinal, element and unit it suggests.</summary>
public sealed record GuidedSampleSetpointResponse(string InputId, string Name, string Group, int? Ordinal, string ElementId, string Unit);

/// <summary>Starts a sample. <paramref name="Setpoints"/> say where the author's controller keeps the sample's setpoints.</summary>
public sealed record StartGuidedModuleSampleRequest(IReadOnlyList<GuidedSampleSetpointRequest>? Setpoints);

/// <summary>Where one of the sample's setpoints is kept: a "Group:Element" or "Group#Ordinal:Element" setpoint and its unit.</summary>
public sealed record GuidedSampleSetpointRequest(string InputId, string Group, int? Ordinal, string ElementId, string Unit);

public sealed record GuidedModuleReviewItemResponse(Guid DraftId, int Revision, string DisplayName, DateTimeOffset SubmittedAtUtc);

/// <summary>
/// A submitted revision for review: the reviewed manifest, and either the rules with the author's scenario results as
/// stored, or, for a code draft, the source the package was built from.
/// </summary>
public sealed record GuidedModuleReviewResponse(Guid DraftId, int Revision, string PackageSha256, DateTimeOffset SubmittedAtUtc,
    string ReviewedManifestJson, string? RulesJson, string RulesEvidenceJson, string Status = "InReview",
    DateTimeOffset? DecidedAtUtc = null, string? DecisionBy = null, string? Reason = null,
    IReadOnlyList<GuidedModuleCodeFileResponse>? CodeFiles = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] GuidedModuleOriginResponse? Origin = null);

public sealed record ApproveGuidedModuleSubmissionRequest(string PackageSha256, string Reason);

public sealed record RequestGuidedModuleChangesRequest(string Reason);

public sealed record GuidedModuleSubmissionResponse(Guid DraftId, int Revision, string PackageSha256, DateTimeOffset SubmittedAtUtc);

public sealed record GuidedLivePreviewRequest(int ExpectedRevision, Guid AssetId);

public sealed record GuidedAssetCompatibilityResponse(IReadOnlyList<GuidedInputCompatibilityResponse> Inputs);

/// <summary><paramref name="ProviderMessage"/> is what the provider said when it refused the read (ADR-014), shown beside the code.</summary>
public sealed record GuidedInputCompatibilityResponse(string InputId, string Quantity, string Status, string? ReasonCode,
    long? AgeSeconds = null, int? MaximumAgeSeconds = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? ProviderMessage = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] GuidedUnitMismatchResponse? Units = null);

/// <summary>
/// The unit a provider reported for an input and the unit its module declares, sent when the reading was refused only for its
/// unit (<c>EXECUTION_INPUT_UNIT_MISMATCH</c>), so the author sees which declaration to change.
/// </summary>
public sealed record GuidedUnitMismatchResponse(string Reported, string Declared);

/// <summary>
/// <paramref name="FailureInputId"/> names the input whose reading stopped the preview, and <paramref name="FailureProviderMessage"/>
/// carries what its provider said when it refused the read (ADR-014); both are absent when nothing stopped it.
/// <paramref name="FailureUnits"/> names the reported and declared units when that input was refused only for its unit.
/// </summary>
public sealed record GuidedRulesLivePreviewResponse(int Revision, string? FailureCode, GuidedRulesPreviewResponse? Result,
    IReadOnlyList<GuidedLiveReadingResponse> Readings,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? FailureInputId = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? FailureProviderMessage = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] GuidedUnitMismatchResponse? FailureUnits = null);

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

/// <summary>A yes or no calculation and what a run worked it out to be.</summary>
public sealed record GuidedRuleCondition(string Name, bool Value);

/// <summary>A named choice: the value of an enum input or an enum setting typed in to try a module's rules.</summary>
public sealed record GuidedRuleText(string Name, string Value);

/// <summary>
/// Values typed in to try a module's rules. <paramref name="PreviousState"/> is what the last completed run left, by state
/// name, in the same form a saved scenario keeps it (<see cref="GuidedRulesCaseRequest.PreviousState"/>), so previous() and
/// hasPrevious() can be tried; left out, the run is the first of its day.
/// </summary>
/// <summary>
/// Runs the draft's rules on typed values. With <paramref name="Unsaved"/> the run uses the author's unsaved changes on top
/// of <paramref name="ExpectedRevision"/>, checked as Save checks them; nothing is saved.
/// </summary>
public sealed record PreviewGuidedRulesRequest(int ExpectedRevision, IReadOnlyList<GuidedRuleValue> Values,
    IReadOnlyList<GuidedRuleValue>? Settings = null, IReadOnlyList<GuidedRuleText>? TextValues = null,
    IReadOnlyList<GuidedRuleText>? TextSettings = null, IReadOnlyDictionary<string, string>? PreviousState = null,
    GuidedUnsavedDefinitionRequest? Unsaved = null);

/// <summary>
/// The module definition as the author has it on screen and Save would send it (manifest, source hints and rules), so a
/// try can run changes that are not saved yet. The test scenarios are not part of it; they travel with each request.
/// </summary>
public sealed record GuidedUnsavedDefinitionRequest(string ManifestJson,
    IReadOnlyList<GuidedSourceHintRequest>? SourceHints = null, string? RulesJson = null);

public sealed record GuidedRulesProposalResponse(string Setpoint, decimal RequestedValue, decimal SuggestedValue,
    string? Unit, bool Limited, string Reason,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? ReasonCode = null);

public sealed record GuidedRulesTraceResponse(string Kind, string Id, string Detail);

/// <summary>
/// <paramref name="Reason"/> and <paramref name="ReasonCode"/> are the engine's rendered reason for this outcome,
/// whether or not it carries a setpoint <paramref name="Proposal"/>: a report-only rule, a held group and an
/// audit failure all have one, same as a rule that proposes a setpoint (whose own copy on Proposal is identical).
/// <paramref name="State"/> is the state this run leaves for the next one, by state name, in the form a saved scenario's
/// ExpectedState asserts it; it includes the day each once-per rule last decided. <paramref name="Alarms"/> are the alarm
/// intents of the run (set or clear), in the form a saved scenario's ExpectedAlarms asserts them. <paramref name="Decisions"/>
/// is what each decision did, in a module that makes several (its outcome is then DECISIONS_EVALUATED, or the audit or
/// history code that stopped the run before any decision). <paramref name="Conditions"/> are the yes or no calculations the
/// run worked out, in the form a saved scenario's ExpectedConditions asserts them; <paramref name="Calculations"/> are the numbers.
/// </summary>
public sealed record GuidedRulesPreviewResponse(int Revision, string OutcomeCode, string? RuleId, string? Title,
    GuidedRulesProposalResponse? Proposal, IReadOnlyList<GuidedRuleValue> Calculations,
    IReadOnlyList<GuidedRulesTraceResponse> Trace, string? Reason = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? ReasonCode = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyDictionary<string, string>? State = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<GuidedRulesAlarmResponse>? Alarms = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<GuidedRulesDecisionResponse>? Decisions = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<GuidedRuleCondition>? Conditions = null);

/// <summary>
/// One decision of a run: its outcome (NO_RULE_MATCHED when none of its rules decided), the rule that decided, the setpoint
/// it proposes, its reason, and the status of its action group (proposed or held) when it has one.
/// </summary>
public sealed record GuidedRulesDecisionResponse(string DecisionId, string OutcomeCode, string? RuleId, string? Title,
    GuidedRulesProposalResponse? Proposal, string? Reason = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? ReasonCode = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? GroupStatus = null);

/// <summary>An alarm a run asks for: its id and set or clear. Nothing is written to the alarm system.</summary>
public sealed record GuidedRulesAlarmResponse(string Id, string Action);

/// <summary>
/// A saved scenario. PreviousState is what the last run left, by state name; ExpectedGroupStatus (proposed, held or NONE),
/// ExpectedGroup (the setpoints the group changes and their values), ExpectedState (state the run leaves),
/// ExpectedCalculations (calculated values by calculation id), ExpectedConditions (true or false by yes or no calculation id),
/// ExpectedReasonCode (NONE for none) and ExpectedAlarms (by alarm id: set, clear, or none for no intent) are optional assertions. ExpectedDecisions, in a module that makes several
/// decisions, says what each one should do, by decision id.
/// </summary>
public sealed record GuidedRulesCaseRequest(string Name, IReadOnlyList<GuidedRuleValue> Values,
    IReadOnlyList<GuidedRuleValue>? Settings = null, string? ExpectedOutcome = null,
    IReadOnlyList<GuidedRuleText>? TextValues = null, IReadOnlyList<GuidedRuleText>? TextSettings = null,
    IReadOnlyDictionary<string, string>? PreviousState = null, string? ExpectedGroupStatus = null,
    IReadOnlyDictionary<string, decimal>? ExpectedGroup = null, IReadOnlyDictionary<string, string>? ExpectedState = null,
    IReadOnlyDictionary<string, decimal>? ExpectedCalculations = null, string? ExpectedReasonCode = null,
    IReadOnlyDictionary<string, string>? ExpectedAlarms = null,
    IReadOnlyDictionary<string, GuidedRulesDecisionExpectation>? ExpectedDecisions = null,
    IReadOnlyDictionary<string, bool>? ExpectedConditions = null);

/// <summary>What a scenario expects of one decision: its outcome and reason code (NONE for none) and group status (proposed, held or NONE).</summary>
public sealed record GuidedRulesDecisionExpectation(string? Outcome = null, string? ReasonCode = null, string? GroupStatus = null);

public sealed record SubmitGuidedRulesRequest(int ExpectedRevision, IReadOnlyList<GuidedRulesCaseRequest> Cases);

/// <summary>The author's scenarios, saved or not, to run against the draft's saved rules without submitting.</summary>
public sealed record CheckGuidedRulesCasesRequest(int ExpectedRevision, IReadOnlyList<GuidedRulesCaseRequest> Cases,
    GuidedUnsavedDefinitionRequest? Unsaved = null);

/// <summary>
/// How one scenario ran: Passed, or the first expectation that failed (<paramref name="FailureCode"/> and
/// <paramref name="Failure"/>). <paramref name="Result"/> is the run, absent when its values could not be run.
/// </summary>
public sealed record GuidedRulesCaseCheckResponse(string Name, bool Passed, string? FailureCode, string? Failure,
    GuidedRulesPreviewResponse? Result);

public sealed record GuidedRulesCasesCheckResponse(int Revision, IReadOnlyList<GuidedRulesCaseCheckResponse> Cases);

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

/// <summary>A calculation as an editor offers it: its unit, its formula and its kind (number, or bool for yes or no).</summary>
public sealed record GuidedRulesCalculationSymbolResponse(string Name, string? Unit, string Expression, string Kind);

public sealed record GuidedRulesFunctionResponse(string Name, string Signature, string Summary, int MinimumArguments, int MaximumArguments);

public sealed record GuidedRulesOperatorResponse(string Symbol, string Summary);

/// <summary>The names, functions and operators an editor can offer and explain, taken from the same code that checks them.</summary>
public sealed record GuidedRulesCatalogueResponse(IReadOnlyList<GuidedRulesInputResponse> Inputs,
    IReadOnlyList<GuidedRulesParameterSymbolResponse> Parameters, IReadOnlyList<GuidedRulesCalculationSymbolResponse> Calculations,
    IReadOnlyList<GuidedRulesFunctionResponse> Functions, IReadOnlyList<GuidedRulesOperatorResponse> Operators);

public sealed record GuidedRulesDiagnosticsResponse(IReadOnlyList<GuidedRulesDiagnosticResponse> Diagnostics,
    GuidedRulesCatalogueResponse Catalogue);
