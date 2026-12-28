using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using System.Text.RegularExpressions;
using WellSiteAutoPilot.Domain.Logic;
using WellSiteAutoPilot.Failures;
using WellSiteAutoPilot.Integration.Contracts.Providers;

namespace WellSiteAutoPilot.Application.Logic;

public static partial class LogicModuleManifestValidator
{
    /// <param name="allowEmptyPorts">Authoring drafts may declare zero inputs/outputs while being built; executable modules may not.</param>
    public static void Validate(LogicModuleManifest manifest, bool allowEmptyPorts = false)
    {
        ArgumentNullException.ThrowIfNull(manifest);

        if (manifest.AssetRequirements is null || manifest.DataRequirements is null ||
            manifest.CommandRequirements is null || manifest.AssetRequirements.Any(item => item is null) ||
            manifest.DataRequirements.Any(item => item is null) || manifest.CommandRequirements.Any(item => item is null))
        {
            Fail("MODULE_MANIFEST_INVALID", "Module requirements must be arrays without null entries.");
        }
        if (!Enum.IsDefined(manifest.Runtime) || !Enum.IsDefined(manifest.ExecutionProfile))
        {
            Fail("MODULE_MANIFEST_INVALID", "The module runtime or execution profile is unsupported.");
        }

        if (manifest.ManifestVersion is not (1 or 2 or 3))
        {
            Fail(
                "MODULE_MANIFEST_VERSION_UNSUPPORTED",
                "Only Logic Module manifest versions 1, 2 and 3 are supported.");
        }

        RequireIdentifier(manifest.ModuleId, "Module ID");
        if (manifest.RequiredAdapterKey is { } adapterKey) RequireIdentifier(adapterKey, "Required adapter key");
        RequireText(manifest.DisplayName, "Display name");
        RequireText(manifest.Publisher, "Publisher");
        RequireText(manifest.EntryPoint, "Entry point");

        if (manifest.DisplayName.Length > 256 || manifest.Publisher.Length > 256 || manifest.Version?.Length > 64)
        {
            Fail("MODULE_MANIFEST_INVALID", "Module names/publishers must not exceed 256 characters and versions must not exceed 64 characters.");
        }

        if (!LogicModuleSemanticVersion.TryParse(manifest.Version, out _))
        {
            Fail(
                "MODULE_VERSION_INVALID",
                "Logic Module version must use semantic versioning.");
        }

        if (!LogicModuleSemanticVersion.TryParse(manifest.MinimumSdkVersion, out _))
        {
            Fail(
                "MODULE_SDK_VERSION_INVALID",
                "Minimum SDK version must use semantic versioning.");
        }

        if (manifest.AssetRequirements.Count == 0)
        {
            Fail(
                "MODULE_ASSET_REQUIREMENTS_EMPTY",
                "A Logic Module must declare at least one asset requirement.");
        }

        ValidateAssetRequirements(manifest.AssetRequirements);
        ValidateDataRequirements(manifest.AssetRequirements, manifest.DataRequirements);
        ValidateCommandRequirements(manifest.AssetRequirements, manifest.CommandRequirements);
        ValidateDescription(manifest.Description);
        ValidateStructuredContract(manifest, allowEmptyPorts);
        ValidateProviderDependencies(manifest);
    }

    /// <summary>Most provider roles one module can declare.</summary>
    public const int MaximumProviderDependencies = 8;

    private static void ValidateProviderDependencies(LogicModuleManifest manifest)
    {
        var dependencies = manifest.ProviderDependencies;
        if (manifest.ManifestVersion != 3)
        {
            if (dependencies is not null) Fail("MODULE_CONTRACT_INVALID", "Provider dependencies require manifest version 3.");
            return;
        }

        if (manifest.RequiredAdapterKey is not null)
            Fail("MODULE_CONTRACT_INVALID", "Manifest version 3 declares providers as dependencies, not a required adapter key.");
        if (dependencies is null || dependencies.Count is < 1 or > MaximumProviderDependencies || dependencies.Any(d => d is null))
            Fail("MODULE_PROVIDER_DEPENDENCY_INVALID", $"Provider dependencies must list 1-{MaximumProviderDependencies} roles.");

        var roles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var dependency in dependencies!)
        {
            RequireIdentifier(dependency.Role, "Provider role");
            RequireIdentifier(dependency.AdapterKey, "Provider adapter key");
            if (!Enum.IsDefined(dependency.Kind))
                Fail("MODULE_PROVIDER_DEPENDENCY_INVALID", $"Provider role '{dependency.Role}' has an unsupported kind.");
            if (!roles.Add(dependency.Role))
                Fail("MODULE_PROVIDER_ROLE_DUPLICATE", $"Provider role '{dependency.Role}' is declared more than once.");
            if (dependency.Functions is { Count: > 0 } functions)
            {
                if (dependency.Kind != LogicProviderDependencyKind.Calculation || functions.Count > 32 ||
                    functions.Any(f => f is null) || !functions.All(f => Identifier().IsMatch(f)) ||
                    functions.Distinct(StringComparer.OrdinalIgnoreCase).Count() != functions.Count)
                    Fail("MODULE_PROVIDER_DEPENDENCY_INVALID", $"Provider role '{dependency.Role}' declares invalid functions.");
            }
        }
    }

    private static void ValidateStructuredContract(LogicModuleManifest manifest, bool allowEmptyPorts)
    {
        if (manifest.ManifestVersion == 1)
        {
            // A rules module may read a daily, well-test, setpoint, alarm or attribute value by capability alone; every other
            // declaration is structured.
            if (manifest.OutputRequirements is not null || manifest.DataRequirements.Any(r =>
                r.ValueSchema is not null ||
                r.RequiredCapability is not null && !AdapterReadRules.IsDeclaredByCapability(r.RequiredCapability)))
                Fail("MODULE_CONTRACT_INVALID", "Structured declarations require manifest version 2.");
            return;
        }
        if (!LogicModuleSemanticVersion.TryParse("1.2.0", out var structuredSdk) ||
            !LogicModuleSemanticVersion.TryParse(manifest.MinimumSdkVersion, out var minimumSdk) ||
            minimumSdk!.CompareTo(structuredSdk) < 0)
            Fail("MODULE_CONTRACT_INVALID", "Structured modules require SDK 1.2.0 or later.");
        var minimumPorts = allowEmptyPorts ? 0 : 1;
        if (manifest.Runtime != LogicRuntimeKind.DotNet || manifest.DataRequirements.Count < minimumPorts ||
            manifest.DataRequirements.Count > 64 ||
            manifest.OutputRequirements is null || manifest.OutputRequirements.Count < minimumPorts ||
            manifest.OutputRequirements.Count > 64)
            Fail("MODULE_CONTRACT_INVALID", "Structured modules require .NET, 1-64 inputs and 1-64 outputs.");
        foreach (var input in manifest.DataRequirements)
        {
            if (input.ValueSchema is null || string.IsNullOrWhiteSpace(input.RequiredCapability))
                Fail("MODULE_CONTRACT_INVALID", "Each structured input requires a schema and provider capability.");
            RequireIdentifier(input.RequiredCapability!, "Required capability");
            ValidateSchemaIdentity(input.ValueSchema!);
        }
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var output in manifest.OutputRequirements!)
        {
            if (output is null || output.ValueSchema is null)
                Fail("MODULE_CONTRACT_INVALID", "Output declarations cannot be null or omit their schema.");
            RequireIdentifier(output!.Id, "Output ID");
            RequireIdentifier(output.Quantity, "Output quantity");
            if (!ids.Add(output.Id)) Fail("MODULE_OUTPUT_DUPLICATE", "Output IDs must be unique.");
            ValidateSchemaIdentity(output.ValueSchema);
        }
        var schemas = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        foreach (var declared in manifest.DataRequirements.Select(r => r.ValueSchema!)
            .Concat(manifest.OutputRequirements!.Select(r => r.ValueSchema)))
        {
            if (schemas.TryGetValue(declared.SchemaId, out var existing) && !JsonElement.DeepEquals(existing, declared.Schema))
                Fail("MODULE_VALUE_SCHEMA_INVALID", "One schema identity cannot describe conflicting shapes.");
            schemas[declared.SchemaId] = declared.Schema;
        }
    }

    private static void ValidateSchemaIdentity(LogicValueSchema schema)
    {
        if (string.IsNullOrWhiteSpace(schema.SchemaId) || schema.SchemaId.Length > 128 ||
            schema.SchemaId.Any(char.IsControl) || schema.Schema.ValueKind != JsonValueKind.Object ||
            !schema.Schema.TryGetProperty("type", out var type) || type.ValueKind != JsonValueKind.String)
            Fail("MODULE_VALUE_SCHEMA_INVALID", "A value schema requires an identity and explicit root type.");
    }

    public static Task ValidateSchemasAsync(LogicModuleManifest manifest, CancellationToken cancellationToken = default) =>
        ValidateSchemasAsync(manifest, allowEmptyPorts: false, cancellationToken);

    public static async Task ValidateSchemasAsync(LogicModuleManifest manifest, bool allowEmptyPorts,
        CancellationToken cancellationToken = default)
    {
        Validate(manifest, allowEmptyPorts);
        await ValidateParameterSchemaAsync(manifest, cancellationToken);
        if (manifest.ManifestVersion < 2) return;
        foreach (var schema in manifest.DataRequirements.Select(r => r.ValueSchema!)
            .Concat(manifest.OutputRequirements!.Select(r => r.ValueSchema)))
        {
            cancellationToken.ThrowIfCancellationRequested();
            try { await StructuredValueValidation.ValidateDefinitionAsync(schema.Schema, cancellationToken); }
            catch (WellSiteAutoPilotException error) when (error.Kind == FailureKind.Validation)
            {
                throw new WellSiteAutoPilotException("MODULE_VALUE_SCHEMA_INVALID", FailureKind.Validation,
                    "The module value schema is malformed, unsupported or too large.", innerException: error);
            }
        }
    }

    /// <summary>Longest module description accepted; it is shown in lists and cards.</summary>
    public const int MaximumDescriptionLength = 500;

    /// <summary>
    /// Checks the optional settings schema with the same rules Asset Type schemas use, so one
    /// supported subset exists across the product. Absent or null means "no settings".
    /// </summary>
    public static async Task ValidateParameterSchemaAsync(
        LogicModuleManifest manifest, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        if (manifest.ParameterSchema is not { } schema || schema.ValueKind == JsonValueKind.Null)
        {
            return;
        }

        if (schema.ValueKind != JsonValueKind.Object)
        {
            Fail("MODULE_PARAMETER_SCHEMA_INVALID", "The module settings schema must be a JSON object.");
        }

        try
        {
            await WellSiteAutoPilot.Application.Assets.AssetAttributeSchemaValidator.ValidateDefinitionAsync(
                schema.GetRawText(), cancellationToken);
        }
        catch (WellSiteAutoPilotException exception) when (exception.Kind == FailureKind.Validation)
        {
            throw new WellSiteAutoPilotException(
                "MODULE_PARAMETER_SCHEMA_INVALID",
                FailureKind.Validation,
                "The module settings schema is malformed or uses unsupported features.",
                innerException: exception);
        }
    }

    /// <summary>
    /// Checks saved settings against the module's schema. A module without a schema accepts any
    /// JSON object, so modules installed before schemas existed behave exactly as before.
    /// </summary>
    public static async Task ValidateParametersAsync(
        LogicModuleManifest manifest, string parametersJson, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        if (manifest.ParameterSchema is not { } schema ||
            schema.ValueKind != JsonValueKind.Object)
        {
            return;
        }

        try
        {
            await WellSiteAutoPilot.Application.Assets.AssetAttributeSchemaValidator.ValidateValuesAsync(
                schema.GetRawText(), parametersJson, cancellationToken);
        }
        catch (WellSiteAutoPilotException exception) when (
            exception.Code == "ASSET_ATTRIBUTE_VALUES_INVALID")
        {
            throw new WellSiteAutoPilotException(
                "CONFIGURED_LOGIC_PARAMETERS_INVALID",
                FailureKind.Validation,
                "The settings do not match what this module accepts.",
                innerException: exception);
        }
        catch (WellSiteAutoPilotException exception) when (
            exception.Code == "ASSET_ATTRIBUTE_SCHEMA_INVALID")
        {
            throw new WellSiteAutoPilotException(
                "MODULE_PARAMETER_SCHEMA_INVALID",
                FailureKind.Validation,
                "The module settings schema is malformed or uses unsupported features.",
                innerException: exception);
        }
    }

    private static void ValidateDescription(string? description)
    {
        if (description is null)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(description) || description.Length > MaximumDescriptionLength)
        {
            Fail(
                "MODULE_DESCRIPTION_INVALID",
                $"A module description must be between 1 and {MaximumDescriptionLength} characters.");
        }
    }

    private static void ValidateAssetRequirements(
        IReadOnlyCollection<LogicAssetRequirement> requirements)
    {
        var roles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var requirement in requirements)
        {
            RequireIdentifier(requirement.Role, "Asset role");

            if (!roles.Add(requirement.Role))
            {
                Fail(
                    "MODULE_ASSET_ROLE_DUPLICATE",
                    $"Asset role '{requirement.Role}' is declared more than once.");
            }

            if (requirement.MinimumCount < 0 ||
                requirement.MaximumCount < 1 ||
                requirement.MaximumCount < requirement.MinimumCount)
            {
                Fail(
                    "MODULE_ASSET_CARDINALITY_INVALID",
                    $"Asset role '{requirement.Role}' has invalid cardinality.");
            }

            if (requirement.RequiredTraits is null)
            {
                Fail("MODULE_MANIFEST_INVALID", "Asset requirement traits must be an array.");
            }
            foreach (var trait in requirement.RequiredTraits!)
            {
                RequireIdentifier(trait, $"Trait for role '{requirement.Role}'");
            }
        }
    }

    private static void ValidateDataRequirements(
        IReadOnlyCollection<LogicAssetRequirement> assetRequirements,
        IReadOnlyCollection<LogicDataRequirement> requirements)
    {
        var roles = assetRequirements
            .Select(item => item.Role)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var requirement in requirements)
        {
            RequireIdentifier(requirement.Id, "Data requirement ID");
            RequireIdentifier(requirement.AssetRole, "Data requirement asset role");
            if (requirement.RequiredCapability == AdapterReadRules.EngineeringSetpointCapability)
                RequireSetpointQuantity(requirement);
            else
                RequireQuantity(requirement.Quantity);

            if (!ids.Add(requirement.Id))
            {
                Fail(
                    "MODULE_DATA_REQUIREMENT_DUPLICATE",
                    $"Data requirement '{requirement.Id}' is declared more than once.");
            }

            if (!roles.Contains(requirement.AssetRole))
            {
                Fail(
                    "MODULE_DATA_ROLE_UNKNOWN",
                    $"Data requirement '{requirement.Id}' references unknown asset role '{requirement.AssetRole}'.");
            }

            if (requirement.Access is not ("Current" or "History"))
            {
                Fail(
                    "MODULE_DATA_ACCESS_INVALID",
                    $"Data requirement '{requirement.Id}' must use Current or History access.");
            }

            if (requirement.Access == "History"
                    ? !HistoryAggregation.IsValidDeclaration(requirement.WindowMinutes, requirement.Aggregation,
                        requirement.MinimumSamples, requirement.MinimumCoveragePercent, requirement.WindowMinutesFrom, requirement.Where,
                        requirement.WindowSettingUnit)
                    : requirement.WindowMinutes is not null || requirement.Aggregation is not null ||
                      requirement.MinimumSamples is not null || requirement.MinimumCoveragePercent is not null ||
                      requirement.WindowMinutesFrom is not null || requirement.Where is not null || requirement.WindowSettingUnit is not null)
            {
                Fail(
                    "MODULE_DATA_HISTORY_INVALID",
                    $"Data requirement '{requirement.Id}' needs a window of {HistoryAggregation.MinimumWindowMinutes} to {HistoryAggregation.MaximumWindowMinutes} minutes (or the setting that chooses it, in {string.Join(" or ", HistoryAggregation.WindowSettingUnits.Keys)}) and an aggregation ({string.Join(", ", HistoryAggregation.Aggregations)}) when it reads History, optionally a minimum of 1 to {HistoryPaging.MaximumSamples} samples and 1 to 100 percent coverage, a true or false filter only with {string.Join(", ", HistoryAggregation.FilterableAggregations)}, and none of these when it reads Current.");
            }

            if (requirement.Values is { } values && (requirement.Access != "Current" || values.Count is 0 or > 32 ||
                values.Any(value => string.IsNullOrWhiteSpace(value) || value.Length > 64) ||
                values.Distinct(StringComparer.Ordinal).Count() != values.Count))
            {
                Fail(
                    "MODULE_DATA_ENUM_INVALID",
                    $"Data requirement '{requirement.Id}' is an enum read as Current with 1 to 32 different values of up to 64 characters.");
            }

            if (requirement.MaximumAgeSeconds is <= 0)
            {
                Fail(
                    "MODULE_DATA_MAX_AGE_INVALID",
                    $"Data requirement '{requirement.Id}' maximum age must be greater than zero.");
            }

            // A setpoint carries no timestamp, so it is stamped when read and any age limit would always pass.
            if (requirement.MaximumAgeSeconds is not null && requirement.RequiredCapability == AdapterReadRules.EngineeringSetpointCapability)
            {
                Fail(
                    "MODULE_DATA_MAX_AGE_UNVERIFIABLE",
                    $"Data requirement '{requirement.Id}' reads a setpoint, which has no source time, so it cannot declare a maximum age.");
            }

            // An asset attribute is text the provider records about the asset: the module lists the values it handles, and it has
            // neither a unit nor a source time of its own, so an age limit would always pass.
            if (requirement.RequiredCapability == AdapterReadRules.AssetAttributeCapability &&
                (requirement.Values is null || requirement.Access != "Current" || requirement.CanonicalUnit is not null ||
                 requirement.MaximumAgeSeconds is not null))
            {
                Fail(
                    "MODULE_DATA_ATTRIBUTE_INVALID",
                    $"Data requirement '{requirement.Id}' reads an asset attribute, so it is read as Current, lists the values the module handles, and declares no unit or maximum age.");
            }

            // A setpoint has no catalogue unit to fall back on: ForeSite states the unit with the element itself.
            if (requirement.RequiredCapability == AdapterReadRules.EngineeringSetpointCapability && string.IsNullOrWhiteSpace(requirement.CanonicalUnit))
            {
                Fail(
                    "MODULE_DATA_SETPOINT_UNIT_REQUIRED",
                    $"Data requirement '{requirement.Id}' reads a setpoint and must declare the unit its element is expected to report.");
            }
        }
    }

    private static void ValidateCommandRequirements(
        IReadOnlyCollection<LogicAssetRequirement> assetRequirements,
        IReadOnlyCollection<LogicCommandRequirement> requirements)
    {
        var roles = assetRequirements
            .Select(item => item.Role)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var requirement in requirements)
        {
            RequireIdentifier(requirement.Id, "Command requirement ID");
            RequireIdentifier(requirement.AssetRole, "Command requirement asset role");
            RequireIdentifier(requirement.Command, "Command");

            if (!ids.Add(requirement.Id))
            {
                Fail(
                    "MODULE_COMMAND_REQUIREMENT_DUPLICATE",
                    $"Command requirement '{requirement.Id}' is declared more than once.");
            }

            if (!roles.Contains(requirement.AssetRole))
            {
                Fail(
                    "MODULE_COMMAND_ROLE_UNKNOWN",
                    $"Command requirement '{requirement.Id}' references unknown asset role '{requirement.AssetRole}'.");
            }
        }
    }

    // A quantity may be namespaced ("Namespace:Name"); each part is an identifier. A setpoint quantity (its own, more
    // specific shape, with an optional ordinal) is validated separately by RequireSetpointQuantity.
    private static void RequireQuantity(string value)
    {
        RequireText(value, "Quantity");
        foreach (var part in value.Split(':'))
            RequireIdentifier(part, "Quantity");
        if (value.Count(c => c == ':') > 1)
            Fail("MODULE_IDENTIFIER_INVALID", "Quantity contains unsupported characters.");
    }

    // "Group:Element" or "Group#Ordinal:Element": the group, element and the asset-compatibility check / live preview
    // confirm the rest (existence, writability, range) against the real asset, not here.
    private static void RequireSetpointQuantity(LogicDataRequirement requirement)
    {
        RequireText(requirement.Quantity, "Quantity");
        if (!SetpointQuantity.IsValid(requirement.Quantity))
        {
            Fail(
                "MODULE_DATA_SETPOINT_QUANTITY_INVALID",
                $"Data requirement '{requirement.Id}' must declare a setpoint quantity as \"Group:Element\" or \"Group#Ordinal:Element\".");
        }
    }

    private static void RequireIdentifier(string value, string name)
    {
        RequireText(value, name);

        if (!Identifier().IsMatch(value))
        {
            Fail(
                "MODULE_IDENTIFIER_INVALID",
                $"{name} contains unsupported characters.");
        }
    }

    private static void RequireText(string value, string name)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            Fail(
                FailureCodes.ValidationFailed,
                $"{name} is required.");
        }
    }

    [DoesNotReturn]
    private static void Fail(string code, string detail) =>
        throw new WellSiteAutoPilotException(
            code,
            FailureKind.Validation,
            detail);

    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9._-]{0,127}$", RegexOptions.CultureInvariant)]
    private static partial Regex Identifier();

}
