using System.Text.Json;

namespace WellSiteAutoPilot.ModuleSdk.Rules;

/// <summary>
/// An input a rules module reads, as its manifest declares it: the requirement it is bound by, the name formulas read it
/// by, whether a run may go without it, and for an enum input the text values it may take.
/// </summary>
public sealed record RulesModuleInput(
    string RequirementId,
    string Name,
    string Access = RulesModuleInput.CurrentAccess,
    bool Required = true,
    IReadOnlyList<string>? Values = null)
{
    public const string CurrentAccess = "Current";
    public const string HistoryAccess = "History";

    public bool IsEnum => Values is not null;
}

/// <summary>
/// What a rules module is beside its program: who it is, the one asset role it runs on, the inputs it reads and the unit
/// of each calculation it reports as a result. A calculation without a unit is worked out and used, never reported.
/// </summary>
public sealed record RulesModuleShape(
    LogicModuleIdentity Identity,
    string AssetRole,
    IReadOnlyList<RulesModuleInput> Inputs,
    RulesProgram Program,
    IReadOnlyDictionary<string, string>? CalculationUnits = null);

/// <summary>A run of a rules module that could not be made, with the code the host records it under.</summary>
public sealed class RulesModuleException(string code, string message) : Exception(message)
{
    public string Code { get; } = code;
}

/// <summary>
/// Checks a host makes while a rules module reads its run, beyond those the module makes itself: the app checks each input
/// against its declared requirement and the settings against the module's schema. A module written from rules runs in a
/// host that has made these checks already, so it passes none.
/// </summary>
public interface IRulesModuleChecks
{
    /// <summary>Called for each input the run reads, before its value is read.</summary>
    void CheckInput(LogicInputValue input, RulesModuleInput declared, DateTimeOffset evaluationTimeUtc);

    /// <summary>Called for the configured settings, then for the asset's own, before either is read.</summary>
    ValueTask CheckSettingsAsync(string settingsJson, CancellationToken cancellationToken);
}

/// <summary>
/// Runs a rules module for one asset: reads its inputs by quantity name and its settings from the configured parameters, then
/// the asset's own overrides, runs the program, and turns the run into the module result the host materializes. The app's
/// rules engine and a module written from rules both run through here, so what an author tests is what either runs.
/// </summary>
public static class RulesModuleHost
{
    public const string ContextInvalid = "MODULE_DECLARATIVE_CONTEXT_INVALID";
    public const string InputUnavailable = "MODULE_DECLARATIVE_INPUT_UNAVAILABLE";
    public const string InputShapeUnsupported = "EXECUTION_INPUT_SHAPE_UNSUPPORTED";
    public const string InputEnumValueUnknown = "EXECUTION_INPUT_ENUM_VALUE_UNKNOWN";
    public const string SettingsInvalid = "CONFIGURED_LOGIC_PARAMETERS_INVALID";
    public const string EvaluationFailed = "MODULE_RULES_EVALUATION_FAILED";

    /// <summary>
    /// Runs the module and returns its result. A run that cannot be made returns a result with its failure code, which the
    /// host records as a failed execution; nothing else leaves the module.
    /// </summary>
    public static async ValueTask<LogicModuleExecutionResult> ExecuteAsync(RulesModuleShape shape,
        LogicModuleExecutionContext context, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(shape);
        ArgumentNullException.ThrowIfNull(context);
        try
        {
            var run = await RunAsync(shape, context, null, cancellationToken);
            return Result(shape, run, context.Assets.Single().AssetId);
        }
        catch (RulesModuleException failure)
        {
            return new(failure.Code, [], [], [], new Dictionary<string, string>()) { FailureCode = failure.Code };
        }
    }

    /// <summary>
    /// Reads the run's inputs, settings and previous state and runs the program. A required history input the host left out
    /// had no samples in its window: the run is then held with a named outcome, not failed. An optional input left out has no
    /// value, so only hasValue may read it.
    /// </summary>
    public static async ValueTask<RulesRunResult> RunAsync(RulesModuleShape shape, LogicModuleExecutionContext context,
        IRulesModuleChecks? checks, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(shape);
        ArgumentNullException.ThrowIfNull(context);
        cancellationToken.ThrowIfCancellationRequested();
        if (context.ModuleIdentity != shape.Identity || context.Assets is not { Count: 1 } assets ||
            assets.Single() is not { } asset || asset.AssetId == Guid.Empty ||
            !string.Equals(asset.Role, shape.AssetRole, StringComparison.OrdinalIgnoreCase))
            throw new RulesModuleException(ContextInvalid, "The execution does not match the reviewed asset role and module identity.");

        var values = new Dictionary<string, RuleValue>(StringComparer.Ordinal);
        var emptyHistory = new List<string>();
        foreach (var declared in shape.Inputs)
        {
            var matches = (context.Inputs ?? []).Where(input => input.AssetId == asset.AssetId &&
                string.Equals(input.RequirementId, declared.RequirementId, StringComparison.OrdinalIgnoreCase)).ToArray();
            if (matches.Length == 0 && !declared.Required) continue;
            if (matches.Length == 0 && declared.Access == RulesModuleInput.HistoryAccess)
            {
                emptyHistory.Add(declared.Name);
                continue;
            }
            if (matches.Length != 1)
                throw new RulesModuleException(InputUnavailable, "A required input is unavailable.");
            checks?.CheckInput(matches[0], declared, context.EvaluationTimeUtc);
            values[declared.Name] = InputValue(matches[0], declared);
        }

        var settings = new Dictionary<string, RuleValue>(StringComparer.Ordinal);
        foreach (var json in new[] { context.ParametersJson, asset.ParameterOverridesJson })
        {
            if (checks is not null) await checks.CheckSettingsAsync(json, cancellationToken);
            ReadSettings(shape.Program.Settings, json, settings);
        }

        try
        {
            return RulesRuntime.Run(shape.Program, values, settings,
                new RulesRunContext(context.EvaluationTimeUtc, context.PreviousState, emptyHistory));
        }
        catch (RuleExpressionException ex)
        {
            throw new RulesModuleException(
                ex.Code is RulesRuntime.SettingOutOfRange or RulesRuntime.ConstraintViolated ? SettingsInvalid : EvaluationFailed,
                ex.Message);
        }
    }

    /// <summary>
    /// The module result of a run on one asset: each calculation with a unit as a result value, and each decision's
    /// recommendations, control requests and group evidence, coded by that decision's own outcome.
    /// </summary>
    public static LogicModuleExecutionResult Result(RulesModuleShape shape, RulesRunResult run, Guid assetId)
    {
        ArgumentNullException.ThrowIfNull(shape);
        ArgumentNullException.ThrowIfNull(run);
        var units = shape.CalculationUnits ?? new Dictionary<string, string>();
        var results = run.Calculations.Where(pair => units.ContainsKey(pair.Key))
            .Select(pair => new EngineeringResultValue(pair.Key, assetId, pair.Key, pair.Value, units[pair.Key]))
            .ToArray();
        var decided = run.Decisions is { } decisions
            ? decisions.Select(item => new Decided(item.OutcomeCode, item.Title ?? item.RuleId ?? item.DecisionId,
                item.Proposal, item.Group, item.Reason, item.ReasonCode)).ToArray()
            : [new Decided(run.OutcomeCode, run.Title ?? run.RuleId ?? run.OutcomeCode, run.Proposal, run.Group, run.Reason, run.ReasonCode)];
        var control = decided.SelectMany(item => item.ControlIntents(assetId)).ToArray();
        var recommendations = decided.SelectMany(item => item.Recommendations(assetId)).ToArray();
        var groups = decided.Where(item => item.Group is not null).Select(item => item.ActionGroup()).ToArray();
        return new(run.OutcomeCode, results, recommendations, control, run.State ?? new Dictionary<string, string>())
        {
            AlarmIntents = run.AlarmIntents is { Count: > 0 } intents
                ? intents.Select(intent => new AlarmIntentDraft(intent.Id, intent.Action, intent.Source)).ToArray()
                : null,
            ActionGroups = groups.Length > 0 ? groups : null,
            Decisions = run.Decisions?.Select(item => new DecisionOutcomeDraft(item.DecisionId, item.OutcomeCode, item.RuleId,
                item.Reason, item.ReasonCode, item.Title)).ToArray(),
            // The rule that decided, in the author's words, so a run reads as its rule's title and not its outcome code (gap 64).
            Rule = run.Decisions is null ? new RuleOutcomeDraft(run.RuleId, run.Title, run.Reason, run.ReasonCode) : null
        };
    }

    private static void ReadSettings(IReadOnlyList<RulesProgramSetting> declared, string? json,
        Dictionary<string, RuleValue> settings)
    {
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(json ?? string.Empty);
        }
        catch (JsonException)
        {
            throw new RulesModuleException(SettingsInvalid, "The settings are not a JSON object.");
        }

        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                throw new RulesModuleException(SettingsInvalid, "The settings are not a JSON object.");
            var names = new HashSet<string>(StringComparer.Ordinal);
            if (root.EnumerateObject().Any(property => !names.Add(property.Name)))
                throw new RulesModuleException(SettingsInvalid, "The settings contain duplicate names.");
            foreach (var setting in declared)
            {
                if (!root.TryGetProperty(setting.Id, out var value)) continue;
                settings[setting.Id] = setting.Kind switch
                {
                    RulesProgramSetting.BoolKind when value.ValueKind is JsonValueKind.True or JsonValueKind.False =>
                        RuleValue.OfBoolean(value.GetBoolean()),
                    RulesProgramSetting.EnumKind when value.ValueKind == JsonValueKind.String => RuleValue.OfText(value.GetString()!),
                    RulesProgramSetting.NumberKind when value.ValueKind == JsonValueKind.Number && value.TryGetDecimal(out var number) =>
                        RuleValue.OfNumber(number),
                    _ => throw new RulesModuleException(SettingsInvalid, "A setting is outside the supported range.")
                };
            }
        }
    }

    private static RuleValue InputValue(LogicInputValue input, RulesModuleInput declared)
    {
        if (!declared.IsEnum)
            return input.Text is null
                ? RuleValue.OfNumber(input.Value)
                : throw new RulesModuleException(InputShapeUnsupported, "A number input was given text.");
        return input.Text is { } text && declared.Values!.Contains(text, StringComparer.Ordinal)
            ? RuleValue.OfText(text)
            : throw new RulesModuleException(InputEnumValueUnknown, "An enum input was not one of its declared values.");
    }

    /// <summary>One decision's outcome turned into what the host materializes: advice, control requests and group evidence.</summary>
    private sealed record Decided(string OutcomeCode, string Title, RulesProposal? Proposal, RulesGroupResult? Group,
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
}
