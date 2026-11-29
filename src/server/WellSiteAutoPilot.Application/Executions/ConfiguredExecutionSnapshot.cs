using System.Text.Json;
using WellSiteAutoPilot.Application.ConfiguredLogic;
using WellSiteAutoPilot.Application.Logic;
using WellSiteAutoPilot.Domain.ConfiguredLogic;
using WellSiteAutoPilot.Domain.Executions;
using WellSiteAutoPilot.Domain.Logic;

namespace WellSiteAutoPilot.Application.Executions;

public static class ConfiguredExecutionSnapshot
{
    public static ConfiguredShadowExecutionCommand Create(
        ConfiguredLogicDefinition configuredLogic,
        ConfiguredLogicRevision revision,
        ExecutionTriggerKind trigger,
        DateTimeOffset? scheduledForUtc)
    {
        var manifest = ConfiguredLogicService.DeserializeAndValidateManifest(
            revision.ModuleManifestJson);

        if (!string.Equals(
                manifest.ModuleId,
                revision.ModuleId,
                StringComparison.Ordinal) ||
            !string.Equals(
                manifest.Version,
                revision.ModuleVersion,
                StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                "Configured Logic revision manifest identity does not match its module identity.");
        }

        // Preserve reviewed capability/schema identities in the immutable read snapshot.
        if (manifest.ManifestVersion is not (1 or 2))
            throw new WellSiteAutoPilot.Failures.WellSiteAutoPilotException("MODULE_CONTRACT_UNSUPPORTED",
                WellSiteAutoPilot.Failures.FailureKind.Validation,
                "This deployment does not yet execute structured modules.");

        var requirements = manifest.DataRequirements.ToDictionary(
            item => item.Id,
            StringComparer.OrdinalIgnoreCase);

        var inputs = revision.DataBindings
            .Select(binding =>
            {
                if (!requirements.TryGetValue(
                        binding.RequirementId,
                        out var requirement))
                {
                    throw new InvalidOperationException(
                        $"Configured Logic data binding '{binding.RequirementId}' is not present in the manifest snapshot.");
                }

                return new ConfiguredExecutionInputCommand(
                    binding.RequirementId,
                    binding.AssetId,
                    binding.ProviderId,
                    binding.ProviderAssetExternalId,
                    requirement.Quantity,
                    requirement.Access,
                    requirement.CanonicalUnit,
                    requirement.MaximumAgeSeconds,
                    requirement.AllowUncertainQuality,
                    binding.ProviderMappingJson, requirement.RequiredCapability, requirement.ValueSchema?.SchemaId,
                    ResolveWindowMinutes(requirement, revision, manifest), requirement.Aggregation, requirement.MinimumSamples,
                    requirement.MinimumCoveragePercent, requirement.Where);
            })
            .ToArray();

        foreach (var requirement in manifest.DataRequirements)
        {
            if (!inputs.Any(
                    item => string.Equals(
                        item.RequirementId,
                        requirement.Id,
                        StringComparison.OrdinalIgnoreCase)))
            {
                throw new InvalidOperationException(
                    $"Configured Logic data requirement '{requirement.Id}' has no execution input binding.");
            }
        }

        return new ConfiguredShadowExecutionCommand(
            configuredLogic.Id,
            revision.Id,
            revision.ModuleId,
            revision.ModuleVersion,
            revision.ParametersJson,
            revision.AssetBindings
                .Select(binding => new ConfiguredExecutionAssetCommand(
                    binding.Role,
                    binding.AssetId,
                    binding.ParameterOverridesJson))
                .ToArray(),
            inputs,
            trigger,
            scheduledForUtc,
            revision.Mode);
    }

    // A window chosen by a setting is fixed here, from the revision's settings, then the asset's overrides, then the declared default.
    private static int? ResolveWindowMinutes(LogicDataRequirement requirement, ConfiguredLogicRevision revision,
        LogicModuleManifest manifest)
    {
        if (requirement.WindowMinutesFrom is not { } name) return requirement.WindowMinutes;
        var role = revision.AssetBindings.FirstOrDefault(item => string.Equals(item.Role, requirement.AssetRole, StringComparison.OrdinalIgnoreCase));
        var value = Setting(revision.ParametersJson, name) ?? Setting(role?.ParameterOverridesJson, name);
        if (value is null && manifest.ParameterSchema is { ValueKind: JsonValueKind.Object } schema &&
            schema.TryGetProperty("properties", out var properties) && properties.TryGetProperty(name, out var property) &&
            property.TryGetProperty("default", out var fallback) && fallback.TryGetDecimal(out var number))
            value = number;
        return value is { } minutes && minutes == decimal.Truncate(minutes) && minutes is >= HistoryAggregation.MinimumWindowMinutes and <= HistoryAggregation.MaximumWindowMinutes
            ? (int)minutes
            : throw new WellSiteAutoPilot.Failures.WellSiteAutoPilotException("EXECUTION_INPUT_WINDOW_SETTING_INVALID",
                WellSiteAutoPilot.Failures.FailureKind.Validation,
                $"The setting '{name}' must give a whole number of minutes within the supported window.");
    }

    private static decimal? Setting(string? json, string name)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        using var document = JsonDocument.Parse(json);
        return document.RootElement.ValueKind == JsonValueKind.Object && document.RootElement.TryGetProperty(name, out var item) &&
            item.TryGetDecimal(out var number) ? number : null;
    }
}
