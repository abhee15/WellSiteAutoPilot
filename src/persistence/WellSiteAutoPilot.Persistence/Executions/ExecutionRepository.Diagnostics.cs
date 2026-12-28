using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using WellSiteAutoPilot.Application.Executions;
using WellSiteAutoPilot.Application.Logic;
using WellSiteAutoPilot.Domain.Executions;
using WellSiteAutoPilot.Failures;
using WellSiteAutoPilot.Messaging.Contracts.Execution;

namespace WellSiteAutoPilot.Persistence.Executions;

public sealed partial class ExecutionRepository
{
    public async Task<ExecutionResultDisposition> ApplyFailedWithDiagnosticsAsync(Guid messageId, string consumer,
        Guid executionId, DateTimeOffset startedAtUtc, DateTimeOffset failedAtUtc, string failureCode,
        string? diagnosticsJson, CancellationToken cancellationToken = default)
    {
        string? output = null;
        if (diagnosticsJson is { Length: > 0 and <= 32768 })
        {
            try
            {
                var items = JsonSerializer.Deserialize<ExecutionInputDiagnosticV1[]>(diagnosticsJson, SerializerOptions);
                var execution = await dbContext.Executions.AsNoTracking().SingleOrDefaultAsync(e => e.Id == executionId, cancellationToken);
                var snapshot = execution?.RequestPayloadJson is { } json ? execution.RequestContractVersion == 3
                    ? JsonSerializer.Deserialize<ExecutionRequestedV3>(json, SerializerOptions)?.Execution
                    : execution.RequestContractVersion == 2 ? JsonSerializer.Deserialize<ExecutionRequestedV2>(json, SerializerOptions) : null : null;
                if (items is { Length: <= 64 } && snapshot?.Inputs is { } inputs)
                {
                    var safe = items.Where(item => item is not null && item.RequirementId is { Length: > 0 and <= 128 } &&
                        item.Quantity is { Length: > 0 and <= 256 } && ValidCode(item.OutcomeCode) &&
                        item.Quality is "Good" or "Uncertain" or "Bad" or "Unknown" &&
                        item.TimestampKind is null or "UnverifiedScan" or "ControllerScan" or "CardCapture")
                        .Select(item => (Item: item, Input: inputs.FirstOrDefault(input => input.RequirementId == item.RequirementId &&
                            input.AssetId == item.AssetId && input.Quantity == item.Quantity && input.Source?.ConnectionId == item.ConnectionId)))
                        .Where(match => match.Input is not null)
                        // The provider's own words are kept only as normalized text (ADR-014), and so is the unit it reported;
                        // anything else loses the message or the unit, never the row. The declared unit comes from the run's
                        // own snapshot, never from the worker, and only beside a unit mismatch (gap 62).
                        .Select(match => match.Item with
                        {
                            Unit = LogicModuleInputValidation.UnitLabel(match.Item.Unit) == match.Item.Unit ? match.Item.Unit : null,
                            ProviderMessage = ProviderMessages.IsNormalized(match.Item.ProviderMessage) ? match.Item.ProviderMessage : null,
                            DeclaredUnit = match.Item.OutcomeCode == "EXECUTION_INPUT_UNIT_MISMATCH"
                                ? LogicModuleInputValidation.UnitLabel(match.Input!.CanonicalUnit) : null
                        })
                        .DistinctBy(item => (item.RequirementId, item.AssetId))
                        .OrderBy(item => item.AssetId).ThenBy(item => item.RequirementId, StringComparer.Ordinal).ToArray();
                    if (safe.Length > 0) output = JsonSerializer.Serialize(new { InputDiagnostics = safe }, SerializerOptions);
                }
            }
            catch (JsonException) { /* Invalid diagnostics never prevent terminal failure persistence. */ }
        }
        return await ApplyResultAsync(messageId, consumer, executionId, ExecutionStatus.Failed,
            startedAtUtc, failedAtUtc, null, failureCode, output, cancellationToken);
    }
    private static bool ValidCode(string? code) => code is { Length: > 0 and <= 128 } && char.IsAsciiLetterUpper(code[0]) &&
        code.All(character => char.IsAsciiLetterUpper(character) || char.IsAsciiDigit(character) || character == '_');
}
