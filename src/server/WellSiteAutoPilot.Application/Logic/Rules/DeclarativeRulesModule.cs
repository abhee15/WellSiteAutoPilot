using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using WellSiteAutoPilot.Domain.Logic;
using WellSiteAutoPilot.Failures;
using WellSiteAutoPilot.ModuleSdk;
using WellSiteAutoPilot.ModuleSdk.Rules;

namespace WellSiteAutoPilot.Application.Logic.Rules;

/// <summary>
/// Runs a rules definition as a module. Preview and the worker both go through this class, so what an author tests
/// is what runs. Each input is read by its quantity name; settings come from the configured parameters, then the
/// asset's own overrides.
/// </summary>
public sealed class DeclarativeRulesModule : ILogicModuleV1
{
    public const string PayloadPath = "payload/definition.json";

    /// <summary>
    /// A configured logic revision may bind its single asset role to a batch of up to this many assets (e.g. all
    /// AEBEAM wells in a system); the engine still executes the module once per asset, independently.
    /// </summary>
    public const int MaximumBatchAssetCount = 500;

    private readonly LogicModuleManifest _manifest;

    private DeclarativeRulesModule(LogicModuleManifest manifest, RulesDefinition definition)
    {
        _manifest = manifest;
        Definition = definition;
        Identity = new(manifest.ModuleId, manifest.Version);
        Shape = ShapeOf(manifest, definition);
    }

    public LogicModuleIdentity Identity { get; }
    public RulesDefinition Definition { get; }

    /// <summary>The module as the SDK's rules host runs it: the definition bound to the interpreter, and the manifest's inputs.</summary>
    public RulesModuleShape Shape { get; }
    public IReadOnlyCollection<LogicDataRequirement> Inputs => _manifest.DataRequirements;

    /// <summary>The module runs rules: one decision (<see cref="RulesDefinition.EntryPoint"/>) or several (<see cref="RulesDefinition.DecisionsEntryPoint"/>).</summary>
    public static bool UsesEntryPoint(LogicModuleManifest manifest) =>
        manifest.EntryPoint is RulesDefinition.EntryPoint or RulesDefinition.DecisionsEntryPoint;

    public static async Task<DeclarativeRulesModule> ReadAsync(LogicModuleManifest manifest, Stream definition,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        ArgumentNullException.ThrowIfNull(definition);
        if (!UsesEntryPoint(manifest))
            Fail("MODULE_DECLARATIVE_VERSION_UNSUPPORTED", "The declarative evaluator version is unsupported.");

        if (manifest.ManifestVersion != 1 || manifest.Runtime != LogicRuntimeKind.DotNet ||
            manifest.ExecutionProfile != ExecutionProfile.ScheduledOneShot ||
            manifest.AssetRequirements.Count != 1 ||
            manifest.AssetRequirements.Single() is not { MinimumCount: 1 } assetRequirement ||
            assetRequirement.MaximumCount is < 1 or > MaximumBatchAssetCount ||
            manifest.DataRequirements.Count == 0 ||
            manifest.DataRequirements.Any(input => input is not { Access: "Current" or "History" } ||
                !input.IsEnum && input.CanonicalUnit is not { Length: > 0 }) ||
            manifest.CommandRequirements.Any(command => string.IsNullOrWhiteSpace(command.Command)) ||
            manifest.ParameterSchema is not { ValueKind: JsonValueKind.Object })
            Fail("MODULE_DECLARATIVE_CONTRACT_INVALID",
                "A rules module requires one batched asset role (minimum 1), current or history inputs with units, and a settings schema.");

        var names = manifest.DataRequirements.Select(input => input.Name).ToArray();
        if (names.Distinct(StringComparer.Ordinal).Count() != names.Length ||
            manifest.DataRequirements.Select(input => input.AssetRole).Distinct(StringComparer.OrdinalIgnoreCase).Count() != 1)
            Fail("MODULE_DECLARATIVE_CONTRACT_INVALID", "Each input needs its own name on the same asset.");

        using var reader = new StreamReader(definition, leaveOpen: true);
        var json = await reader.ReadToEndAsync(cancellationToken);
        RulesDefinition parsed;
        try
        {
            parsed = RulesDefinition.Parse(json);
        }
        catch (RuleExpressionException ex)
        {
            throw new WellSiteAutoPilotException("MODULE_DECLARATIVE_CONTRACT_INVALID", FailureKind.Validation, ex.Message);
        }

        // The entry point says how many decisions the module makes, so a reviewer reading the manifest sees what runs.
        if (!string.Equals(parsed.ModuleEntryPoint, manifest.EntryPoint, StringComparison.Ordinal))
            Fail("MODULE_DECLARATIVE_CONTRACT_INVALID", parsed.HasDecisions
                ? "A definition with decisions runs under the " + RulesDefinition.DecisionsEntryPoint + " entry point."
                : "A definition without decisions runs under the " + RulesDefinition.EntryPoint + " entry point.");

        // The package says which SDK it needs, so a worker too old for what the definition uses refuses it before running.
        if (!LogicModuleSemanticVersion.TryParse(parsed.MinimumSdkVersion, out var needed) ||
            !LogicModuleSemanticVersion.TryParse(manifest.MinimumSdkVersion, out var declared) ||
            declared!.CompareTo(needed) < 0)
            Fail("MODULE_DECLARATIVE_CONTRACT_INVALID",
                "This definition needs module SDK " + parsed.MinimumSdkVersion + " or later; the package declares " + manifest.MinimumSdkVersion + ".");

        var issues = RulesEngine.Validate(parsed, manifest.DataRequirements.Select(RulesInput.From).ToArray())
            .Concat(RulesEngine.ValidateRequirements(parsed, manifest.DataRequirements)).ToArray();
        if (issues.Length != 0)
            Fail("MODULE_DECLARATIVE_CONTRACT_INVALID", issues[0].Message);

        if (parsed.Rules.SelectMany(rule => rule.Recommendations).Any(recommend => !string.IsNullOrWhiteSpace(recommend.Command) &&
                !manifest.CommandRequirements.Any(command => string.Equals(command.Command, recommend.Command!.Trim(), StringComparison.Ordinal) &&
                    string.Equals(command.Quantity, recommend.Setpoint.Trim(), StringComparison.Ordinal) &&
                    string.Equals(command.CanonicalUnit, string.IsNullOrWhiteSpace(recommend.Unit) ? null : recommend.Unit.Trim(), StringComparison.Ordinal))))
            Fail("MODULE_DECLARATIVE_CONTRACT_INVALID", "A rule sends a command the module does not declare.");
        await LogicModuleManifestValidator.ValidateParametersAsync(manifest, "{}", cancellationToken);
        return new(manifest, parsed);
    }

    public async ValueTask<LogicModuleExecutionResult> ExecuteAsync(
        LogicModuleExecutionContext context, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        try
        {
            var run = await RulesModuleHost.RunAsync(Shape, context, new Checks(_manifest), cancellationToken);
            return RulesModuleHost.Result(Shape, run, context.Assets.Single().AssetId);
        }
        catch (RulesModuleException failure)
        {
            throw new WellSiteAutoPilotException(failure.Code, FailureKind.Validation, failure.Message);
        }
    }

    /// <summary>The shape a manifest and definition give a rules module, as the app and a module written from rules both run it.</summary>
    public static RulesModuleShape ShapeOf(LogicModuleManifest manifest, RulesDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        ArgumentNullException.ThrowIfNull(definition);
        return new(new(manifest.ModuleId, manifest.Version), manifest.DataRequirements.First().AssetRole,
            manifest.DataRequirements.Select(input => new RulesModuleInput(input.Id, input.Name, input.Access, input.IsRequired, input.Values))
                .ToArray(),
            RulesProgramBinder.Bind(definition),
            definition.Calculations.Where(calculation => !string.IsNullOrWhiteSpace(calculation.Unit))
                .ToDictionary(calculation => calculation.Id, calculation => calculation.Unit!, StringComparer.Ordinal));
    }

    /// <summary>
    /// What the app checks beyond the module itself: each input against its declared requirement, and the settings against
    /// the module's schema with no name given twice.
    /// </summary>
    private sealed class Checks(LogicModuleManifest manifest) : IRulesModuleChecks
    {
        public void CheckInput(LogicInputValue input, RulesModuleInput declared, DateTimeOffset evaluationTimeUtc) =>
            LogicModuleInputValidation.Validate(input,
                manifest.DataRequirements.First(requirement => requirement.Id == declared.RequirementId), evaluationTimeUtc);

        public async ValueTask CheckSettingsAsync(string settingsJson, CancellationToken cancellationToken)
        {
            await LogicModuleManifestValidator.ValidateParametersAsync(manifest, settingsJson, cancellationToken);
            using var document = JsonDocument.Parse(settingsJson);
            try { LogicModuleManifestReader.ValidateUniqueFields(document.RootElement); }
            catch (JsonException)
            {
                Fail(RulesModuleHost.SettingsInvalid, "The settings contain duplicate names.");
            }
        }
    }

    /// <summary>The settings schema a module manifest needs for this definition: one optional number, bool or enum per setting.</summary>
    public static string ParameterSchemaJson(RulesDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        var properties = new Dictionary<string, Dictionary<string, object>>();
        foreach (var parameter in definition.Parameters)
        {
            var unit = string.IsNullOrWhiteSpace(parameter.Unit) ? string.Empty : " " + parameter.Unit;
            var property = new Dictionary<string, object>();
            var initial = parameter.Optional ? "No default." : null;
            switch (parameter.EffectiveKind)
            {
                case RulesParameter.BoolKind:
                    property["type"] = "boolean";
                    property["description"] = initial ?? $"Default {(parameter.Default is not (null or 0m) ? "true" : "false")}.";
                    break;
                case RulesParameter.EnumKind:
                    property["type"] = "string";
                    property["enum"] = parameter.Values ?? [];
                    property["description"] = initial ?? $"Default {parameter.DefaultValue ?? (parameter.Values is { Count: > 0 } listed ? listed[0] : null)}.";
                    break;
                default:
                    property["type"] = "number";
                    if (parameter.Minimum is { } min) property["minimum"] = min;
                    if (parameter.Maximum is { } max) property["maximum"] = max;
                    var range = parameter.Minimum is { } lo && parameter.Maximum is { } hi ? $" Allowed {lo} to {hi}{unit}." : string.Empty;
                    property["description"] = (initial ?? $"Default {parameter.Default}{unit}.") + range;
                    break;
            }
            properties[parameter.Id] = property;
        }

        return JsonSerializer.Serialize(new Dictionary<string, object>
        {
            ["type"] = "object",
            ["properties"] = properties,
            ["additionalProperties"] = false
        });
    }

    [DoesNotReturn]
    private static void Fail(string code, string detail) =>
        throw new WellSiteAutoPilotException(code, FailureKind.Validation, detail);
}
