using System.Text.Json;
using WellSiteAutoPilot.Application.ConfiguredLogic;
using WellSiteAutoPilot.Application.Logic;
using WellSiteAutoPilot.Domain.ConfiguredLogic;
using WellSiteAutoPilot.Domain.Executions;
using WellSiteAutoPilot.Domain.Logic;

namespace WellSiteAutoPilot.Application.Executions;

public static class ConfiguredExecutionSnapshot
{
    /// <summary>
    /// Builds one independent execution command per asset bound to a single-role Logic Module's role (a "batch"
    /// configuration, e.g. all AEBEAM wells), or one combined command when the manifest declares multiple distinct
    /// asset roles (a composition module, where each role is a different kind of input, not a batch fan-out).
    /// </summary>
    /// <param name="liveViewMemberAssetIds">
    /// When the revision's single-asset role is bound through a View, the caller resolves the View's *current*
    /// membership (not the asset IDs frozen in <see cref="ConfiguredLogicRevision.AssetBindings"/> at save time)
    /// and passes it here, so every run follows live membership. A per-asset parameter override saved in
    /// <c>AssetBindings</c> is still honoured for a well that remains a member; a well added since the revision
    /// was last saved gets the default ("{}") override. Ignored for any role that is not View-bound.
    /// </param>
    public static IReadOnlyList<ConfiguredShadowExecutionCommand> Create(
        ConfiguredLogicDefinition configuredLogic,
        ConfiguredLogicRevision revision,
        ExecutionTriggerKind trigger,
        DateTimeOffset? scheduledForUtc,
        IReadOnlyList<Guid>? liveViewMemberAssetIds = null)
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

        // A View-bound one-well role runs once per current member, whatever other roles the manifest declares.
        // Configuration validation (ConfiguredLogicService) applies this same rule and keeps every other role
        // unbound in that case, so each run carries exactly the one well it is for.
        if (ViewFanOutRole(manifest, revision.View) is { } fanOutRole)
        {
            if (revision.AssetBindings.Any(binding => !string.Equals(binding.Role, fanOutRole.Role, StringComparison.OrdinalIgnoreCase)))
                throw new InvalidOperationException(
                    $"Configured Logic revision binds roles other than the View's fanned-out role '{fanOutRole.Role}'.");
            return BuildPerAssetCommands(configuredLogic, revision, manifest, requirements, fanOutRole.Role,
                LiveBoundIds(revision, fanOutRole.Role, liveViewMemberAssetIds), trigger, scheduledForUtc);
        }

        if (manifest.AssetRequirements.Count != 1)
        {
            // Multi-role composition: every role's binding participates in one combined execution.
            return new[]
            {
                BuildCommand(configuredLogic, revision, manifest, requirements,
                    revision.AssetBindings, revision.DataBindings, trigger, scheduledForUtc)
            };
        }

        var role = manifest.AssetRequirements.Single().Role;
        return BuildPerAssetCommands(configuredLogic, revision, manifest, requirements, role,
            LiveBoundIds(revision, role, liveViewMemberAssetIds), trigger, scheduledForUtc);
    }

    /// <summary>
    /// The single rule for View fan-out, shared by configuration validation and execution: when a revision binds
    /// a View to a role that takes exactly one well (MaximumCount 1), that role fans out to one run per View
    /// member instead of being checked against its one-well cardinality. Any other View binding (a multi-well
    /// role) is an ordinary binding with the exact cardinality check.
    /// </summary>
    public static LogicAssetRequirement? ViewFanOutRole(LogicModuleManifest manifest, ConfiguredLogicViewBinding? view) =>
        view is null
            ? null
            : manifest.AssetRequirements.SingleOrDefault(item =>
                item.MaximumCount == 1 && string.Equals(item.Role, view.Role, StringComparison.OrdinalIgnoreCase));

    // A View-bound role runs against the intersection of the View's *current* membership and the assets that
    // actually have resolved data bindings in this revision (set when the configuration was last reviewed/saved).
    // A well removed from the View simply stops running here. A well added to the View has no resolved provider
    // mapping yet and is excluded too; GetPendingViewMembers lets a caller report it rather than silently drop it.
    private static Guid[] LiveBoundIds(ConfiguredLogicRevision revision, string role, IReadOnlyList<Guid>? liveViewMemberAssetIds)
    {
        var boundIds = BoundIds(revision, role);
        var viewBound = revision.View is not null && string.Equals(revision.View.Role, role, StringComparison.OrdinalIgnoreCase);
        return viewBound && liveViewMemberAssetIds is not null
            ? boundIds.Where(liveViewMemberAssetIds.Contains).ToArray()
            : boundIds;
    }

    private static Guid[] BoundIds(ConfiguredLogicRevision revision, string role) => revision.AssetBindings
        .Where(binding => string.Equals(binding.Role, role, StringComparison.OrdinalIgnoreCase))
        .Select(binding => binding.AssetId)
        .Distinct()
        .ToArray();

    private static List<ConfiguredShadowExecutionCommand> BuildPerAssetCommands(
        ConfiguredLogicDefinition configuredLogic,
        ConfiguredLogicRevision revision,
        LogicModuleManifest manifest,
        Dictionary<string, LogicDataRequirement> requirements,
        string role,
        Guid[] assetIds,
        ExecutionTriggerKind trigger,
        DateTimeOffset? scheduledForUtc)
    {
        if (assetIds.Length == 0)
            throw new InvalidOperationException(
                $"Configured Logic revision has no asset bound to role '{role}'.");

        var commands = new List<ConfiguredShadowExecutionCommand>(assetIds.Length);
        foreach (var assetId in assetIds)
        {
            var assetBindings = revision.AssetBindings
                .Where(binding => binding.AssetId == assetId &&
                    string.Equals(binding.Role, role, StringComparison.OrdinalIgnoreCase))
                .ToArray();
            var dataBindings = revision.DataBindings
                .Where(binding => binding.AssetId == assetId)
                .ToArray();
            commands.Add(BuildCommand(configuredLogic, revision, manifest, requirements,
                assetBindings, dataBindings, trigger, scheduledForUtc));
        }

        return commands;
    }

    /// <summary>
    /// Live View members with no resolved data binding in this revision yet (joined the View since the
    /// configuration was last reviewed/saved). <see cref="Create"/> silently excludes them from this run;
    /// a caller surfaces them to the user as skipped, e.g. "well lacks the required data".
    /// </summary>
    public static IReadOnlyList<Guid> GetPendingViewMembers(
        ConfiguredLogicRevision revision, IReadOnlyList<Guid> liveViewMemberAssetIds)
    {
        if (revision.View is null) return Array.Empty<Guid>();
        var boundIds = BoundIds(revision, revision.View.Role).ToHashSet();
        return liveViewMemberAssetIds.Where(id => !boundIds.Contains(id)).ToArray();
    }

    private static ConfiguredShadowExecutionCommand BuildCommand(
        ConfiguredLogicDefinition configuredLogic,
        ConfiguredLogicRevision revision,
        LogicModuleManifest manifest,
        Dictionary<string, LogicDataRequirement> requirements,
        IReadOnlyCollection<ConfiguredLogicAssetBinding> assetBindings,
        IReadOnlyCollection<ConfiguredLogicDataBinding> dataBindings,
        ExecutionTriggerKind trigger,
        DateTimeOffset? scheduledForUtc)
    {
        var inputs = dataBindings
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
                    ResolveWindowMinutes(requirement, revision, assetBindings), requirement.Aggregation, requirement.MinimumSamples,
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
            assetBindings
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

    // A window chosen by a setting is fixed here as the run will see the setting: the run's asset's own override, else
    // the revision's settings (a run applies overrides over the settings), in the setting's unit (minutes when the
    // manifest names none); with neither, the window the manifest states for it (the setting's default, which an
    // executable manifest carries).
    private static int? ResolveWindowMinutes(LogicDataRequirement requirement, ConfiguredLogicRevision revision,
        IReadOnlyCollection<ConfiguredLogicAssetBinding> assetBindings)
    {
        if (requirement.WindowMinutesFrom is not { } name) return requirement.WindowMinutes;
        var asset = assetBindings.FirstOrDefault(item => string.Equals(item.Role, requirement.AssetRole, StringComparison.OrdinalIgnoreCase));
        var value = Setting(asset?.ParameterOverridesJson, name) ?? Setting(revision.ParametersJson, name);
        if (value is null && requirement.WindowMinutes is { } fallback) return fallback;
        return value is { } chosen && HistoryAggregation.TryWindowMinutes(chosen, requirement.WindowSettingUnit, out var minutes)
            ? minutes
            : throw new WellSiteAutoPilot.Failures.WellSiteAutoPilotException("EXECUTION_INPUT_WINDOW_SETTING_INVALID",
                WellSiteAutoPilot.Failures.FailureKind.Validation,
                $"The setting '{name}' must give a window of whole minutes from {HistoryAggregation.MinimumWindowMinutes} minutes to " +
                $"{HistoryAggregation.MaximumWindowMinutes / 60} hours, in {HistoryAggregation.WindowSettingUnit(requirement.WindowSettingUnit) ?? requirement.WindowSettingUnit}.");
    }

    private static decimal? Setting(string? json, string name)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        using var document = JsonDocument.Parse(json);
        return document.RootElement.ValueKind == JsonValueKind.Object && document.RootElement.TryGetProperty(name, out var item) &&
            item.TryGetDecimal(out var number) ? number : null;
    }
}
