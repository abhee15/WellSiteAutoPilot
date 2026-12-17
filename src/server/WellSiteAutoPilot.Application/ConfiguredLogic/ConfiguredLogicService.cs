using System.Text.Json;
using System.Text.Json.Serialization;
using WellSiteAutoPilot.Application.Assets;
using WellSiteAutoPilot.Application.Assets.Views;
using WellSiteAutoPilot.Application.Connections;
using WellSiteAutoPilot.Application.Control;
using WellSiteAutoPilot.Application.Logic;
using WellSiteAutoPilot.Application.Executions;
using WellSiteAutoPilot.Application.Security;
using WellSiteAutoPilot.Domain.ConfiguredLogic;
using WellSiteAutoPilot.Domain.Executions;
using WellSiteAutoPilot.Domain.Logic;
using WellSiteAutoPilot.Failures;
using WellSiteAutoPilot.Integration.Contracts.Providers;

namespace WellSiteAutoPilot.Application.ConfiguredLogic;

public sealed class ConfiguredLogicService(
    IConfiguredLogicRepository repository,
    IAssetRepository assetRepository,
    ILogicModuleCatalogRepository moduleCatalogRepository,
    TimeProvider timeProvider,
    IAssetViewRepository? assetViews = null,
    IConnectionRepository? connections = null,
    IGatewayAdapters? adapters = null)
{
    private static readonly JsonSerializerOptions ManifestSerializerOptions = CreateManifestSerializerOptions();

    /// <summary>
    /// Checks every declared input against every selected asset's own connection, before anything is saved: the single
    /// up-front check of the module's needs against real assets (P222/P226). It reports each input rather than stopping
    /// at the first problem, so the person sees every input that blocks the assignment, by name, at once. An optional
    /// input the provider never reports for the asset stays bound and is reported as NotReported (P241): runs leave it
    /// out, so it must not block. An asset whose source cannot be used at all still fails the whole check.
    /// </summary>
    public async Task<ConfiguredLogicInputResolution> ResolveInputsAuthorizedAsync(
        string manifestJson, IReadOnlyCollection<ConfiguredLogicAssetBindingCommand> targets,
        AccessSubject subject, ConfiguredLogicViewBindingCommand? view = null, CancellationToken cancellationToken = default)
    {
        var requested = DeserializeAndValidateManifest(manifestJson);
        var installed = await GetInstalledModuleAsync(requested.ModuleId, requested.Version, cancellationToken);
        EnsureManifestMatchesInstalled(manifestJson, installed);
        var manifest = DeserializeAndValidateManifest(installed.ManifestJson);
        foreach (var assetId in targets.Select(target => target.AssetId).Distinct())
            if (await assetRepository.GetAuthorizedAsync(subject, assetId, cancellationToken) is null)
                throw new WellSiteAutoPilotException("CONFIGURED_LOGIC_ASSET_NOT_FOUND", FailureKind.NotFound,
                    "The selected asset was not found or is unavailable.");
        // A single-asset role bound through a View supplies every current member here (mirroring the Create/Update
        // path), so the same ResolveViewAsync bypass is needed: without it, this endpoint always rejects a
        // View's member count against a 1-1 role before the user ever reaches Save (the create/update endpoints
        // apply the bypass, but this preview/mapping-check endpoint did not).
        ConfiguredLogicViewBinding? resolvedView = null;
        var resolvedTargets = targets;
        if (view is not null)
            (resolvedTargets, resolvedView) = await ResolveViewAsync(view, targets, manifest, subject, cancellationToken);
        var bindings = await ValidateAssetBindingsAsync(manifest, resolvedTargets, cancellationToken, resolvedView);
        var optionalHonoured = OptionalInputs.HonouredBy(manifest);
        var resolved = new List<ConfiguredLogicDataBinding>();
        var checks = new List<ConfiguredLogicInputCheck>();
        foreach (var assetId in bindings.Select(binding => binding.AssetId).Distinct())
        {
            var asset = await assetRepository.GetAuthorizedAsync(subject, assetId, cancellationToken);
            var source = await assetRepository.GetSourceAuthorizedAsync(subject, assetId, cancellationToken);
            var connection = source is not null && connections is not null
                ? await connections.FindAsync(source.ConnectionId, cancellationToken) : null;
            if (asset is null || source is null || connection is null || !connection.IsEnabled ||
                asset.OwnerConnectionId != source.ConnectionId ||
                !string.IsNullOrWhiteSpace(manifest.RequiredAdapterKey) &&
                !string.Equals(manifest.RequiredAdapterKey, connection.AdapterKey, StringComparison.OrdinalIgnoreCase))
                throw new WellSiteAutoPilotException("CONFIGURED_LOGIC_SOURCE_UNAVAILABLE", FailureKind.Validation,
                    $"Source information for asset '{assetId}' is unavailable or incompatible. Review its connection.");
            var rule = await FindReadRuleAsync(connection.AdapterKey, source.ResourceKind, cancellationToken);
            // The asset's own recorded class (a ForeSite well type), when known, gates a reading the adapter declares for other
            // classes only: otherwise this configuration would activate and only fail at first run (P222/P226).
            var assetClass = GuidedInputSupport.AssetClass(rule, asset.AttributeValuesJson);
            var roles = bindings.Where(binding => binding.AssetId == assetId).Select(binding => binding.Role).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var input in manifest.DataRequirements.Where(input => roles.Contains(input.AssetRole)))
            {
                var reason = rule is null || rule.ResourceKind != source.ResourceKind
                    ? GuidedInputSupport.Generic
                    : GuidedInputSupport.UnsupportedReason(manifest.RequiredAdapterKey, connection.AdapterKey, rule,
                        source.ResourceKind, input, assetClass);
                // The read rule sees only the schema identity, so a scalar declaration must prove its numeric type here.
                if (reason is null && !GuidedInputSupport.ScalarDeclarationIsNumeric(input))
                    reason = GuidedInputSupport.ValueTypeUnsupported;
                var readiness = reason is null ? ConfiguredLogicInputReadiness.Ready
                    : OptionalInputs.Blocks(input, reason, optionalHonoured) ? ConfiguredLogicInputReadiness.Unsupported
                    : ConfiguredLogicInputReadiness.NotReported;
                checks.Add(new(input.Id, assetId, readiness, reason));
                if (readiness != ConfiguredLogicInputReadiness.Unsupported)
                    resolved.Add(new(input.Id, assetId, connection.AdapterKey, source.ExternalId, "{}"));
            }
        }
        return new(resolved, checks);
    }

    public async Task<ConfiguredLogicDefinition> CreateAsync(
        CreateConfiguredLogicCommand command,
        SecurityActorContext? actor = null,
        CancellationToken cancellationToken = default)
    {
        var definition = await BuildDefinitionAsync(command, cancellationToken);
        await repository.AddAsync(definition, actor, cancellationToken);
        return definition;
    }

    public async Task<ConfiguredLogicDefinition> CreateAuthorizedAsync(
        CreateConfiguredLogicCommand command, AccessSubject subject, SecurityActorContext actor,
        CancellationToken cancellationToken = default)
    {
        var definition = await BuildDefinitionAsync(command, cancellationToken, subject);
        await repository.AddAuthorizedAsync(definition, subject, actor, cancellationToken);
        return definition;
    }

    private async Task<ConfiguredLogicDefinition> BuildDefinitionAsync(
        CreateConfiguredLogicCommand command, CancellationToken cancellationToken, AccessSubject? subject = null)
    {
        ArgumentNullException.ThrowIfNull(command);

        var name = RequireText(command.Name, "Configured Logic name is required.");
        if (name.Length > 256)
            throw new WellSiteAutoPilotException(FailureCodes.ValidationFailed,
                FailureKind.Validation, "Configured Logic name must not exceed 256 characters.");
        var requestedManifest = DeserializeAndValidateManifest(command.ModuleManifestJson);
        var installedModule = await GetInstalledModuleAsync(
            requestedManifest.ModuleId,
            requestedManifest.Version,
            cancellationToken);
        EnsureManifestMatchesInstalled(command.ModuleManifestJson, installedModule);
        var manifest = DeserializeAndValidateManifest(installedModule.ManifestJson);
        ValidateParameterObject(command.ParametersJson);
        await LogicModuleManifestValidator.ValidateParametersAsync(
            manifest, command.ParametersJson, cancellationToken);

        var (targetBindings, viewBinding) = await ResolveViewAsync(command.View, command.AssetBindings, manifest, subject, cancellationToken);
        var assetBindings = await ValidateAssetBindingsAsync(
            manifest,
            targetBindings,
            cancellationToken,
            viewBinding);
        var dataBindings = ValidateDataBindings(
            manifest,
            assetBindings,
            command.DataBindings);
        var schedule = ValidateSchedule(manifest, command.Schedule);

        var now = timeProvider.GetUtcNow();
        var configuredLogicId = Guid.NewGuid();
        var revision = new ConfiguredLogicRevision(
            Guid.NewGuid(),
            configuredLogicId,
            1,
            manifest.ModuleId,
            manifest.Version,
            NormalizeJson(command.ModuleManifestJson),
            RequireSupportedMode(command.Mode, installedModule.ManifestJson),
            NormalizeJson(command.ParametersJson),
            ConfiguredLogicRevisionStatus.Draft,
            now,
            null,
            null,
            schedule,
            assetBindings,
            dataBindings,
            viewBinding);

        var configuredLogic = new ConfiguredLogicDefinition(
            configuredLogicId,
            name,
            null,
            now,
            [revision]);

        return configuredLogic;
    }

    public async Task<ConfiguredLogicRevision> CreateRevisionAsync(
        Guid configuredLogicId,
        CreateConfiguredLogicRevisionCommand command,
        SecurityActorContext? actor = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        var existing = await GetRequiredAsync(configuredLogicId, cancellationToken);
        var revision = await BuildRevisionAsync(existing, command, cancellationToken);
        await repository.AddRevisionAsync(revision, actor, cancellationToken);
        return revision;
    }

    public async Task<ConfiguredLogicRevision> CreateRevisionAuthorizedAsync(
        Guid configuredLogicId, CreateConfiguredLogicRevisionCommand command, AccessSubject subject,
        SecurityActorContext actor, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        ArgumentNullException.ThrowIfNull(subject);
        ArgumentNullException.ThrowIfNull(actor);
        var existing = await repository.GetAuthorizedAsync(subject, configuredLogicId, cancellationToken) ??
            throw new WellSiteAutoPilotException("CONFIGURED_LOGIC_NOT_FOUND", FailureKind.NotFound,
                "The requested Configured Logic was not found.");
        var revision = await BuildRevisionAsync(existing, command, cancellationToken, subject);
        await repository.AddRevisionAuthorizedAsync(revision, subject, actor, cancellationToken);
        return revision;
    }

    public async Task<ConfiguredLogicRevision> UpdateDraftAuthorizedAsync(Guid configuredLogicId, Guid revisionId,
        CreateConfiguredLogicRevisionCommand command, int expectedDraftVersion, AccessSubject subject,
        SecurityActorContext actor, CancellationToken cancellationToken = default)
    {
        var existing = await ReadForLifecycleAsync(configuredLogicId, subject, cancellationToken);
        var draft = GetRequiredRevision(existing, revisionId);
        if (draft.Status != ConfiguredLogicRevisionStatus.Draft || draft.DraftVersion != expectedDraftVersion)
            throw new WellSiteAutoPilotException("CONFIGURED_LOGIC_REVISION_CONFLICT", FailureKind.Conflict,
                "The draft changed or is now locked. Reload before editing.");
        var built = await BuildRevisionAsync(existing, command, cancellationToken, subject, draft);
        var updated = built with { Id = draft.Id, RevisionNumber = draft.RevisionNumber,
            CreatedAtUtc = draft.CreatedAtUtc, DraftVersion = checked(draft.DraftVersion + 1) };
        await repository.UpdateDraftAuthorizedAsync(updated, expectedDraftVersion, subject, actor, cancellationToken);
        return updated;
    }

    private async Task<ConfiguredLogicRevision> BuildRevisionAsync(ConfiguredLogicDefinition existing,
        CreateConfiguredLogicRevisionCommand command, CancellationToken cancellationToken, AccessSubject? subject = null,
        ConfiguredLogicRevision? draft = null)
    {
        ArgumentNullException.ThrowIfNull(command);
        var requestedManifest = DeserializeAndValidateManifest(command.ModuleManifestJson);
        var installedModule = await GetInstalledModuleAsync(
            requestedManifest.ModuleId,
            requestedManifest.Version,
            cancellationToken);
        EnsureManifestMatchesInstalled(command.ModuleManifestJson, installedModule);
        var manifest = DeserializeAndValidateManifest(installedModule.ManifestJson);
        ValidateParameterObject(command.ParametersJson);
        await LogicModuleManifestValidator.ValidateParametersAsync(
            manifest, command.ParametersJson, cancellationToken);

        var (targetBindings, viewBinding) = await ResolveViewAsync(command.View, command.AssetBindings, manifest, subject, cancellationToken, draft);
        var assetBindings = await ValidateAssetBindingsAsync(
            manifest,
            targetBindings,
            cancellationToken,
            viewBinding);
        var dataBindings = ValidateDataBindings(
            manifest,
            assetBindings,
            command.DataBindings);
        var schedule = ValidateSchedule(manifest, command.Schedule);

        var revision = new ConfiguredLogicRevision(
            Guid.NewGuid(),
            existing.Id,
            existing.Revisions.Count == 0
                ? 1
                : existing.Revisions.Max(item => item.RevisionNumber) + 1,
            manifest.ModuleId,
            manifest.Version,
            NormalizeJson(command.ModuleManifestJson),
            RequireSupportedMode(command.Mode, installedModule.ManifestJson),
            NormalizeJson(command.ParametersJson),
            ConfiguredLogicRevisionStatus.Draft,
            timeProvider.GetUtcNow(),
            null,
            null,
            schedule,
            assetBindings,
            dataBindings,
            viewBinding);

        return revision;
    }

    public Task<ConfiguredLogicRevision> ValidateRevisionAsync(
        Guid configuredLogicId,
        Guid revisionId,
        SecurityActorContext? actor = null,
        CancellationToken cancellationToken = default) =>
        ValidateRevisionCoreAsync(configuredLogicId, revisionId, actor, null, cancellationToken);

    public Task<ConfiguredLogicRevision> ValidateRevisionAuthorizedAsync(Guid configuredLogicId, Guid revisionId,
        AccessSubject subject, SecurityActorContext actor, int? expectedDraftVersion = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(subject);
        ArgumentNullException.ThrowIfNull(actor);
        return ValidateRevisionCoreAsync(configuredLogicId, revisionId, actor, subject, cancellationToken, expectedDraftVersion);
    }

    private async Task<ConfiguredLogicRevision> ValidateRevisionCoreAsync(Guid configuredLogicId, Guid revisionId,
        SecurityActorContext? actor, AccessSubject? subject, CancellationToken cancellationToken, int? expectedDraftVersion = null)
    {
        var configuredLogic = await ReadForLifecycleAsync(configuredLogicId, subject, cancellationToken);
        var revision = GetRequiredRevision(configuredLogic, revisionId);

        if (revision.Status != ConfiguredLogicRevisionStatus.Draft ||
            (expectedDraftVersion is not null && revision.DraftVersion != expectedDraftVersion))
        {
            throw new WellSiteAutoPilotException(
                "CONFIGURED_LOGIC_REVISION_NOT_DRAFT",
                FailureKind.Conflict,
                "Only Draft Configured Logic revisions can be validated.");
        }

        var installedModule = await GetInstalledModuleAsync(
            revision.ModuleId,
            revision.ModuleVersion,
            cancellationToken);
        EnsureModuleEnabled(installedModule);
        EnsureManifestMatchesInstalled(revision.ModuleManifestJson, installedModule);
        ValidateParameterObject(revision.ParametersJson);
        var manifest = DeserializeAndValidateManifest(installedModule.ManifestJson);
        await LogicModuleManifestValidator.ValidateParametersAsync(
            manifest, revision.ParametersJson, cancellationToken);
        // A View-bound revision's stored bindings already cover every current member (mirroring Create/Update),
        // so the cardinality check needs the same bypass used there; otherwise re-validating a View-bound
        // revision after Save always fails.
        var assetBindings = await ValidateAssetBindingsAsync(
            manifest,
            revision.AssetBindings
                .Select(item => new ConfiguredLogicAssetBindingCommand(
                    item.Role,
                    item.AssetId,
                    item.ParameterOverridesJson))
                .ToArray(),
            cancellationToken,
            revision.View);

        ValidateDataBindings(
            manifest,
            assetBindings,
            revision.DataBindings
                .Select(item => new ConfiguredLogicDataBindingCommand(
                    item.RequirementId,
                    item.AssetId,
                    item.ProviderId,
                    item.ProviderAssetExternalId,
                    item.ProviderMappingJson))
                .ToArray());

        ValidateSchedule(
            manifest,
            revision.Schedule is null
                ? null
                : new ConfiguredLogicScheduleCommand(
                    revision.Schedule.Enabled,
                    revision.Schedule.CadenceSeconds,
                    revision.Schedule.StartAtUtc,
                    revision.Schedule.TimeZoneId)
                    { Every = revision.Schedule.Recurrence?.Every, Unit = revision.Schedule.Recurrence?.Unit,
                      SkipMissingMonthDay = revision.Schedule.Recurrence?.SkipMissingMonthDay ?? false, EndAtUtc = revision.Schedule.EndAtUtc });

        if (subject is not null)
            await repository.SetRevisionValidatedAuthorizedAsync(revision, subject, actor!, cancellationToken);
        else
            await repository.SetRevisionValidatedAsync(configuredLogicId, revisionId, timeProvider.GetUtcNow(), actor, revision.DraftVersion, cancellationToken);

        var updated = await ReadForLifecycleAsync(configuredLogicId, subject, cancellationToken);
        return GetRequiredRevision(updated, revisionId);
    }

    public Task<ConfiguredLogicRevision> ActivateRevisionAsync(
        Guid configuredLogicId,
        Guid revisionId,
        SecurityActorContext? actor = null,
        string? expectedActivationToken = null,
        CancellationToken cancellationToken = default) =>
        ActivateRevisionCoreAsync(configuredLogicId, revisionId, actor, expectedActivationToken, null, cancellationToken);

    public Task<ConfiguredLogicRevision> ActivateRevisionAuthorizedAsync(Guid configuredLogicId, Guid revisionId,
        string expectedActivationToken, AccessSubject subject, SecurityActorContext actor,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(subject);
        ArgumentNullException.ThrowIfNull(actor);
        if (string.IsNullOrWhiteSpace(expectedActivationToken))
            throw new WellSiteAutoPilotException(FailureCodes.ValidationFailed, FailureKind.Validation,
                "The reviewed active revision token is required.");
        return ActivateRevisionCoreAsync(configuredLogicId, revisionId, actor, expectedActivationToken, subject, cancellationToken);
    }

    private async Task<ConfiguredLogicRevision> ActivateRevisionCoreAsync(Guid configuredLogicId, Guid revisionId,
        SecurityActorContext? actor, string? expectedActivationToken, AccessSubject? subject, CancellationToken cancellationToken)
    {
        var configuredLogic = await ReadForLifecycleAsync(configuredLogicId, subject, cancellationToken);
        var revision = GetRequiredRevision(configuredLogic, revisionId);

        if (revision.Status != ConfiguredLogicRevisionStatus.Validated)
        {
            throw new WellSiteAutoPilotException(
                "CONFIGURED_LOGIC_REVISION_NOT_VALIDATED",
                FailureKind.Conflict,
                "Only Validated Configured Logic revisions can be activated.");
        }

        var installedModule = await GetInstalledModuleAsync(
            revision.ModuleId,
            revision.ModuleVersion,
            cancellationToken);
        EnsureModuleEnabled(installedModule);
        EnsureManifestMatchesInstalled(revision.ModuleManifestJson, installedModule);

        // A browser must activate against the active revision it actually reviewed.
        var token = configuredLogic.ActiveRevisionId?.ToString("D") ?? "none";
        if (expectedActivationToken is not null &&
            !string.Equals(expectedActivationToken, token, StringComparison.OrdinalIgnoreCase))
        {
            throw new WellSiteAutoPilotException("CONFIGURED_LOGIC_REVISION_CONFLICT",
                FailureKind.Conflict, "The active revision changed. Refresh and review before activating.");
        }

        // Assets may have been retired after validation. Check again at activation, with the same
        // View-bound cardinality bypass used by Create/Update/Validate.
        var manifest = DeserializeAndValidateManifest(installedModule.ManifestJson);
        await ValidateAssetBindingsAsync(manifest, revision.AssetBindings.Select(item =>
            new ConfiguredLogicAssetBindingCommand(item.Role, item.AssetId,
                item.ParameterOverridesJson)).ToArray(), cancellationToken, revision.View);

        if (subject is not null)
            await repository.ActivateRevisionAuthorizedAsync(revision, configuredLogic.ActiveRevisionId, subject, actor!, cancellationToken);
        else
            await repository.ActivateRevisionAsync(configuredLogicId, revisionId, timeProvider.GetUtcNow(),
                configuredLogic.ActiveRevisionId, actor, cancellationToken);

        var updated = await ReadForLifecycleAsync(configuredLogicId, subject, cancellationToken);
        return GetRequiredRevision(updated, revisionId);
    }

    private async Task<ConfiguredLogicDefinition> ReadForLifecycleAsync(Guid id, AccessSubject? subject,
        CancellationToken cancellationToken) => subject is null
        ? await GetRequiredAsync(id, cancellationToken)
        : await repository.GetAuthorizedAsync(subject, id, cancellationToken) ??
            throw new WellSiteAutoPilotException("CONFIGURED_LOGIC_NOT_FOUND", FailureKind.NotFound,
                "The requested Configured Logic was not found.");

    public async Task DeleteRevisionAuthorizedAsync(Guid configuredLogicId, Guid revisionId, int expectedDraftVersion,
        AccessSubject subject, SecurityActorContext actor, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(subject);
        ArgumentNullException.ThrowIfNull(actor);
        var existing = await ReadForLifecycleAsync(configuredLogicId, subject, cancellationToken);
        var revision = GetRequiredRevision(existing, revisionId);
        if (revision.Status != ConfiguredLogicRevisionStatus.Draft || revision.DraftVersion != expectedDraftVersion)
            throw new WellSiteAutoPilotException("CONFIGURED_LOGIC_REVISION_CONFLICT", FailureKind.Conflict,
                "The draft changed or is now locked. Reload before deleting.");
        await repository.DeleteRevisionAuthorizedAsync(revision, subject, actor, cancellationToken);
    }

    public async Task<ConfiguredShadowExecutionCommand> PrepareManualShadowAsync(
        Guid configuredLogicId, Guid revisionId, CancellationToken cancellationToken = default)
    {
        var definition = await GetRequiredAsync(configuredLogicId, cancellationToken);
        var revision = GetRequiredRevision(definition, revisionId);
        if (definition.ActiveRevisionId != revisionId ||
            revision.Status != ConfiguredLogicRevisionStatus.Active || !ExecutionModePolicy.AllowsManualRun(revision.Mode))
            throw new WellSiteAutoPilotException("CONFIGURED_LOGIC_REVISION_CONFLICT",
                FailureKind.Conflict, "Review the current active revision before running.");
        var installed = await GetInstalledModuleAsync(revision.ModuleId, revision.ModuleVersion, cancellationToken);
        EnsureModuleEnabled(installed);
        EnsureManifestMatchesInstalled(revision.ModuleManifestJson, installed);
        var manifest = DeserializeAndValidateManifest(installed.ManifestJson);
        await ValidateAssetBindingsAsync(manifest, revision.AssetBindings.Select(b =>
            new ConfiguredLogicAssetBindingCommand(b.Role, b.AssetId, b.ParameterOverridesJson)).ToArray(), cancellationToken, revision.View);
        var commands = ConfiguredExecutionSnapshot.Create(definition, revision, ExecutionTriggerKind.Manual, null);
        if (commands.Count > 1)
            throw new WellSiteAutoPilotException("CONFIGURED_LOGIC_MANUAL_RUN_BATCH_UNSUPPORTED", FailureKind.Validation,
                "Manual run-now is not yet supported for a revision configured as a batch across multiple assets. Use the schedule instead.");
        return commands[0];
    }

    private static ExecutionMode RequireSupportedMode(ExecutionMode mode, string? manifestJson)
    {
        if (!ExecutionModePolicy.IsSupported(mode))
            throw new WellSiteAutoPilotException(FailureCodes.ValidationFailed, FailureKind.Validation,
                "Execution mode is not recognized.");
        // Autonomous applies a declared command; a module that declares none could only ever record empty runs.
        if (mode == ExecutionMode.Autonomous && (ModuleCommandDeclarations.Read(manifestJson) ?? []).Count == 0)
            throw new WellSiteAutoPilotException("CONFIGURED_LOGIC_MODE_UNSUPPORTED", FailureKind.Validation,
                "Autonomous mode needs a module that declares a command to apply; this module can run in Shadow or Recommendation mode.");
        return mode;
    }

    public async Task<ConfiguredLogicDefinition> GetRequiredAsync(
        Guid configuredLogicId,
        CancellationToken cancellationToken = default) =>
        await repository.GetAsync(configuredLogicId, cancellationToken) ??
        throw new WellSiteAutoPilotException(
            "CONFIGURED_LOGIC_NOT_FOUND",
            FailureKind.NotFound,
            "The requested Configured Logic was not found.");

    public async Task<ConfiguredLogicDefinition> GetRequiredInScopeAsync(
        Guid configuredLogicId,
        IReadOnlyCollection<Guid> allowedAssetIds,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(allowedAssetIds);

        return await repository.GetInScopeAsync(
                   configuredLogicId,
                   allowedAssetIds,
                   cancellationToken) ??
               throw new WellSiteAutoPilotException(
                   "CONFIGURED_LOGIC_NOT_FOUND",
                   FailureKind.NotFound,
                   "The requested Configured Logic was not found.");
    }

    public Task<IReadOnlyCollection<ConfiguredLogicDefinition>> ListAsync(
        int limit,
        CancellationToken cancellationToken = default)
    {
        if (limit is < 1 or > 500)
        {
            throw new WellSiteAutoPilotException(
                FailureCodes.ValidationFailed,
                FailureKind.Validation,
                "Configured Logic list limit must be between 1 and 500.");
        }

        return repository.ListAsync(limit, cancellationToken);
    }

    public Task<IReadOnlyCollection<ConfiguredLogicDefinition>> ListInScopeAsync(
        int limit,
        IReadOnlyCollection<Guid> allowedAssetIds,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(allowedAssetIds);

        if (limit is < 1 or > 500)
        {
            throw new WellSiteAutoPilotException(
                FailureCodes.ValidationFailed,
                FailureKind.Validation,
                "Configured Logic list limit must be between 1 and 500.");
        }

        return repository.ListInScopeAsync(
            limit,
            allowedAssetIds,
            cancellationToken);
    }

    /// <summary>The adapter's read rule for the asset type of the imported source's resource kind.</summary>
    private async Task<AdapterReadRule?> FindReadRuleAsync(string adapterKey, string resourceKind, CancellationToken cancellationToken) =>
        adapters is null ? null : AdapterReadRule.FromDescriptor((await adapters.ListAsync(cancellationToken))
            .SingleOrDefault(adapter => string.Equals(adapter.Key, adapterKey, StringComparison.OrdinalIgnoreCase)), resourceKind);

    /// <summary>True when the adapter is installed and at least one of its asset types can be read from directly.</summary>
    private async Task<bool> ServesDirectReadsAsync(string adapterKey, CancellationToken cancellationToken) =>
        adapters is not null && AdapterReadRule.ForAssetTypes((await adapters.ListAsync(cancellationToken))
            .SingleOrDefault(adapter => string.Equals(adapter.Key, adapterKey, StringComparison.OrdinalIgnoreCase))).Count > 0;

    private async Task<(IReadOnlyCollection<ConfiguredLogicAssetBindingCommand> Bindings, ConfiguredLogicViewBinding? View)> ResolveViewAsync(
        ConfiguredLogicViewBindingCommand? requested, IReadOnlyCollection<ConfiguredLogicAssetBindingCommand> bindings,
        LogicModuleManifest manifest, AccessSubject? subject, CancellationToken cancellationToken, ConfiguredLogicRevision? draft = null)
    {
        if (bindings is null)
            throw new WellSiteAutoPilotException(FailureCodes.ValidationFailed, FailureKind.Validation,
                "Configured Logic Asset bindings are required.");
        if (requested is null)
        {
            if (manifest.RequiredAdapterKey is not null &&
                (subject is null || !await ServesDirectReadsAsync(manifest.RequiredAdapterKey, cancellationToken) ||
                 bindings.Select(binding => binding.AssetId).Distinct().Count() != 1))
                throw new WellSiteAutoPilotException(FailureCodes.ValidationFailed, FailureKind.Validation,
                    "Select one authorized imported source object directly, or use a compatible Connection View.");
            return (bindings, null);
        }
        if (subject is null || assetViews is null || connections is null || requested.ViewId == Guid.Empty || requested.ExpectedRevision < 1)
            throw new WellSiteAutoPilotException(FailureCodes.ValidationFailed, FailureKind.Validation, "A reviewed View selection is required.");
        var role = RequireText(requested.Role, "A View target role is required.", 128);
        if (!manifest.AssetRequirements.Any(item => string.Equals(item.Role, role, StringComparison.OrdinalIgnoreCase)))
            throw new WellSiteAutoPilotException(FailureCodes.ValidationFailed, FailureKind.Validation, "The module does not declare that target role.");
        if (draft?.View is { } pinned && pinned.ViewId == requested.ViewId && pinned.Revision == requested.ExpectedRevision &&
            string.Equals(pinned.Role, role, StringComparison.OrdinalIgnoreCase))
        {
            var suppliedIds = bindings.Where(item => string.Equals(item.Role, role, StringComparison.OrdinalIgnoreCase)).Select(item => item.AssetId).ToArray();
            var pinnedIds = draft.AssetBindings.Where(item => string.Equals(item.Role, role, StringComparison.OrdinalIgnoreCase)).Select(item => item.AssetId).ToArray();
            if (suppliedIds.Length != pinnedIds.Length || !suppliedIds.ToHashSet().SetEquals(pinnedIds))
                throw new WellSiteAutoPilotException(FailureCodes.ValidationFailed, FailureKind.Validation,
                    "Saved View targets must stay pinned until a refreshed selection is reviewed.");
            return (bindings, pinned);
        }
        var view = await assetViews.FindAsync(subject, requested.ViewId, cancellationToken) ??
            throw new WellSiteAutoPilotException("ASSET_VIEW_NOT_FOUND", FailureKind.NotFound, "The View was not found.");
        var selection = await assetViews.SelectionAsync(subject, requested.ViewId, cancellationToken);
        if (selection.UnavailableMembers.Count > 0)
            throw new WellSiteAutoPilotException(FailureCodes.ValidationFailed, FailureKind.Validation,
                "Remove inactive or ineligible wells from the View before assigning it.");
        if (selection.Revision != requested.ExpectedRevision)
            throw new WellSiteAutoPilotException("ASSET_VIEW_REVISION_STALE", FailureKind.Conflict, "The View changed. Review its selection again.");
        var connection = await connections.FindAsync(view.ConnectionId, cancellationToken);
        if (connection is null || !connection.IsEnabled || (manifest.RequiredAdapterKey is { } adapter &&
            !string.Equals(adapter, connection.AdapterKey, StringComparison.OrdinalIgnoreCase)))
            throw new WellSiteAutoPilotException("CONFIGURED_LOGIC_VIEW_INCOMPATIBLE", FailureKind.Validation,
                "The View's Connection is disabled or incompatible with this module.");
        var supplied = bindings.Where(item => string.Equals(item.Role, role, StringComparison.OrdinalIgnoreCase)).ToArray();
        if (supplied.Length > 0 && (supplied.Select(item => item.AssetId).Distinct().Count() != supplied.Length ||
            !selection.AssetIds.ToHashSet().SetEquals(supplied.Select(item => item.AssetId))))
            throw new WellSiteAutoPilotException(FailureCodes.ValidationFailed, FailureKind.Validation,
                "The supplied targets do not match the complete View selection.");
        var overrides = supplied.ToDictionary(item => item.AssetId, item => item.ParameterOverridesJson);
        return (bindings.Where(item => !string.Equals(item.Role, role, StringComparison.OrdinalIgnoreCase))
                .Concat(selection.AssetIds.Select(id => new ConfiguredLogicAssetBindingCommand(role, id, overrides.GetValueOrDefault(id) ?? "{}"))).ToArray(),
            new ConfiguredLogicViewBinding(view.Id, selection.Revision, view.ConnectionId, role));
    }

    private async Task<IReadOnlyCollection<ConfiguredLogicAssetBinding>> ValidateAssetBindingsAsync(
        LogicModuleManifest manifest,
        IReadOnlyCollection<ConfiguredLogicAssetBindingCommand> commands,
        CancellationToken cancellationToken, ConfiguredLogicViewBinding? view = null)
    {
        var requiredConnectionId = view?.ConnectionId;
        if (commands is null)
        {
            throw new WellSiteAutoPilotException(
                FailureCodes.ValidationFailed,
                FailureKind.Validation,
                "Configured Logic asset bindings are required.");
        }

        var requirements = manifest.AssetRequirements
            .ToDictionary(item => item.Role, StringComparer.OrdinalIgnoreCase);

        var assetsById = (await assetRepository.GetAssetsByIdsAsync(commands.Select(command => command.AssetId).ToArray(), cancellationToken))
            .ToDictionary(asset => asset.Id);
        var typesById = (await assetRepository.ListAssetTypesAsync(cancellationToken)).ToDictionary(type => type.Id);
        var normalized = new List<ConfiguredLogicAssetBinding>(commands.Count);
        var uniqueBindings = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var command in commands)
        {
            var role = RequireText(command.Role, "Configured Logic asset role is required (up to 128 characters).", 128);

            if (!requirements.TryGetValue(role, out var requirement))
            {
                throw new WellSiteAutoPilotException(
                    "CONFIGURED_LOGIC_ASSET_ROLE_UNKNOWN",
                    FailureKind.Validation,
                    $"Asset role '{role}' is not declared by the Logic Module.");
            }

            if (command.AssetId == Guid.Empty)
            {
                throw new WellSiteAutoPilotException(
                    FailureCodes.ValidationFailed,
                    FailureKind.Validation,
                    $"Asset binding for role '{role}' requires an Asset ID.");
            }

            if (!uniqueBindings.Add($"{role}:{command.AssetId:D}"))
            {
                throw new WellSiteAutoPilotException(
                    "CONFIGURED_LOGIC_ASSET_BINDING_DUPLICATE",
                    FailureKind.Validation,
                    $"Asset '{command.AssetId}' is bound more than once to role '{role}'.");
            }

            ValidateParameterObject(command.ParameterOverridesJson);

            var asset = assetsById.GetValueOrDefault(command.AssetId);
            if (asset is null || !asset.IsActive || (requiredConnectionId is { } owner && asset.OwnerConnectionId != owner))
            {
                throw new WellSiteAutoPilotException(
                    "CONFIGURED_LOGIC_ASSET_NOT_FOUND",
                    FailureKind.NotFound,
                    $"Asset '{command.AssetId}' was not found or is inactive.");
            }

            if (!string.IsNullOrWhiteSpace(requirement.RequiredAssetTypeKey))
            {
                var assetType = typesById.GetValueOrDefault(asset.AssetTypeId);

                if (assetType is null ||
                    !assetType.IsActive ||
                    !string.Equals(
                        assetType.Key,
                        requirement.RequiredAssetTypeKey,
                        StringComparison.OrdinalIgnoreCase))
                {
                    throw new WellSiteAutoPilotException(
                        "CONFIGURED_LOGIC_ASSET_TYPE_MISMATCH",
                        FailureKind.Validation,
                        $"Asset '{command.AssetId}' does not satisfy role '{role}' type requirement '{requirement.RequiredAssetTypeKey}'.");
                }
            }

            normalized.Add(new ConfiguredLogicAssetBinding(
                role,
                command.AssetId,
                NormalizeJson(command.ParameterOverridesJson)));
        }

        // Each fanned-out run carries exactly one well, so no other role may hold wells alongside the View:
        // a shared well would be in every per-well run at once and each run would block the others.
        var fanOutRole = ConfiguredExecutionSnapshot.ViewFanOutRole(manifest, view);
        if (fanOutRole is not null && normalized.FirstOrDefault(item =>
                !string.Equals(item.Role, fanOutRole.Role, StringComparison.OrdinalIgnoreCase)) is { } extra)
        {
            throw new WellSiteAutoPilotException(
                "CONFIGURED_LOGIC_VIEW_FANOUT_ROLE_CONFLICT",
                FailureKind.Validation,
                $"The View runs this module once per well, so role '{extra.Role}' can't also have wells bound. Bind only the View's role '{fanOutRole.Role}'.");
        }

        foreach (var requirement in manifest.AssetRequirements)
        {
            var count = normalized.Count(
                item => string.Equals(
                    item.Role,
                    requirement.Role,
                    StringComparison.OrdinalIgnoreCase));

            // The View-bound one-well role fans out to one run per current member (the shared rule in
            // ConfiguredExecutionSnapshot.ViewFanOutRole), so the View's member count is not a cardinality
            // violation: only an empty View is rejected. Every other role keeps the exact range check.
            var isFannedOutViewRole = ReferenceEquals(requirement, fanOutRole);
            if (isFannedOutViewRole)
            {
                if (count < 1)
                    throw new WellSiteAutoPilotException(
                        "CONFIGURED_LOGIC_ASSET_CARDINALITY_INVALID",
                        FailureKind.Validation,
                        $"Asset role '{requirement.Role}' requires at least one Asset; the View has none.");
                continue;
            }

            if (count < requirement.MinimumCount || count > requirement.MaximumCount)
            {
                throw new WellSiteAutoPilotException(
                    "CONFIGURED_LOGIC_ASSET_CARDINALITY_INVALID",
                    FailureKind.Validation,
                    $"Asset role '{requirement.Role}' requires between {requirement.MinimumCount} and {requirement.MaximumCount} bindings; {count} were provided.");
            }
        }

        return normalized;
    }

    private static List<ConfiguredLogicDataBinding> ValidateDataBindings(
        LogicModuleManifest manifest,
        IReadOnlyCollection<ConfiguredLogicAssetBinding> assetBindings,
        IReadOnlyCollection<ConfiguredLogicDataBindingCommand> commands)
    {
        if (commands is null)
        {
            throw new WellSiteAutoPilotException(
                FailureCodes.ValidationFailed,
                FailureKind.Validation,
                "Configured Logic data bindings are required.");
        }

        var requirements = manifest.DataRequirements
            .ToDictionary(item => item.Id, StringComparer.OrdinalIgnoreCase);
        var boundRoles = assetBindings.Select(binding => (binding.Role.ToUpperInvariant(), binding.AssetId)).ToHashSet();
        var normalized = new List<ConfiguredLogicDataBinding>(commands.Count);
        var uniqueBindings = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var command in commands)
        {
            var requirementId = RequireText(
                command.RequirementId,
                "Configured Logic data requirement ID is required (up to 128 characters).", 128);

            if (!requirements.TryGetValue(requirementId, out var requirement))
            {
                throw new WellSiteAutoPilotException(
                    "CONFIGURED_LOGIC_DATA_REQUIREMENT_UNKNOWN",
                    FailureKind.Validation,
                    $"Data requirement '{requirementId}' is not declared by the Logic Module.");
            }

            if (command.AssetId == Guid.Empty)
            {
                throw new WellSiteAutoPilotException(
                    FailureCodes.ValidationFailed,
                    FailureKind.Validation,
                    $"Data requirement '{requirementId}' requires an Asset ID.");
            }

            var roleBindingExists = boundRoles.Contains((requirement.AssetRole.ToUpperInvariant(), command.AssetId));

            if (!roleBindingExists)
            {
                throw new WellSiteAutoPilotException(
                    "CONFIGURED_LOGIC_DATA_ASSET_ROLE_MISMATCH",
                    FailureKind.Validation,
                    $"Data requirement '{requirementId}' must bind to an Asset in role '{requirement.AssetRole}'.");
            }

            var providerId = RequireText(
                command.ProviderId,
                $"Provider ID for data requirement '{requirementId}' is required.");
            var providerAssetExternalId = RequireText(
                command.ProviderAssetExternalId,
                $"Provider Asset ID for data requirement '{requirementId}' is required (up to 512 characters).", 512);

            ValidateJson(
                command.ProviderMappingJson,
                $"Provider mapping for data requirement '{requirementId}' must be valid JSON.");

            if (!uniqueBindings.Add($"{requirementId}:{command.AssetId:D}"))
            {
                throw new WellSiteAutoPilotException(
                    "CONFIGURED_LOGIC_DATA_BINDING_DUPLICATE",
                    FailureKind.Validation,
                    $"Data requirement '{requirementId}' is bound more than once for Asset '{command.AssetId}'.");
            }

            normalized.Add(new ConfiguredLogicDataBinding(
                requirementId,
                command.AssetId,
                providerId,
                providerAssetExternalId,
                NormalizeJson(command.ProviderMappingJson)));
        }

        foreach (var requirement in manifest.DataRequirements)
        {
            var requiredAssets = assetBindings
                .Where(item => string.Equals(
                    item.Role,
                    requirement.AssetRole,
                    StringComparison.OrdinalIgnoreCase))
                .Select(item => item.AssetId)
                .ToArray();

            foreach (var assetId in requiredAssets)
            {
                if (!uniqueBindings.Contains($"{requirement.Id}:{assetId:D}"))
                {
                    throw new WellSiteAutoPilotException(
                        "CONFIGURED_LOGIC_DATA_BINDING_MISSING",
                        FailureKind.Validation,
                        $"Data requirement '{requirement.Id}' has no provider binding for Asset '{assetId}'.");
                }
            }
        }

        return normalized;
    }

    private static ConfiguredLogicSchedule? ValidateSchedule(
        LogicModuleManifest manifest,
        ConfiguredLogicScheduleCommand? command)
    {
        if (command is null)
        {
            return null;
        }

        if (manifest.ExecutionProfile != ExecutionProfile.ScheduledOneShot)
        {
            throw new WellSiteAutoPilotException(
                "CONFIGURED_LOGIC_SCHEDULE_PROFILE_INVALID",
                FailureKind.Validation,
                "A cadence schedule can only be assigned to a ScheduledOneShot Logic Module.");
        }

        if (command.CadenceSeconds <= 0)
        {
            throw new WellSiteAutoPilotException(
                "CONFIGURED_LOGIC_SCHEDULE_CADENCE_INVALID",
                FailureKind.Validation,
                "Schedule cadence must be greater than zero seconds.");
        }

        var timeZoneId = RequireText(
            command.TimeZoneId,
            "Schedule timezone is required.");

        try
        {
            _ = TimeZoneInfo.FindSystemTimeZoneById(timeZoneId);
        }
        catch (TimeZoneNotFoundException exception)
        {
            throw new WellSiteAutoPilotException(
                "CONFIGURED_LOGIC_SCHEDULE_TIMEZONE_INVALID",
                FailureKind.Validation,
                $"Schedule timezone '{timeZoneId}' is not recognized.",
                innerException: exception);
        }
        catch (InvalidTimeZoneException exception)
        {
            throw new WellSiteAutoPilotException(
                "CONFIGURED_LOGIC_SCHEDULE_TIMEZONE_INVALID",
                FailureKind.Validation,
                $"Schedule timezone '{timeZoneId}' is invalid.",
                innerException: exception);
        }

        var recurrence = ConfiguredLogicRecurrence.From(command.Every, command.Unit, command.SkipMissingMonthDay);
        var schedule = new ConfiguredLogicSchedule(command.Enabled, command.CadenceSeconds,
            command.StartAtUtc.ToUniversalTime(), timeZoneId)
            { Recurrence = recurrence, EndAtUtc = command.EndAtUtc?.ToUniversalTime() };
        WellSiteAutoPilot.Application.Scheduling.ScheduleOccurrences.Validate(schedule);
        return schedule;
    }


    private async Task<InstalledLogicModule> GetInstalledModuleAsync(
        string moduleId,
        string version,
        CancellationToken cancellationToken) =>
        await moduleCatalogRepository.GetAsync(
            moduleId,
            version,
            cancellationToken) ??
        throw new WellSiteAutoPilotException(
            "CONFIGURED_LOGIC_MODULE_NOT_INSTALLED",
            FailureKind.DependencyUnavailable,
            $"Logic Module '{moduleId}' version '{version}' is not installed.");

    private static void EnsureModuleEnabled(InstalledLogicModule installedModule)
    {
        if (!installedModule.IsEnabled)
        {
            throw new WellSiteAutoPilotException(
                "CONFIGURED_LOGIC_MODULE_NOT_TRUSTED",
                FailureKind.DependencyUnavailable,
                $"Logic Module '{installedModule.ModuleId}' version '{installedModule.Version}' is not trusted and enabled.");
        }
    }

    private static void EnsureManifestMatchesInstalled(
        string requestedManifestJson,
        InstalledLogicModule installedModule)
    {
        if (!string.Equals(
                NormalizeJson(requestedManifestJson),
                NormalizeJson(installedModule.ManifestJson),
                StringComparison.Ordinal))
        {
            throw new WellSiteAutoPilotException(
                "CONFIGURED_LOGIC_MODULE_MANIFEST_MISMATCH",
                FailureKind.Conflict,
                $"Configured Logic manifest does not match installed Logic Module '{installedModule.ModuleId}' version '{installedModule.Version}'.");
        }
    }

    private static ConfiguredLogicRevision GetRequiredRevision(
        ConfiguredLogicDefinition configuredLogic,
        Guid revisionId) =>
        configuredLogic.Revisions.SingleOrDefault(item => item.Id == revisionId) ??
        throw new WellSiteAutoPilotException(
            "CONFIGURED_LOGIC_REVISION_NOT_FOUND",
            FailureKind.NotFound,
            "The requested Configured Logic revision was not found.");

    internal static LogicModuleManifest DeserializeAndValidateManifest(string json)
    {
        ValidateJson(json, "Logic Module manifest must be valid JSON.");

        LogicModuleManifest manifest;

        try
        {
            using var document = JsonDocument.Parse(json);
            LogicModuleManifestReader.ValidateUniqueFields(document.RootElement);
            manifest = JsonSerializer.Deserialize<LogicModuleManifest>(
                json,
                ManifestSerializerOptions) ??
                throw new JsonException("Logic Module manifest was empty.");
        }
        catch (JsonException exception)
        {
            throw new WellSiteAutoPilotException(
                FailureCodes.ValidationFailed,
                FailureKind.Validation,
                "Logic Module manifest could not be deserialized.",
                innerException: exception);
        }

        LogicModuleManifestValidator.Validate(manifest);
        return manifest;
    }

    private static string RequireText(string value, string message, int maximumLength = 256)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Trim().Length > maximumLength)
        {
            throw new WellSiteAutoPilotException(
                FailureCodes.ValidationFailed,
                FailureKind.Validation,
                message);
        }

        return value.Trim();
    }

    private static void ValidateJson(string json, string message)
    {
        if (string.IsNullOrWhiteSpace(json) || json.Length > 65536 ||
            global::System.Text.Encoding.UTF8.GetByteCount(json) > 65536)
        {
            throw new WellSiteAutoPilotException(
                FailureCodes.ValidationFailed,
                FailureKind.Validation,
                message);
        }

        try
        {
            using var document = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 32 });
            if (HasDuplicateProperties(document.RootElement))
                throw new JsonException("JSON is oversized or contains duplicate property names.");
        }
        catch (JsonException exception)
        {
            throw new WellSiteAutoPilotException(
                FailureCodes.ValidationFailed,
                FailureKind.Validation,
                message,
                innerException: exception);
        }
    }

    private static void ValidateParameterObject(string json)
    {
        ValidateJson(json, "Parameters and overrides require a bounded JSON object with unique property names.");
        using var document = JsonDocument.Parse(json);
        if (document.RootElement.ValueKind != JsonValueKind.Object)
            throw new WellSiteAutoPilotException(FailureCodes.ValidationFailed,
                FailureKind.Validation, "Parameters and overrides must be JSON objects.");
    }

    private static bool HasDuplicateProperties(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var property in element.EnumerateObject())
                if (!names.Add(property.Name) || HasDuplicateProperties(property.Value)) return true;
        }
        else if (element.ValueKind == JsonValueKind.Array)
            foreach (var item in element.EnumerateArray())
                if (HasDuplicateProperties(item)) return true;
        return false;
    }

    private static string NormalizeJson(string json)
    {
        using var document = JsonDocument.Parse(json);
        return JsonSerializer.Serialize(document.RootElement);
    }

    private static JsonSerializerOptions CreateManifestSerializerOptions()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        options.Converters.Add(new JsonStringEnumConverter());
        return options;
    }
}
