using WellSiteAutoPilot.ModuleSdk.Rules;

namespace WellSiteAutoPilot.Application.Logic.Rules;

/// <summary>Where a formula puts together two numbers in different units, at the operator or function that does it.</summary>
public sealed record RulesUnitMismatch(int Position, string Left, string Right);

/// <summary>
/// The units a module's formulas work in. Units are labels the provider and the author give (an input's canonical unit, a
/// setting's or calculation's unit, a setpoint's unit); a run never converts them. So a formula that adds % to spm, or
/// works out in % where the author declared Hz, still runs, and these are warnings that ask the author to look again,
/// never refusals. The web editor works units out the same way as a formula is typed (expressionCheck.ts), and
/// tests/fixtures/rules-unit-warnings.json holds the cases both sides run.
/// <list type="bullet">
/// <item>A name has the unit it was declared with; a literal number, a yes or no value, text and run state have none.</item>
/// <item><c>+</c>, <c>-</c>, comparisons, <c>if</c>'s two values and <c>min</c>, <c>max</c>, <c>avg</c> and
/// <c>clamp</c> put numbers together: two different units there are a mismatch, and the result keeps the first unit.</item>
/// <item><c>*</c> and <c>/</c> can change the unit (dividing seconds by 3600 gives hours), so their result's unit is not
/// tracked, and nothing built on it warns.</item>
/// <item><c>abs</c>, <c>round</c>, <c>ceil</c>, <c>floor</c> and a leading minus keep the unit of their value.</item>
/// </list>
/// </summary>
public static class RulesUnits
{
    public const string MismatchCode = "RULES_UNIT_MISMATCH";
    public const string DeclaredCode = "RULES_UNIT_DECLARED";

    /// <summary>The unit an expression works out in, or null, and every place it puts together different units, in order.</summary>
    public static (string? Unit, IReadOnlyList<RulesUnitMismatch> Mismatches) Infer(RuleNode node, IReadOnlyDictionary<string, string> units)
    {
        ArgumentNullException.ThrowIfNull(node);
        ArgumentNullException.ThrowIfNull(units);
        var mismatches = new List<RulesUnitMismatch>();
        return (Unit(node, units, mismatches), mismatches);
    }

    /// <summary>
    /// The unit warnings of a definition: each formula that puts together different units, and each calculation or
    /// suggested value that works out in another unit than the one declared for it. A formula that does not parse is
    /// skipped, since validation already reports it.
    /// </summary>
    public static IReadOnlyList<RulesIssue> Warnings(RulesDefinition definition, IReadOnlyCollection<RulesInput> inputs)
    {
        ArgumentNullException.ThrowIfNull(definition);
        ArgumentNullException.ThrowIfNull(inputs);
        var units = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var input in inputs)
            if (input.Kind == RulesInput.NumberKind) Declare(units, input.Name, input.Unit);
        foreach (var parameter in definition.Parameters)
            if (parameter.EffectiveKind == RulesParameter.NumberKind) Declare(units, parameter.Id, parameter.Unit);
        foreach (var calculation in definition.Calculations)
            if (!calculation.IsCondition) Declare(units, calculation.Id, calculation.Unit);

        var warnings = new List<RulesIssue>();
        for (var i = 0; i < definition.Calculations.Count; i++)
        {
            var calculation = definition.Calculations[i];
            Check(calculation.Expression, units, $"calculations[{i}].expression", calculation.IsCondition ? null : calculation.Unit, warnings);
        }

        for (var i = 0; i < definition.Rules.Count; i++)
        {
            var rule = definition.Rules[i];
            var path = $"rules[{i}]";
            Check(rule.When, units, path + ".when", null, warnings);
            if (rule.Recommend is { } recommend)
                Check(recommend.ValueExpression, units, path + ".recommend.valueExpression", recommend.Unit, warnings);
            if (rule.Group is { Members: { } members } group)
            {
                var proposed = new Dictionary<string, string>(units, StringComparer.Ordinal);
                for (var j = 0; j < members.Count; j++)
                {
                    var member = members[j];
                    Check(member.ValueExpression, units, $"{path}.group.members[{j}].valueExpression", member.Unit, warnings);
                    if (member.Setpoint?.Trim() is { Length: > 0 } setpoint && !units.ContainsKey(setpoint))
                        Declare(proposed, setpoint, member.Unit);
                }

                for (var j = 0; j < (group.Invariants?.Count ?? 0); j++)
                    Check(group.Invariants![j].Expression, proposed, $"{path}.group.invariants[{j}].expression", null, warnings);
            }

            foreach (var (name, expression) in rule.Set ?? new Dictionary<string, string>())
                Check(expression, units, $"{path}.set.{name}", null, warnings);
        }

        for (var i = 0; i < (definition.Constraints?.Count ?? 0); i++)
            Check(definition.Constraints![i], units, $"constraints[{i}]", null, warnings);
        for (var i = 0; i < (definition.Audits?.Count ?? 0); i++)
            if (definition.Audits![i].Check is { } check)
                Check(check, units, $"audits[{i}].check", null, warnings);
        return warnings;
    }

    private static void Declare(Dictionary<string, string> units, string name, string? unit)
    {
        if (!string.IsNullOrWhiteSpace(unit)) units.TryAdd(name, unit);
    }

    private static void Check(string? expression, Dictionary<string, string> units, string path, string? declared,
        List<RulesIssue> warnings)
    {
        if (string.IsNullOrWhiteSpace(expression)) return;
        RuleNode node;
        try
        {
            node = RuleExpressionParser.Parse(expression);
        }
        catch (RuleExpressionException)
        {
            return;
        }

        var (unit, mismatches) = Infer(node, units);
        foreach (var mismatch in mismatches)
            warnings.Add(new(MismatchCode, path, $"This mixes {mismatch.Left} with {mismatch.Right}. Check the units.",
                mismatch.Position, RuleExpressionParser.TokenEnd(expression, mismatch.Position)));
        if (unit is not null && !string.IsNullOrWhiteSpace(declared) && !string.Equals(unit, declared, StringComparison.Ordinal))
            warnings.Add(new(DeclaredCode, path, $"This works out in {unit}, but its unit is {declared}.", 0, expression.Length));
    }

    private static string? Unit(RuleNode node, IReadOnlyDictionary<string, string> units, List<RulesUnitMismatch> mismatches)
    {
        switch (node)
        {
            case RuleReference reference:
                return units.TryGetValue(reference.Name, out var unit) ? unit : null;
            case RuleUnary { Operator: "-" } minus:
                return Unit(minus.Operand, units, mismatches);
            case RuleUnary unary:
                Unit(unary.Operand, units, mismatches);
                return null;
            case RuleBinary { Operator: "and" or "or" } logical:
                Unit(logical.Left, units, mismatches);
                Unit(logical.Right, units, mismatches);
                return null;
            case RuleBinary { Operator: "*" or "/" } scaled:
                // Multiplying or dividing can change the unit (/ 3600 turns seconds into hours), so the result's isn't tracked.
                Unit(scaled.Left, units, mismatches);
                Unit(scaled.Right, units, mismatches);
                return null;
            case RuleBinary { Operator: "+" or "-" } sum:
            {
                var left = Unit(sum.Left, units, mismatches);
                return Together(left, Unit(sum.Right, units, mismatches), sum.Position, mismatches);
            }
            case RuleBinary comparison:
            {
                var left = Unit(comparison.Left, units, mismatches);
                Together(left, Unit(comparison.Right, units, mismatches), comparison.Position, mismatches);
                return null;
            }
            case RuleCall call:
                return Call(call, units, mismatches);
            default:
                return null;
        }
    }

    private static string? Call(RuleCall call, IReadOnlyDictionary<string, string> units, List<RulesUnitMismatch> mismatches)
    {
        // previous, hasPrevious and hasValue name a run state, input or setting rather than read it as a number.
        if (call.Name is "previous" or "hasprevious" or "hasvalue") return null;
        var values = call.Arguments.Select(argument => Unit(argument, units, mismatches)).ToArray();
        switch (call.Name)
        {
            case "if" when values.Length == 3:
                return Together(values[1], values[2], call.Position, mismatches);
            case "abs" or "round" or "ceil" or "floor":
                return values.FirstOrDefault();
        }

        var before = mismatches.Count;
        string? found = null;
        foreach (var value in values)
        {
            found = Together(found, value, call.Position, mismatches);
            if (mismatches.Count > before) break;
        }

        return found;
    }

    /// <summary>The unit two numbers share; two different units are a mismatch at <paramref name="position"/>, and the left one is kept.</summary>
    private static string? Together(string? left, string? right, int position, List<RulesUnitMismatch> mismatches)
    {
        if (left is not null && right is not null && !string.Equals(left, right, StringComparison.Ordinal))
            mismatches.Add(new(position, left, right));
        return left ?? right;
    }
}
