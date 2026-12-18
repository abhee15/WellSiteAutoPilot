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
    private readonly string _assetRole;

    private DeclarativeRulesModule(LogicModuleManifest manifest, RulesDefinition definition)
    {
        _manifest = manifest;
        Definition = definition;
        Identity = new(manifest.ModuleId, manifest.Version);
        _assetRole = manifest.DataRequirements.First().AssetRole;
    }

    public LogicModuleIdentity Identity { get; }
    public RulesDefinition Definition { get; }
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
        cancellationToken.ThrowIfCancellationRequested();
        if (context.ModuleIdentity != Identity || context.Assets.Count != 1 ||
            context.Assets.Single().AssetId == Guid.Empty ||
            !string.Equals(context.Assets.Single().Role, _assetRole, StringComparison.OrdinalIgnoreCase))
            Fail("MODULE_DECLARATIVE_CONTEXT_INVALID", "The execution does not match the reviewed asset role and module identity.");

        var asset = context.Assets.Single();
        var values = new Dictionary<string, RuleValue>(StringComparer.Ordinal);
        var emptyHistory = new List<string>();
        foreach (var requirement in _manifest.DataRequirements)
        {
            var matches = context.Inputs.Where(input => input.AssetId == asset.AssetId &&
                string.Equals(input.RequirementId, requirement.Id, StringComparison.OrdinalIgnoreCase)).ToArray();
            // An optional input the run could not read is simply absent, so only hasValue may refer to it.
            if (matches.Length == 0 && !requirement.IsRequired) continue;
            // The host leaves out a required History input only when its window held no samples; the run is then held, not failed.
            if (matches.Length == 0 && requirement.Access == "History")
            {
                emptyHistory.Add(requirement.Name);
                continue;
            }
            if (matches.Length != 1)
                Fail("MODULE_DECLARATIVE_INPUT_UNAVAILABLE", "A required input is unavailable.");
            LogicModuleInputValidation.Validate(matches[0], requirement, context.EvaluationTimeUtc);
            values[requirement.Name] = InputValue(matches[0], requirement);
        }

        var settings = new Dictionary<string, RuleValue>(StringComparer.Ordinal);
        foreach (var json in new[] { context.ParametersJson, asset.ParameterOverridesJson })
        {
            await LogicModuleManifestValidator.ValidateParametersAsync(_manifest, json, cancellationToken);
            using var document = JsonDocument.Parse(json);
            try { LogicModuleManifestReader.ValidateUniqueFields(document.RootElement); }
            catch (JsonException)
            {
                Fail("CONFIGURED_LOGIC_PARAMETERS_INVALID", "The settings contain duplicate names.");
            }

            foreach (var parameter in Definition.Parameters)
            {
                if (!document.RootElement.TryGetProperty(parameter.Id, out var value)) continue;
                settings[parameter.Id] = parameter.EffectiveKind switch
                {
                    RulesParameter.BoolKind when value.ValueKind is JsonValueKind.True or JsonValueKind.False => RuleValue.OfBoolean(value.GetBoolean()),
                    RulesParameter.EnumKind when value.ValueKind == JsonValueKind.String => RuleValue.OfText(value.GetString()!),
                    RulesParameter.NumberKind when value.TryGetDecimal(out var number) => RuleValue.OfNumber(number),
                    _ => throw new WellSiteAutoPilotException("CONFIGURED_LOGIC_PARAMETERS_INVALID", FailureKind.Validation,
                        "A setting is outside the supported range.")
                };
            }
        }

        RulesRunResult run;
        try
        {
            run = RulesEngine.Run(Definition, values, settings,
                new RulesRunContext(context.EvaluationTimeUtc, context.PreviousState, emptyHistory));
        }
        catch (RuleExpressionException ex)
        {
            throw new WellSiteAutoPilotException(
                ex.Code is "RULES_SETTING_OUT_OF_RANGE" or "RULES_CONSTRAINT_VIOLATED"
                    ? "CONFIGURED_LOGIC_PARAMETERS_INVALID" : "MODULE_RULES_EVALUATION_FAILED",
                FailureKind.Validation, ex.Message);
        }

        var units = Definition.Calculations.Where(calculation => !string.IsNullOrWhiteSpace(calculation.Unit))
            .ToDictionary(calculation => calculation.Id, calculation => calculation.Unit!, StringComparer.Ordinal);
        var results = run.Calculations.Where(pair => units.ContainsKey(pair.Key))
            .Select(pair => new EngineeringResultValue(pair.Key, asset.AssetId, pair.Key, pair.Value, units[pair.Key]))
            .ToArray();
        // Each decision of the run brings its own recommendations, control requests and group evidence, coded by its own outcome.
        var decided = run.Decisions is { } decisions
            ? decisions.Select(item => new DecisionDraft(item.OutcomeCode, item.Title ?? item.RuleId ?? item.DecisionId,
                item.Proposal, item.Group, item.Reason, item.ReasonCode)).ToArray()
            : [new DecisionDraft(run.OutcomeCode, run.Title ?? run.RuleId ?? run.OutcomeCode, run.Proposal, run.Group, run.Reason, run.ReasonCode)];
        var control = decided.SelectMany(item => item.ControlIntents(asset.AssetId)).ToArray();
        var recommendations = decided.SelectMany(item => item.Recommendations(asset.AssetId)).ToArray();
        var groups = decided.Where(item => item.Group is not null).Select(item => item.ActionGroup()).ToArray();
        return new(run.OutcomeCode, results, recommendations, control, run.State ?? new Dictionary<string, string>())
        {
            AlarmIntents = run.AlarmIntents is { Count: > 0 } intents
                ? intents.Select(intent => new AlarmIntentDraft(intent.Id, intent.Action, intent.Source)).ToArray()
                : null,
            ActionGroups = groups.Length > 0 ? groups : null,
            Decisions = run.Decisions?.Select(item => new DecisionOutcomeDraft(item.DecisionId, item.OutcomeCode, item.RuleId,
                item.Reason, item.ReasonCode)).ToArray()
        };
    }

    /// <summary>One decision's outcome turned into what the host materializes: advice, control requests and group evidence.</summary>
    private sealed record DecisionDraft(string OutcomeCode, string Title, RulesProposal? Proposal, RulesGroupResult? Group,
        string? Reason, string? ReasonCode)
    {
        private RulesGroupResult? Proposed => Group is { Status: RulesGroupResult.ProposedStatus } group ? group : null;

        public IEnumerable<ControlIntentDraft> ControlIntents(Guid assetId) => Proposal is { Command: { } command } sent
            ? [new ControlIntentDraft(OutcomeCode, assetId, command, sent.Setpoint, sent.SuggestedValue, sent.Unit, OutcomeCode)]
            : (Proposed?.Members ?? []).Where(member => member is { Changed: true, Command: not null })
                .Select(member => new ControlIntentDraft(OutcomeCode, assetId, member.Command!, member.Setpoint,
                    member.SuggestedValue, member.Unit, OutcomeCode));

        public IEnumerable<RecommendationIntentDraft> Recommendations(Guid assetId) => Proposal is { Command: null } proposal
            ? [new RecommendationIntentDraft(OutcomeCode, assetId, Title, proposal.Reason, proposal.Setpoint, proposal.SuggestedValue, proposal.Unit)]
            : (Proposed?.Members ?? []).Where(member => member is { Changed: true, Command: null })
                .Select(member => new RecommendationIntentDraft(OutcomeCode, assetId, Title, Reason ?? Title,
                    member.Setpoint, member.SuggestedValue, member.Unit));

        public ActionGroupDraft ActionGroup() =>
            new(Group!.RuleId, Group.Status, Reason, ReasonCode,
                Group.Members.Select(member => new ActionGroupMemberDraft(member.Setpoint, member.SuggestedValue, member.PreviousValue, member.Unit, member.Changed)).ToArray(),
                Group.Rollback.Select(step => new RollbackStepDraft(step.Setpoint, step.Value, step.Unit)).ToArray(),
                Group.FailedInvariant);
    }

    private static RuleValue InputValue(LogicInputValue input, LogicDataRequirement requirement)
    {
        if (!requirement.IsEnum)
            return input.Text is null ? RuleValue.OfNumber(input.Value)
                : throw new WellSiteAutoPilotException("EXECUTION_INPUT_SHAPE_UNSUPPORTED", FailureKind.Validation,
                    "A number input was given text.");
        return input.Text is { } text && requirement.Values!.Contains(text, StringComparer.Ordinal)
            ? RuleValue.OfText(text)
            : throw new WellSiteAutoPilotException("EXECUTION_INPUT_ENUM_VALUE_UNKNOWN", FailureKind.Validation,
                "An enum input was not one of its declared values.");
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
