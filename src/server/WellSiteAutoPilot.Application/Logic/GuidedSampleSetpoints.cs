using System.Text.Json;
using WellSiteAutoPilot.Domain.Logic;
using WellSiteAutoPilot.Failures;
using WellSiteAutoPilot.Integration.Contracts.Providers;

namespace WellSiteAutoPilot.Application.Logic;

/// <summary>Where the author says one of a sample's setpoints is kept on their controller: group, optional ordinal, element and unit.</summary>
public sealed record GuidedSampleSetpointChoice(string InputId, string Group, int? Ordinal, string ElementId, string Unit);

/// <summary>
/// A sample is written for one controller, and the data group and element that hold a setpoint differ from one controller
/// (and one provider) to the next: a WellPilot RPOC keeps its speeds in SetPoints, a WFordKS in GLCtlParms. So the setpoints a
/// sample reads are suggestions the author confirms or changes when starting it, through the same typed
/// <see cref="SetpointQuantity"/> declaration every setpoint input uses. Nothing here is provider-specific: any sample of any
/// adapter that reads a setpoint offers it the same way.
/// </summary>
public static class GuidedSampleSetpoints
{
    /// <summary>The setpoint inputs a sample's manifest declares, as suggestions, in manifest order.</summary>
    public static IReadOnlyList<GuidedSampleSetpoint> Of(string manifestJson)
    {
        var manifest = JsonSerializer.Deserialize<LogicModuleManifest>(manifestJson, LogicModuleManifestReader.SerializerOptions) ??
            throw new InvalidOperationException("A sample manifest is empty.");
        return manifest.DataRequirements
            .Where(IsSetpoint)
            .Select(input => SetpointQuantity.TryParse(input.Quantity, out var quantity) && quantity is not null
                ? new GuidedSampleSetpoint(input.Id, input.Name, quantity.Group, quantity.Ordinal, quantity.ElementId, input.CanonicalUnit ?? string.Empty)
                : throw new InvalidOperationException("Sample input " + input.Id + " must declare a setpoint as Group:Element."))
            .ToArray();
    }

    /// <summary>
    /// Points the named setpoint inputs at the author's choices. Each choice names a setpoint input of this manifest once; the
    /// ones it leaves out keep the sample's suggestion. The input keeps the name its rules use, so nothing that reads it changes.
    /// </summary>
    public static LogicModuleManifest Apply(LogicModuleManifest manifest, IReadOnlyList<GuidedSampleSetpointChoice>? choices)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        if (choices is null || choices.Count == 0) return manifest;
        var chosen = new Dictionary<string, GuidedSampleSetpointChoice>(StringComparer.Ordinal);
        foreach (var choice in choices)
        {
            if (choice is null || string.IsNullOrWhiteSpace(choice.InputId) ||
                !manifest.DataRequirements.Any(input => input.Id == choice.InputId && IsSetpoint(input)))
                throw new WellSiteAutoPilotException("GUIDED_SAMPLE_SETPOINT_UNKNOWN", FailureKind.Validation,
                    $"'{choice?.InputId}' is not a setpoint this sample reads.");
            if (!chosen.TryAdd(choice.InputId, choice))
                throw new WellSiteAutoPilotException("GUIDED_SAMPLE_SETPOINT_DUPLICATE", FailureKind.Validation,
                    $"Setpoint '{choice.InputId}' is chosen more than once.");
        }

        var inputs = manifest.DataRequirements.Select(input =>
        {
            if (!chosen.TryGetValue(input.Id, out var choice)) return input;
            var quantity = QuantityOf(choice);
            var unit = choice.Unit?.Trim();
            if (string.IsNullOrEmpty(unit))
                throw new WellSiteAutoPilotException("MODULE_DATA_SETPOINT_UNIT_REQUIRED", FailureKind.Validation,
                    $"Setpoint '{input.Id}' needs the unit its element reports.");
            // An input with no alias is named by its quantity; pin that name so its rules still read it after the move.
            return input with { Quantity = quantity, CanonicalUnit = unit, Alias = input.Name };
        }).ToArray();
        return manifest with { DataRequirements = inputs };
    }

    private static string QuantityOf(GuidedSampleSetpointChoice choice) =>
        SetpointQuantity.TryFrom(choice.Group?.Trim(), choice.Ordinal, choice.ElementId?.Trim(), out var quantity) && quantity is not null
            ? quantity.ToString()
            : throw new WellSiteAutoPilotException("MODULE_DATA_SETPOINT_QUANTITY_INVALID", FailureKind.Validation,
                $"Setpoint '{choice.InputId}' needs a group and an element made of letters, digits and underscores, each starting " +
                "with a letter, and an ordinal that is a whole number of 0 or more.");

    private static bool IsSetpoint(LogicDataRequirement input) =>
        input.RequiredCapability == AdapterReadRules.EngineeringSetpointCapability;
}
