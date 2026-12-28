using WellSiteAutoPilot.Application.Logic;
using WellSiteAutoPilot.Failures;
using WellSiteAutoPilot.Integration.Contracts.Providers;
using WellSiteAutoPilot.Messaging.Contracts.Execution;

namespace WellSiteAutoPilot.Worker.DotNet.Execution;

internal sealed class ExecutionFailureDiagnostics
{
    private const string Key = "WSA.ExecutionInputDiagnostics.V1";

    /// <summary>
    /// Characters of provider messages one failed run may carry in all. The stored diagnostics are capped at 32 KiB and
    /// dropped whole above it, so the provider's words must never crowd out the evidence; past this budget a row keeps its
    /// code and loses only the message.
    /// </summary>
    internal const int ProviderMessageBudget = 4096;

    private readonly object _gate = new();
    private readonly List<ExecutionInputDiagnosticV1> _items = [];
    private int _providerMessageCharacters;

    public void Record(ExecutionInputBindingV2 input, EngineeringValue? value, string outcome) =>
        Record(input, value, outcome, null);

    /// <summary>Records a refused read with its safe code and, when the provider gave one, its own message (ADR-014).</summary>
    public void Record(ExecutionInputBindingV2 input, EngineeringValue? value, Exception error) =>
        Record(input, value, FailureCode(error), (error as WellSiteAutoPilotException)?.ProviderMessage);

    private void Record(ExecutionInputBindingV2 input, EngineeringValue? value, string outcome, string? providerMessage)
    {
        lock (_gate)
        {
            if (_items.Count >= 64) return;
            var message = ProviderMessages.Normalize(providerMessage);
            // Measured as JSON escapes it, which is what counts against the stored cap.
            var cost = message is null ? 0 : System.Text.Json.JsonSerializer.Serialize(message).Length;
            if (_providerMessageCharacters + cost > ProviderMessageBudget) message = null;
            else _providerMessageCharacters += cost;
            _items.Add(new(input.RequirementId, input.AssetId, input.Source?.ConnectionId, input.Quantity,
                // The unit the provider reported, so a unit mismatch shows what the reading came in (gap 62).
                LogicModuleInputValidation.UnitLabel(value?.Unit),
                value?.Value, value?.TimestampUtc.ToUniversalTime(), value?.RetrievedAtUtc?.ToUniversalTime(),
                value?.TimestampKind is "UnverifiedScan" or "ControllerScan" or "CardCapture" ? value.TimestampKind : null,
                value?.Quality is "Good" or "Uncertain" or "Bad" ? value.Quality : "Unknown", outcome, message));
        }
    }
    public void Attach(Exception error)
    {
        lock (_gate) error.Data[Key] = _items.ToArray();
    }
    public static IReadOnlyCollection<ExecutionInputDiagnosticV1>? Read(Exception error) =>
        error.Data[Key] as ExecutionInputDiagnosticV1[];
    public static string FailureCode(Exception error) => FailureClassifier.Classify(error).Code;
}
