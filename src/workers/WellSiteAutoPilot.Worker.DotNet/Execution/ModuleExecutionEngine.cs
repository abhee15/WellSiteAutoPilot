using System.Text.Json.Serialization;
using WellSiteAutoPilot.Domain.Logic;
using WellSiteAutoPilot.Application.Logic;
using WellSiteAutoPilot.Failures;
using WellSiteAutoPilot.Messaging.Contracts.Execution;
using WellSiteAutoPilot.ModuleSdk;

namespace WellSiteAutoPilot.Worker.DotNet.Execution;

public sealed class ModuleExecutionEngine(
    IExecutionInputReader inputReader,
    ILogicModuleResolver moduleResolver,
    int maximumConcurrentInputReads = 8,
    DotNetModulePackageHost? packageHost = null)
{
    private readonly int _maximumConcurrentInputReads = maximumConcurrentInputReads is >= 1 and <= 64
        ? maximumConcurrentInputReads
        : throw new ArgumentOutOfRangeException(nameof(maximumConcurrentInputReads),
            "Concurrent input reads must be between 1 and 64.");

    public async Task<LogicModuleExecutionResult> ExecuteAsync(
        ExecutionRequestedV1 request,
        string correlationId,
        DateTimeOffset evaluationTimeUtc,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(correlationId);

        var logicModule = moduleResolver.Resolve(
            request.ModuleId,
            request.ModuleVersion);

        var engineeringValue = await inputReader.GetCurrentAsync(
            request.AssetExternalId,
            request.Quantity,
            cancellationToken);

        var context = new LogicModuleExecutionContext(
            request.ExecutionId,
            logicModule.Identity,
            correlationId,
            evaluationTimeUtc,
            "{}",
            [
                new LogicAssetContext(
                    "asset",
                    request.AssetId,
                    "{}")
            ],
            [
                new LogicInputValue(
                    request.Quantity,
                    request.AssetId,
                    engineeringValue.Quantity,
                    engineeringValue.Value ?? throw InputFailure("EXECUTION_INPUT_SHAPE_UNSUPPORTED"),
                    engineeringValue.Unit,
                    engineeringValue.TimestampUtc,
                    engineeringValue.Quality,
                    engineeringValue.Source)
            ]);

        var result = await logicModule.ExecuteAsync(
            context,
            cancellationToken);
        EnsureModuleSucceeded(result);
        return result;
    }

    public async Task<LogicModuleExecutionResult> ExecuteAsync(
        ExecutionRequestedV2 request, string correlationId, DateTimeOffset evaluationTimeUtc,
        CancellationToken cancellationToken = default) =>
        (await ExecuteObservedAsync(request, correlationId, evaluationTimeUtc, cancellationToken)).Result;

    public async Task<ObservedExecutionResult> ExecuteObservedAsync(
        ExecutionRequestedV2 request,
        string correlationId,
        DateTimeOffset evaluationTimeUtc,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(correlationId);

        if (request.Assets.Count == 0)
        {
            throw new InvalidOperationException(
                "Execution request must contain at least one Asset binding.");
        }

        var logicModule = moduleResolver.Resolve(
            request.ModuleId,
            request.ModuleVersion);

        return await ExecuteObservedCoreAsync(request, logicModule, DeclaredInputsOf(logicModule, null), correlationId,
            evaluationTimeUtc, cancellationToken);
    }

    public async Task<ObservedExecutionResult> ExecuteObservedAsync(ExecutionRequestedV3 request,
        string correlationId, DateTimeOffset evaluationTimeUtc, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(request.Execution);
        ArgumentNullException.ThrowIfNull(request.Package);
        ArgumentException.ThrowIfNullOrWhiteSpace(correlationId);
        if (request.Execution.Assets is null || request.Execution.Inputs is null || request.Execution.Assets.Count == 0)
            throw new WellSiteAutoPilotException("EXECUTION_REQUEST_INVALID", FailureKind.Validation,
                "The hosted execution requires a valid Asset/input snapshot.");
        if (packageHost is null)
            throw new WellSiteAutoPilotException("MODULE_PACKAGE_HOST_UNAVAILABLE", FailureKind.DependencyUnavailable,
                "The worker cannot host this package.");
        await using var loaded = await packageHost.LoadAsync(request.Execution.ModuleId, request.Execution.ModuleVersion,
            request.Package.Sha256, request.Package.ReviewedManifestJson, cancellationToken);
        if (loaded.StructuredModule is { } structured)
            return await ExecuteStructuredAsync(request, structured, correlationId, evaluationTimeUtc, cancellationToken);
        return await ExecuteObservedCoreAsync(request.Execution, loaded.Module, DeclaredInputsOf(loaded.Module, loaded.Manifest),
            correlationId, evaluationTimeUtc, cancellationToken);
    }

    private async Task<ObservedExecutionResult> ExecuteStructuredAsync(ExecutionRequestedV3 hosted,
        ILogicModuleV2 module, string correlationId, DateTimeOffset evaluationTimeUtc, CancellationToken cancellationToken)
    {
        var request = hosted.Execution;
        using var manifest = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(hosted.Package.ReviewedManifestJson));
        var definition = await WellSiteAutoPilot.Application.Logic.StructuredModuleOfflineHost.ReadDefinitionAsync(manifest, cancellationToken);
        var inputs = new List<StructuredInputValue>();
        var diagnostics = new ExecutionFailureDiagnostics();
        try
        {
            foreach (var binding in request.Inputs)
            {
                WellSiteAutoPilot.Integration.Contracts.Providers.EngineeringValue? measurement = null;
                try
                {
                    var declared = definition.Inputs.SingleOrDefault(i => i.Requirement.Id == binding.RequirementId);
                    if (declared is null || binding.RequiredCapability != declared.Requirement.RequiredCapability ||
                        binding.SchemaId != declared.SchemaId || binding.Quantity != declared.Requirement.Quantity ||
                        binding.Access != declared.Requirement.Access || binding.CanonicalUnit != declared.Requirement.CanonicalUnit ||
                        binding.MaximumAgeSeconds != declared.Requirement.MaximumAgeSeconds ||
                        binding.AllowUncertainQuality != declared.Requirement.AllowUncertainQuality)
                        throw InputFailure("EXECUTION_INPUT_CONTRACT_MISMATCH");
                    // The Server pinned a source only for a read the adapter's own rule serves (a scalar, or a structured read with
                    // its exact schema); the reading is then checked against the module's declared schema below.
                    var scalar = ScalarStructuredInput.IsScalar(binding);
                    var supported = scalar ? ScalarStructuredInput.IsServed(binding)
                        : binding.Source is not null &&
                          binding.RequiredCapability == WellSiteAutoPilot.Integration.Contracts.Providers.AdapterReadRules.StructuredCurrentCapability &&
                          binding.SchemaId is { Length: > 0 };
                    if (!supported) throw InputFailure("EXECUTION_INPUT_CAPABILITY_UNSUPPORTED");
                    measurement = await inputReader.GetCurrentAsync(request.ExecutionId, binding, cancellationToken);
                    if (!WellSiteAutoPilot.Integration.Contracts.Providers.MeasurementPayloadLimits.IsValid(measurement))
                        throw InputFailure("EXECUTION_INPUT_SHAPE_UNSUPPORTED");
                    if (scalar)
                        inputs.Add(await ScalarStructuredInput.BuildAsync(binding, declared, measurement, evaluationTimeUtc, cancellationToken));
                    else
                    {
                        if (measurement.StructuredValue is not { } value) throw InputFailure("EXECUTION_INPUT_SHAPE_UNSUPPORTED");
                        WellSiteAutoPilot.Application.Logic.LogicModuleInputValidation.ValidateObservation(
                            measurement.Quantity, null, measurement.TimestampUtc, measurement.Quality, declared.Requirement, evaluationTimeUtc);
                        await WellSiteAutoPilot.Application.Logic.StructuredValueValidation.ValidateAsync(
                            new(value.SchemaId, value.Data), declared.SchemaId, declared.Schema, cancellationToken);
                        inputs.Add(new(binding.RequirementId, binding.AssetId, measurement.Quantity,
                            new(value.SchemaId, value.Data), null, measurement.TimestampUtc, measurement.Quality, measurement.Source)
                        { RetrievedAtUtc = measurement.RetrievedAtUtc, TimestampKind = measurement.TimestampKind });
                    }
                    diagnostics.Record(binding, measurement, "ACCEPTED");
                }
                catch (Exception error)
                {
                    diagnostics.Record(binding, measurement, error);
                    throw;
                }
            }
            var context = new LogicModuleExecutionContextV2(request.ExecutionId, module.Identity, correlationId,
                evaluationTimeUtc, request.ParametersJson,
                request.Assets.Select(a => new LogicAssetContext(a.Role, a.AssetId, a.ParameterOverridesJson)).ToArray(), inputs);
            var result = await WellSiteAutoPilot.Application.Logic.StructuredModuleOfflineHost.ExecuteAsync(
                module, definition, context, cancellationToken);
            // Scalar callers keep their existing shape; structured evidence is never lowered into dummy numbers.
            return new(new LogicModuleExecutionResult(result.OutcomeCode, [], [], [], new Dictionary<string, string>()), [])
            { StructuredResult = result, StructuredInputs = inputs };
        }
        catch (Exception error)
        {
            diagnostics.Attach(error);
            throw;
        }
    }

    /// <summary>
    /// The inputs a module receives as declared (OptionalInputs): a rules module's, or those of a package whose manifest
    /// asks for the SDK contract that hands them over that way. Null when the module needs every input as a number.
    /// </summary>
    private static IReadOnlyCollection<LogicDataRequirement>? DeclaredInputsOf(ILogicModuleV1 module, LogicModuleManifest? manifest) =>
        module is WellSiteAutoPilot.Application.Logic.Rules.DeclarativeRulesModule rules ? rules.Inputs
        : manifest is not null && OptionalInputs.ReceivesDeclaredInputs(manifest) ? manifest.DataRequirements
        : null;

    private async Task<ObservedExecutionResult> ExecuteObservedCoreAsync(ExecutionRequestedV2 request,
        ILogicModuleV1 logicModule, IReadOnlyCollection<LogicDataRequirement>? declaredInputs, string correlationId,
        DateTimeOffset evaluationTimeUtc, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(correlationId);
        if (request.Assets.Count == 0) throw new InvalidOperationException("Execution request must contain at least one Asset binding.");

        if (logicModule is DeclarativeThresholdModule declarative)
        {
            LogicDataRequirement[] requirements = declarative.Subtrahend is { } second
                ? [declarative.Input, second] : [declarative.Input];
            if (request.Assets.Count != 1 || request.Inputs.Count != requirements.Length)
                throw InputFailure("EXECUTION_INPUT_CONTRACT_MISMATCH");
            var asset = request.Assets.Single();
            foreach (var input in requirements)
            {
                if (!string.Equals(asset.Role, input.AssetRole, StringComparison.OrdinalIgnoreCase) ||
                    request.Inputs.Count(binding => binding.AssetId == asset.AssetId &&
                        string.Equals(binding.RequirementId, input.Id, StringComparison.OrdinalIgnoreCase) &&
                        binding.Quantity == input.Quantity && binding.Access == input.Access &&
                        binding.CanonicalUnit == input.CanonicalUnit && binding.MaximumAgeSeconds == input.MaximumAgeSeconds &&
                        binding.AllowUncertainQuality == input.AllowUncertainQuality &&
                        binding.RequiredCapability is null && binding.SchemaId is null) != 1)
                    throw InputFailure("EXECUTION_INPUT_CONTRACT_MISMATCH");
            }
        }

        var diagnostics = new ExecutionFailureDiagnostics();
        // A missing value of an optional input leaves it out of the run; any other failure still stops it. Only a module
        // that receives its inputs as declared honours optional inputs, by the same rule assignment and live preview apply
        // (OptionalInputs).
        var declared = declaredInputs is not null;
        var optional = declaredInputs?.Where(input => OptionalInputs.MayBeAbsent(input, optionalHonoured: true))
            .Select(input => input.Id).ToHashSet(StringComparer.OrdinalIgnoreCase) ?? [];
        using var readLimiter = new SemaphoreSlim(_maximumConcurrentInputReads);
        var inputTasks = request.Inputs
            .Select(async binding =>
            {
                await readLimiter.WaitAsync(cancellationToken);
                WellSiteAutoPilot.Integration.Contracts.Providers.EngineeringValue? measurement = null;
                try
                {
                    var input = await ReadInputAsync(request.ExecutionId, binding, evaluationTimeUtc,
                        value => measurement = value, declared, cancellationToken);
                    diagnostics.Record(binding, measurement, "ACCEPTED");
                    return (Input: (LogicInputValue?)input, History: measurement?.History is { } window
                        ? new InputHistoryObservation(binding.RequirementId, binding.AssetId, window) : null);
                }
                catch (WellSiteAutoPilotException error) when (optional.Contains(binding.RequirementId) &&
                    error.Kind == FailureKind.NotFound)
                {
                    diagnostics.Record(binding, measurement, error);
                    return (Input: null, History: null);
                }
                catch (WellSiteAutoPilotException error) when (declared && binding.Access == "History" &&
                    error.Code == "EXECUTION_INPUT_HISTORY_EMPTY")
                {
                    // The module holds the run with a named outcome rather than fail it (rules see the window as empty).
                    diagnostics.Record(binding, measurement, error.Code);
                    return (Input: null, History: null);
                }
                catch (Exception error)
                {
                    diagnostics.Record(binding, measurement, error);
                    throw;
                }
                finally
                {
                    readLimiter.Release();
                }
            })
            .ToArray();

        try
        {
            var observed = await Task.WhenAll(inputTasks);
            var inputs = observed.Select(item => item.Input).OfType<LogicInputValue>().ToArray();
            var history = observed.Select(item => item.History).OfType<InputHistoryObservation>().ToArray();

            var context = new LogicModuleExecutionContext(
                request.ExecutionId,
                logicModule.Identity,
                correlationId,
                evaluationTimeUtc,
                request.ParametersJson,
                request.Assets
                    .Select(asset => new LogicAssetContext(
                        asset.Role,
                        asset.AssetId,
                        asset.ParameterOverridesJson))
                    .ToArray(),
                inputs,
                request.PreviousState);

            var result = await logicModule.ExecuteAsync(context, cancellationToken);
            EnsureModuleSucceeded(result);
            return new ObservedExecutionResult(result, inputs) { InputHistory = history.Length == 0 ? null : history };
        }
        catch (Exception error)
        {
            diagnostics.Attach(error);
            throw;
        }
    }

    private async Task<LogicInputValue> ReadInputAsync(
        Guid executionId,
        ExecutionInputBindingV2 binding,
        DateTimeOffset evaluationTimeUtc,
        Action<WellSiteAutoPilot.Integration.Contracts.Providers.EngineeringValue> observe,
        bool allowText,
        CancellationToken cancellationToken)
    {
        if (binding.Access is not ("Current" or "History"))
        {
            throw InputFailure("EXECUTION_INPUT_ACCESS_UNSUPPORTED");
        }

        var value = await inputReader.GetCurrentAsync(executionId, binding, cancellationToken);
        observe(value);
        if (value.TimestampKind == "UnverifiedScan") throw InputFailure("EXECUTION_INPUT_TIMESTAMP_UNVERIFIED");
        // Only a module that receives its inputs as declared reads enum text; every other module still needs a number.
        var number = allowText && value.Text is not null ? 0m : value.Value ?? throw InputFailure("EXECUTION_INPUT_SHAPE_UNSUPPORTED");
        var input = new LogicInputValue(binding.RequirementId, binding.AssetId, value.Quantity, number,
            value.Unit, value.TimestampUtc, value.Quality, value.Source, allowText ? value.Text : null);
        WellSiteAutoPilot.Application.Logic.LogicModuleInputValidation.Validate(input,
            new WellSiteAutoPilot.Domain.Logic.LogicDataRequirement(binding.RequirementId, "", binding.Quantity, binding.Access,
                binding.CanonicalUnit, binding.MaximumAgeSeconds, binding.AllowUncertainQuality), evaluationTimeUtc);
        return input;
    }
    private static void EnsureModuleSucceeded(LogicModuleExecutionResult? result)
    {
        if (result is null)
        {
            throw new WellSiteAutoPilotException("MODULE_RESULT_INVALID", FailureKind.Validation,
                "The Logic Module returned an invalid result.");
        }

        if (result.FailureCode is not { } code) return;

        if (code.Length is < 1 or > 128 || !char.IsAsciiLetterUpper(code[0]) ||
            code.Any(character => !char.IsAsciiLetterUpper(character) &&
                !char.IsAsciiDigit(character) && character != '_'))
        {
            throw new WellSiteAutoPilotException("MODULE_RESULT_INVALID", FailureKind.Validation,
                "The Logic Module returned an invalid failure code.");
        }

        // Both consumers already publish ExecutionFailed when the engine throws.
        // No algorithm result, recommendation, intent or state update escapes.
        throw new WellSiteAutoPilotException(code, FailureKind.Validation,
            "The Logic Module could not complete its evaluation.");
    }

    private static WellSiteAutoPilotException InputFailure(string code) =>
        new(code, FailureKind.Validation, "Execution input did not satisfy its declared requirements.");

}

/// <summary>
/// V2 structured execution evidence. Trace is optional, module-reported and already validated by the
/// structured offline host. Its absence preserves the exact legacy structured-output JSON shape.
/// </summary>
internal sealed record StructuredObservedExecutionOutputV2(
    string OutcomeCode,
    IReadOnlyCollection<StructuredResultValue> EngineeringResults,
    IReadOnlyCollection<RecommendationIntentDraft> Recommendations,
    IReadOnlyCollection<ControlIntentDraft> ControlIntents,
    IReadOnlyDictionary<string, string> StateUpdates,
    IReadOnlyCollection<StructuredInputValue>? InputObservations,
    int ValueContractVersion,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    StructuredCalculationTraceV1? CalculationTrace);

/// <summary>The history window a reduced input rests on, kept beside the input so a run shows how much data its value was built from.</summary>
public sealed record InputHistoryObservation(string RequirementId, Guid AssetId,
    WellSiteAutoPilot.Integration.Contracts.Providers.HistoryProvenance Window);

internal sealed record ObservedExecutionOutputV1(
    string OutcomeCode,
    IReadOnlyCollection<EngineeringResultValue> EngineeringResults,
    IReadOnlyCollection<RecommendationIntentDraft> Recommendations,
    IReadOnlyCollection<ControlIntentDraft> ControlIntents,
    IReadOnlyDictionary<string, string> StateUpdates,
    IReadOnlyCollection<LogicInputValue> InputObservations,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    IReadOnlyCollection<InputHistoryObservation>? InputHistory,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    IReadOnlyCollection<AlarmIntentDraft>? AlarmIntents = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    IReadOnlyCollection<ActionGroupDraft>? ActionGroups = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    IReadOnlyCollection<DecisionOutcomeDraft>? Decisions = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    RuleOutcomeDraft? Rule = null);

public sealed record ObservedExecutionResult(LogicModuleExecutionResult Result,
    IReadOnlyCollection<LogicInputValue> InputObservations)
{
    public LogicModuleExecutionResultV2? StructuredResult { get; init; }
    public IReadOnlyCollection<StructuredInputValue>? StructuredInputs { get; init; }
    public IReadOnlyCollection<InputHistoryObservation>? InputHistory { get; init; }

    public string SerializeOutput()
    {
        var options = new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web);
        var json = StructuredResult is { } structured
            ? System.Text.Json.JsonSerializer.Serialize(new StructuredObservedExecutionOutputV2(
                structured.OutcomeCode, structured.EngineeringResults, structured.Recommendations,
                structured.ControlIntents, structured.StateUpdates, StructuredInputs, 2, structured.CalculationTrace), options)
            : System.Text.Json.JsonSerializer.Serialize(new ObservedExecutionOutputV1(
                Result.OutcomeCode, Result.EngineeringResults, Result.Recommendations,
                Result.ControlIntents, Result.StateUpdates, InputObservations, InputHistory, Result.AlarmIntents, Result.ActionGroups,
                Result.Decisions, Result.Rule), options);
        if (System.Text.Encoding.UTF8.GetByteCount(json) > WellSiteAutoPilot.Integration.Contracts.Providers.MeasurementPayloadLimits.MaximumResultBytes)
            throw new WellSiteAutoPilotException("MODULE_ENVELOPE_TOO_LARGE", FailureKind.Validation, "Execution evidence exceeds the supported limit.");
        return json;
    }
}
