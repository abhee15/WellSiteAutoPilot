using System.Text.Json;
using WellSiteAutoPilot.Application.Logic;
using WellSiteAutoPilot.Failures;
using WellSiteAutoPilot.Integration.Contracts.Providers;
using WellSiteAutoPilot.Messaging.Contracts.Execution;
using WellSiteAutoPilot.ModuleSdk;

namespace WellSiteAutoPilot.Worker.DotNet.Execution;

/// <summary>
/// Turns one scalar current reading into the typed input a V2 module declared. The adapter decides which quantities it
/// can serve; the declared requirement and schema decide whether this reading is acceptable to the module.
/// </summary>
public static class ScalarStructuredInput
{
    public static bool IsScalar(ExecutionInputBindingV2 binding) =>
        AdapterReadRules.IsScalarCapability(binding.RequiredCapability);

    /// <summary>
    /// True when the Server pinned a source for this scalar declaration. The Server pins one only after the adapter's own read rule
    /// (from the Gateway's descriptor) serves the exact quantity, capability and schema, and the Gateway checks the read again; the
    /// worker holds no list of adapters, so a newly installed provider runs without a worker change.
    /// </summary>
    public static bool IsServed(ExecutionInputBindingV2 binding) =>
        binding.Source is not null && IsScalar(binding) && binding.Quantity is { Length: > 0 };

    public static async Task<StructuredInputValue> BuildAsync(ExecutionInputBindingV2 binding, StructuredInputDefinition declared,
        EngineeringValue measurement, DateTimeOffset evaluationTimeUtc, CancellationToken cancellationToken)
    {
        if (measurement.StructuredValue is not null || measurement.Value is not { } number)
            throw Failure("EXECUTION_INPUT_SHAPE_UNSUPPORTED");
        LogicModuleInputValidation.ValidateObservation(measurement.Quantity, measurement.Unit, measurement.TimestampUtc,
            measurement.Quality, declared.Requirement, evaluationTimeUtc);
        var data = JsonSerializer.SerializeToElement(number);
        await StructuredValueValidation.ValidateAsync(new(declared.SchemaId, data), declared.SchemaId, declared.Schema, cancellationToken);
        return new(binding.RequirementId, binding.AssetId, measurement.Quantity, new(declared.SchemaId, data),
            measurement.Unit, measurement.TimestampUtc, measurement.Quality, measurement.Source)
        { RetrievedAtUtc = measurement.RetrievedAtUtc, TimestampKind = measurement.TimestampKind };
    }

    private static WellSiteAutoPilotException Failure(string code) =>
        new(code, FailureKind.Validation, "Execution input did not satisfy its declared requirements.");
}
