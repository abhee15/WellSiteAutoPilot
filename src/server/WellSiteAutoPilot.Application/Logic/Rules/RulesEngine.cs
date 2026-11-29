using System.Globalization;
using WellSiteAutoPilot.Domain.Logic;

namespace WellSiteAutoPilot.Application.Logic.Rules;

/// <summary>One thing wrong with a definition: where (a path, and the character range inside an expression when known) and why.</summary>
public sealed record RulesIssue(string Code, string Path, string Message, int Start = -1, int End = -1);

/// <summary>A step recorded while a definition ran, so a result can be explained.</summary>
public sealed record RulesTraceStep(string Kind, string Id, string Detail);

/// <summary>What a run proposes: a setpoint, the value after limits, and why.</summary>
public sealed record RulesProposal(
    string Setpoint,
    decimal RequestedValue,
    decimal SuggestedValue,
    string? Unit,
    bool Limited,
    string Reason,
    string? Command = null,
    string? ReasonCode = null);

public sealed record RulesRunResult(
    string OutcomeCode,
    string? RuleId,
    string? Title,
    RulesProposal? Proposal,
    IReadOnlyDictionary<string, decimal> Calculations,
    IReadOnlyList<RulesTraceStep> Trace,
    string? Reason = null,
    string? ReasonCode = null);

/// <summary>Checks a definition against the module's inputs, and runs it. Pure: no I/O, no clock, no randomness.</summary>
public static class RulesEngine
{
    public const int MaximumReasonLength = 500;

    public static IReadOnlyList<RulesIssue> Validate(RulesDefinition definition, IReadOnlyCollection<string> inputNames) =>
        Validate(definition, inputNames.Select(name => new RulesInput(name, null)).ToArray());

    public static IReadOnlyList<RulesIssue> Validate(RulesDefinition definition, IReadOnlyCollection<RulesInput> inputs)
    {
        var issues = new List<RulesIssue>();
        var kindMap = new Dictionary<string, RuleValueKind>(StringComparer.Ordinal);
        var optional = new HashSet<string>(StringComparer.Ordinal);
        var enums = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
        var settingKinds = new Dictionary<string, RuleValueKind>(StringComparer.Ordinal);
        foreach (var input in inputs)
        {
            var isEnum = input.Kind == RulesInput.EnumKind;
            kindMap[input.Name] = isEnum ? RuleValueKind.Text : RuleValueKind.Number;
            if (!input.Required) optional.Add(input.Name);
            if (isEnum) enums[input.Name] = input.Values ?? [];
        }
        var scope = new RuleScope(kindMap, optional, enums);
        var kinds = kindMap;

        if (definition.Parameters.Count > RulesDefinition.MaximumItems ||
            definition.Calculations.Count > RulesDefinition.MaximumItems ||
            definition.Rules.Count > RulesDefinition.MaximumItems ||
            definition.Constraints?.Count > RulesDefinition.MaximumItems)
            issues.Add(new("RULES_TOO_MANY_ITEMS", "", "A module may have at most 32 settings, calculations, rules and constraints."));

        for (var i = 0; i < definition.Parameters.Count; i++)
        {
            var p = definition.Parameters[i];
            var path = $"parameters[{i}]";
            var kind = p.EffectiveKind switch
            {
                RulesParameter.BoolKind => RuleValueKind.Boolean,
                RulesParameter.EnumKind => RuleValueKind.Text,
                _ => RuleValueKind.Number
            };
            if (p.EffectiveKind is not (RulesParameter.NumberKind or RulesParameter.BoolKind or RulesParameter.EnumKind))
                issues.Add(new("RULES_PARAMETER_KIND_INVALID", path + ".kind", "A setting is a number, a bool or an enum."));
            if (!Declare(kinds, p.Id, path, issues, kind)) continue;
            settingKinds[p.Id] = kind;
            if (kind == RuleValueKind.Boolean)
            {
                if (p.Default is not (0m or 1m))
                    issues.Add(new("RULES_DEFAULT_OUT_OF_RANGE", path, "A bool setting defaults to 0 (false) or 1 (true)."));
                continue;
            }

            if (kind == RuleValueKind.Text)
            {
                ValidateEnumSetting(p, path, issues);
                if (p.Values is { Count: > 0 } allowed) enums[p.Id] = allowed;
                continue;
            }

            if (p.Minimum is { } min && p.Maximum is { } max && min > max)
                issues.Add(new("RULES_RANGE_INVALID", path, "The allowed minimum is above the allowed maximum."));
            if ((p.Minimum is { } lo && p.Default < lo) || (p.Maximum is { } hi && p.Default > hi))
                issues.Add(new("RULES_DEFAULT_OUT_OF_RANGE", path, "The default is outside the allowed range."));
        }

        ValidateConstraints(definition, settingKinds, enums, issues);

        for (var i = 0; i < definition.Calculations.Count; i++)
        {
            var path = $"calculations[{i}]";
            var calculation = definition.Calculations[i];
            // A calculation reads only what is declared before it, so order is the order of working.
            var kind = Check(calculation.Expression, scope, path + ".expression", issues);
            if (kind is { } found && found != RuleValueKind.Number)
                issues.Add(new("RULE_EXPRESSION_TYPE", path + ".expression", "A calculation must produce a number.", 0, calculation.Expression.Length));
            Declare(kinds, calculation.Id, path, issues);
        }

        var ruleIds = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < definition.Rules.Count; i++)
        {
            var rule = definition.Rules[i];
            var path = $"rules[{i}]";
            if (!IsIdentifier(rule.Id) || !ruleIds.Add(rule.Id))
                issues.Add(new("RULES_ID_INVALID", path, "A rule needs a unique name of letters, digits and underscores."));
            var when = Check(rule.When, scope, path + ".when", issues);
            if (when is { } w && w != RuleValueKind.Boolean)
                issues.Add(new("RULE_EXPRESSION_TYPE", path + ".when", "A condition must be true or false.", 0, rule.When.Length));
            if (string.IsNullOrWhiteSpace(rule.Reason) || rule.Reason.Length > MaximumReasonLength)
                issues.Add(new("RULES_REASON_REQUIRED", path + ".reason", "Every rule needs a reason of up to 500 characters."));
            else
                ValidateTemplate(rule.Reason, kinds, path + ".reason", issues);
            if (rule.ReasonCode is not null && !IsOutcomeCode(rule.ReasonCode))
                issues.Add(new("RULES_REASON_CODE_INVALID", path + ".reasonCode", "The reason code is upper case letters, digits and underscores."));
            if (!IsOutcomeCode(rule.OutcomeCode))
                issues.Add(new("RULES_OUTCOME_INVALID", path + ".outcomeCode", "The outcome code is upper case letters, digits and underscores."));
            if (rule.Title is { Length: > 160 })
                issues.Add(new("RULES_TITLE_TOO_LONG", path + ".title", "The title is too long."));
            if (rule.Recommend is { } recommend) ValidateRecommendation(recommend, scope, path + ".recommend", issues);
        }

        return issues;
    }

    /// <summary>
    /// Checks what the inputs ask of the settings: a History window named by a setting must be a number setting whose
    /// whole range, default included, stays within the allowed window; a filter must be a true or false expression over its sample value.
    /// </summary>
    public static IReadOnlyList<RulesIssue> ValidateRequirements(RulesDefinition definition,
        IReadOnlyCollection<LogicDataRequirement> requirements)
    {
        var issues = new List<RulesIssue>();
        var index = 0;
        foreach (var requirement in requirements)
        {
            var path = $"inputs[{index++}]";
            if (requirement.WindowMinutesFrom is { } from)
            {
                var parameter = definition.Parameters.FirstOrDefault(p => p.Id == from);
                if (parameter is null || parameter.EffectiveKind != RulesParameter.NumberKind)
                    issues.Add(new("RULES_WINDOW_SETTING_INVALID", path + ".windowMinutesFrom",
                        $"'{from}' is not a number setting of this module."));
                else if (parameter.Minimum is not { } low || parameter.Maximum is not { } high ||
                    low < HistoryAggregation.MinimumWindowMinutes || high > HistoryAggregation.MaximumWindowMinutes ||
                    parameter.Default < low || parameter.Default > high)
                    issues.Add(new("RULES_WINDOW_SETTING_RANGE", path + ".windowMinutesFrom",
                        $"'{from}' needs a minimum and maximum within {HistoryAggregation.MinimumWindowMinutes} to {HistoryAggregation.MaximumWindowMinutes} minutes."));
            }

            if (requirement.Where is { } where)
            {
                var kind = Check(where, new RuleScope(HistoryAggregation.FilterKinds), path + ".where", issues);
                if (kind is { } found && found != RuleValueKind.Boolean)
                    issues.Add(new("RULE_EXPRESSION_TYPE", path + ".where", "A filter must be true or false.", 0, where.Length));
            }
        }
        return issues;
    }

    private static void ValidateEnumSetting(RulesParameter p, string path, List<RulesIssue> issues)
    {
        if (p.Values is not { Count: > 0 and <= 32 } values ||
            values.Any(value => string.IsNullOrWhiteSpace(value) || value.Length > 64) ||
            values.Distinct(StringComparer.Ordinal).Count() != values.Count)
        {
            issues.Add(new("RULES_ENUM_VALUES_INVALID", path + ".values", "An enum setting lists 1 to 32 different values of up to 64 characters."));
            return;
        }

        if (p.DefaultValue is { } text && !values.Contains(text, StringComparer.Ordinal))
            issues.Add(new("RULES_DEFAULT_OUT_OF_RANGE", path + ".defaultValue", "The default is not one of the values."));
    }

    private static void ValidateConstraints(RulesDefinition definition, Dictionary<string, RuleValueKind> settingKinds,
        Dictionary<string, IReadOnlyList<string>> enums, List<RulesIssue> issues)
    {
        if (definition.Constraints is not { Count: > 0 } constraints) return;
        var scope = new RuleScope(settingKinds, enums: enums);
        Dictionary<string, RuleValue>? defaults;
        try
        {
            defaults = SettingValues(definition, new Dictionary<string, RuleValue>(), null);
        }
        catch (RuleExpressionException)
        {
            defaults = null;
        }

        for (var i = 0; i < constraints.Count; i++)
        {
            var path = $"constraints[{i}]";
            var kind = Check(constraints[i], scope, path, issues);
            if (kind is not { } found) continue;
            if (found != RuleValueKind.Boolean)
            {
                issues.Add(new("RULE_EXPRESSION_TYPE", path, "A constraint must be true or false.", 0, constraints[i].Length));
                continue;
            }

            if (defaults is null) continue;
            try
            {
                if (!RuleEvaluator.Evaluate(RuleExpressionParser.Parse(constraints[i]), defaults).Boolean)
                    issues.Add(new("RULES_CONSTRAINT_VIOLATED", path, "The default settings do not satisfy this constraint."));
            }
            catch (RuleExpressionException ex)
            {
                issues.Add(new(ex.Code, path, ex.Message));
            }
        }
    }

    private static void ValidateTemplate(string reason, Dictionary<string, RuleValueKind> kinds, string path, List<RulesIssue> issues)
    {
        try
        {
            foreach (var name in RuleTemplate.Names(reason))
                if (!kinds.ContainsKey(name))
                    issues.Add(new("RULES_REASON_UNKNOWN_NAME", path, $"'{{{name}}}' is not an input, setting or calculation of this module."));
        }
        catch (RuleExpressionException ex)
        {
            issues.Add(new(ex.Code, path, ex.Message));
        }
    }

    private static void ValidateRecommendation(RulesRecommendation recommend, RuleScope scope,
        string path, List<RulesIssue> issues)
    {
        var kinds = scope.Kinds;
        if (string.IsNullOrWhiteSpace(recommend.Setpoint) || recommend.Setpoint.Length > 128)
            issues.Add(new("RULES_SETPOINT_REQUIRED", path + ".setpoint", "Name the setpoint to change."));
        if (!string.IsNullOrWhiteSpace(recommend.Command))
        {
            if (!IsIdentifier(recommend.Command.Trim()) || recommend.Command.Trim().Length > 64)
                issues.Add(new("RULES_COMMAND_INVALID", path + ".command", "A command is letters, digits and underscores, up to 64 characters."));
        }

        var kind = Check(recommend.ValueExpression, scope, path + ".valueExpression", issues);
        if (kind is { } found && found != RuleValueKind.Number)
            issues.Add(new("RULE_EXPRESSION_TYPE", path + ".valueExpression", "The suggested value must be a number.", 0, recommend.ValueExpression.Length));
        foreach (var (name, field) in new[] { (recommend.MinimumFrom, "minimumFrom"), (recommend.MaximumFrom, "maximumFrom"), (recommend.MaximumChangeFrom, "maximumChangeFrom") })
        {
            if (!string.IsNullOrWhiteSpace(name) && (!kinds.TryGetValue(name, out var limitKind) || limitKind != RuleValueKind.Number))
                issues.Add(new("RULE_EXPRESSION_UNKNOWN_NAME", path + "." + field, "A limit must name a number in this module, such as a setting."));
        }

        if (recommend.Minimum is { } min && recommend.Maximum is { } max && min > max && string.IsNullOrWhiteSpace(recommend.MinimumFrom) && string.IsNullOrWhiteSpace(recommend.MaximumFrom))
            issues.Add(new("RULES_LIMIT_INVALID", path, "The minimum limit is above the maximum limit."));
        if (recommend.Deadband is <= 0)
            issues.Add(new("RULES_LIMIT_INVALID", path + ".deadband", "The deadband must be above zero."));
        if (recommend.Increment is <= 0)
            issues.Add(new("RULES_LIMIT_INVALID", path + ".increment", "The increment must be above zero."));
        if (recommend.Deadband is not null && string.IsNullOrWhiteSpace(recommend.CurrentValue))
            issues.Add(new("RULES_CURRENT_VALUE_REQUIRED", path + ".currentValue", "A deadband needs the current value to measure from."));
        if (recommend.MaximumChange is { } change && change <= 0 && string.IsNullOrWhiteSpace(recommend.MaximumChangeFrom))
            issues.Add(new("RULES_LIMIT_INVALID", path + ".maximumChange", "The largest change must be above zero."));
        if ((recommend.MaximumChange is not null || !string.IsNullOrWhiteSpace(recommend.MaximumChangeFrom)) && string.IsNullOrWhiteSpace(recommend.CurrentValue))
            issues.Add(new("RULES_CURRENT_VALUE_REQUIRED", path + ".currentValue",
                "A largest change needs the current value to measure from."));
        if (!string.IsNullOrWhiteSpace(recommend.CurrentValue) &&
            (!kinds.TryGetValue(recommend.CurrentValue, out var currentKind) || currentKind != RuleValueKind.Number))
            issues.Add(new("RULE_EXPRESSION_UNKNOWN_NAME", path + ".currentValue", "The current value is not a number in this module."));
    }

    /// <summary>Runs the rules in order against the inputs and any setting values chosen; a setting not chosen keeps its default.</summary>
    public static RulesRunResult Run(RulesDefinition definition, IReadOnlyDictionary<string, decimal> inputs,
        IReadOnlyDictionary<string, decimal> settings) =>
        Run(definition, inputs.ToDictionary(item => item.Key, item => RuleValue.OfNumber(item.Value), StringComparer.Ordinal),
            settings.ToDictionary(item => item.Key, item => RuleValue.OfNumber(item.Value), StringComparer.Ordinal));

    /// <summary>
    /// Runs the rules with typed values. An optional input that has no value is left out of the inputs; a bool setting
    /// may be chosen as a boolean or as 0 or 1, and an enum setting as one of its values.
    /// </summary>
    public static RulesRunResult Run(RulesDefinition definition, IReadOnlyDictionary<string, RuleValue> inputs,
        IReadOnlyDictionary<string, RuleValue> settings)
    {
        var trace = new List<RulesTraceStep>();
        var calculated = new Dictionary<string, decimal>(StringComparer.Ordinal);

        var values = new Dictionary<string, RuleValue>(StringComparer.Ordinal);
        foreach (var input in inputs)
        {
            values[input.Key] = input.Value;
            trace.Add(new("input", input.Key, input.Value.ToString()));
        }

        var settingValues = SettingValues(definition, settings, trace);
        foreach (var setting in settingValues) values[setting.Key] = setting.Value;

        foreach (var constraint in definition.Constraints ?? [])
            if (!RuleEvaluator.Evaluate(RuleExpressionParser.Parse(constraint), settingValues).Boolean)
                throw new RuleExpressionException("RULES_CONSTRAINT_VIOLATED", $"The settings do not satisfy '{constraint}'.");

        foreach (var calculation in definition.Calculations)
        {
            var result = RuleEvaluator.Evaluate(RuleExpressionParser.Parse(calculation.Expression), values);
            values[calculation.Id] = result;
            calculated[calculation.Id] = result.Number;
            trace.Add(new("calculation", calculation.Id, result.ToString()));
        }

        foreach (var rule in definition.Rules)
        {
            var matched = RuleEvaluator.Evaluate(RuleExpressionParser.Parse(rule.When), values).Boolean;
            trace.Add(new("rule", rule.Id, matched ? "matched" : "not matched"));
            if (!matched) continue;
            var reason = RuleTemplate.Render(rule.Reason, values, MaximumReasonLength);
            var proposal = rule.Recommend is { } recommend ? Propose(recommend, reason, rule.ReasonCode, values, trace) : null;
            return new(rule.OutcomeCode, rule.Id, rule.Title, proposal, calculated, trace, reason, rule.ReasonCode);
        }

        return new(RulesDefinition.NoMatchOutcome, null, null, null, calculated, trace);
    }

    private static Dictionary<string, RuleValue> SettingValues(RulesDefinition definition,
        IReadOnlyDictionary<string, RuleValue> settings, List<RulesTraceStep>? trace)
    {
        var values = new Dictionary<string, RuleValue>(StringComparer.Ordinal);
        foreach (var parameter in definition.Parameters)
        {
            var value = parameter.EffectiveKind switch
            {
                RulesParameter.BoolKind => BoolSetting(parameter, settings),
                RulesParameter.EnumKind => EnumSetting(parameter, settings),
                _ => NumberSetting(parameter, settings)
            };
            values[parameter.Id] = value;
            trace?.Add(new("setting", parameter.Id, value.ToString()));
        }
        return values;
    }

    private static RuleValue NumberSetting(RulesParameter parameter, IReadOnlyDictionary<string, RuleValue> settings)
    {
        var value = parameter.Default;
        if (settings.TryGetValue(parameter.Id, out var chosen))
            value = chosen.Kind == RuleValueKind.Number ? chosen.Number : throw OutOfRange(parameter);
        if ((parameter.Minimum is { } min && value < min) || (parameter.Maximum is { } max && value > max))
            throw OutOfRange(parameter);
        return RuleValue.OfNumber(value);
    }

    private static RuleValue BoolSetting(RulesParameter parameter, IReadOnlyDictionary<string, RuleValue> settings)
    {
        if (!settings.TryGetValue(parameter.Id, out var chosen)) return RuleValue.OfBoolean(parameter.Default != 0m);
        return chosen.Kind switch
        {
            RuleValueKind.Boolean => chosen,
            RuleValueKind.Number when chosen.Number is 0m or 1m => RuleValue.OfBoolean(chosen.Number == 1m),
            _ => throw OutOfRange(parameter)
        };
    }

    private static RuleValue EnumSetting(RulesParameter parameter, IReadOnlyDictionary<string, RuleValue> settings)
    {
        var values = parameter.Values ?? [];
        var text = settings.TryGetValue(parameter.Id, out var chosen)
            ? chosen.Kind == RuleValueKind.Text ? chosen.Text : null
            : parameter.DefaultValue ?? (values.Count > 0 ? values[0] : null);
        return text is not null && values.Contains(text, StringComparer.Ordinal) ? RuleValue.OfText(text) : throw OutOfRange(parameter);
    }

    private static RuleExpressionException OutOfRange(RulesParameter parameter) =>
        new("RULES_SETTING_OUT_OF_RANGE", $"'{parameter.Id}' is outside its allowed range.");

    /// <summary>The proposal, or nothing when the setpoint already holds the value the rule would suggest.</summary>
    private static RulesProposal? Propose(RulesRecommendation recommend, string reason, string? reasonCode,
        Dictionary<string, RuleValue> values, List<RulesTraceStep> trace)
    {
        var requested = RuleEvaluator.Evaluate(RuleExpressionParser.Parse(recommend.ValueExpression), values).Number;
        var value = requested;
        var maximumChange = Limit(recommend.MaximumChangeFrom, recommend.MaximumChange, values);
        if (!string.IsNullOrWhiteSpace(recommend.CurrentValue) && maximumChange is { } change)
        {
            if (change <= 0)
                throw new RuleExpressionException("RULES_LIMIT_INVALID", "The largest change must be above zero.");
            var current = Named(values, recommend.CurrentValue);
            value = Math.Min(Math.Max(value, current - change), current + change);
        }

        var minimum = Limit(recommend.MinimumFrom, recommend.Minimum, values);
        var maximum = Limit(recommend.MaximumFrom, recommend.Maximum, values);
        if (minimum is { } min && maximum is { } top && min > top)
            throw new RuleExpressionException("RULES_LIMIT_INVALID", "The minimum limit is above the maximum limit.");
        if (minimum is { } low) value = Math.Max(value, low);
        if (maximum is { } max) value = Math.Min(value, max);
        if (recommend.Increment is { } increment)
        {
            value = Math.Round(value / increment, MidpointRounding.AwayFromZero) * increment;
            // Rounding must not carry the value back outside the limits.
            if (minimum is { } floor && value < floor) value = Math.Ceiling(floor / increment) * increment;
            if (maximum is { } ceiling && value > ceiling) value = Math.Floor(ceiling / increment) * increment;
        }

        // The largest change is a safety limit: a minimum or maximum that sits outside it must not push the value past it.
        if (!string.IsNullOrWhiteSpace(recommend.CurrentValue) && maximumChange is { } step &&
            Math.Abs(value - Named(values, recommend.CurrentValue)) > step)
        {
            trace.Add(new("setpoint", recommend.Setpoint, "the limits and the largest change cannot both hold, so no change is proposed"));
            return null;
        }
        var limited = value != requested;
        trace.Add(new("limit", recommend.Setpoint, limited ? "held to the limits" : "within the limits"));
        if (recommend.Deadband is { } deadband && Math.Abs(value - Named(values, recommend.CurrentValue!)) < deadband)
        {
            trace.Add(new("setpoint", recommend.Setpoint, "within the deadband of " + deadband.ToString(CultureInfo.InvariantCulture) + ", no change proposed"));
            return null;
        }

        if (!string.IsNullOrWhiteSpace(recommend.CurrentValue) && Named(values, recommend.CurrentValue) == value)
        {
            trace.Add(new("setpoint", recommend.Setpoint, "already at " + value.ToString(CultureInfo.InvariantCulture) + ", no change proposed"));
            return null;
        }

        return new(recommend.Setpoint, requested, value, recommend.Unit, limited, reason,
            string.IsNullOrWhiteSpace(recommend.Command) ? null : recommend.Command.Trim(), reasonCode);
    }

    private static decimal? Limit(string? name, decimal? fixedValue, Dictionary<string, RuleValue> values) =>
        string.IsNullOrWhiteSpace(name) ? fixedValue : Named(values, name);

    // A name the module declares but the run did not supply is a coded failure, not an unhandled KeyNotFoundException.
    private static decimal Named(Dictionary<string, RuleValue> values, string name) =>
        values.TryGetValue(name, out var value)
            ? value.Number
            : throw new RuleExpressionException("RULES_VALUE_MISSING", $"'{name}' has no value in this run.");

    private static RuleValueKind? Check(string expression, RuleScope scope, string path,
        List<RulesIssue> issues)
    {
        try
        {
            return RuleEvaluator.Check(RuleExpressionParser.Parse(expression), scope);
        }
        catch (RuleExpressionException ex)
        {
            issues.Add(ex.Position < 0
                ? new(ex.Code, path, ex.Message)
                : new(ex.Code, path, ex.Message, ex.Position, RuleExpressionParser.TokenEnd(expression, ex.Position)));
            return null;
        }
    }

    private static bool Declare(Dictionary<string, RuleValueKind> kinds, string id, string path, List<RulesIssue> issues,
        RuleValueKind kind = RuleValueKind.Number)
    {
        if (!IsIdentifier(id) || kinds.ContainsKey(id) ||
            RuleEvaluator.FunctionNames.Contains(id, StringComparer.OrdinalIgnoreCase) ||
            id.ToLowerInvariant() is "true" or "false" or "and" or "or" or "not")
        {
            issues.Add(new("RULES_ID_INVALID", path,
                "A name is letters, digits and underscores, starts with a letter, and is used once."));
            return false;
        }

        kinds[id] = kind;
        return true;
    }

    private static bool IsIdentifier(string? value) =>
        value is { Length: > 0 and <= 64 } && char.IsAsciiLetter(value[0]) &&
        value.All(c => char.IsAsciiLetterOrDigit(c) || c == '_');

    private static bool IsOutcomeCode(string? value) =>
        value is { Length: > 0 and <= 128 } && value != RulesDefinition.NoMatchOutcome &&
        char.IsAsciiLetterUpper(value[0]) &&
        value.All(c => char.IsAsciiLetterUpper(c) || char.IsAsciiDigit(c) || c == '_');
}
