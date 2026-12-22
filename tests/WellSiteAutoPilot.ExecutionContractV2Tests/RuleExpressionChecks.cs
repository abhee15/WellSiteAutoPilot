using WellSiteAutoPilot.Application.Logic.Rules;
using WellSiteAutoPilot.ModuleSdk.Rules;

namespace WellSiteAutoPilot.ExecutionContractV2Tests;

internal static class RuleExpressionChecks
{
    public static void Run()
    {
        var kinds = new Dictionary<string, RuleValueKind>(StringComparer.Ordinal)
        {
            ["Fillage"] = RuleValueKind.Number,
            ["MinSpeed"] = RuleValueKind.Number,
            ["Enabled"] = RuleValueKind.Boolean
        };
        var values = new Dictionary<string, RuleValue>(StringComparer.Ordinal)
        {
            ["Fillage"] = RuleValue.OfNumber(62.5m),
            ["MinSpeed"] = RuleValue.OfNumber(4m),
            ["Enabled"] = RuleValue.OfBoolean(true)
        };

        Expect("MinSpeed - 1", kinds, values, RuleValueKind.Number, "3");
        Expect("Fillage < 70 and Enabled", kinds, values, RuleValueKind.Boolean, "true");
        Expect("not (Fillage >= 70) or false", kinds, values, RuleValueKind.Boolean, "true");
        Expect("if(Fillage > 90, 1, 2) * 3", kinds, values, RuleValueKind.Number, "6");
        Expect("max(MinSpeed, 6) + min(1, 2)", kinds, values, RuleValueKind.Number, "7");
        Expect("clamp(Fillage, 0, 50)", kinds, values, RuleValueKind.Number, "50");
        Expect("round(avg(1, 2), 0)", kinds, values, RuleValueKind.Number, "2");
        Expect("-MinSpeed + 10 / 4", kinds, values, RuleValueKind.Number, "-1.5");

        var refs = RuleExpressionParser.References(RuleExpressionParser.Parse("Fillage + MinSpeed * Fillage"));
        if (!refs.SequenceEqual(["Fillage", "MinSpeed"]))
            throw new InvalidOperationException("References must list each name once in first-use order.");

        ExpectFailure("", kinds, "RULE_EXPRESSION_EMPTY");
        ExpectFailure("Fillage +", kinds, "RULE_EXPRESSION_SYNTAX");
        ExpectFailure("1 < 2 < 3", kinds, "RULE_EXPRESSION_SYNTAX");
        ExpectFailure("Unknown + 1", kinds, "RULE_EXPRESSION_UNKNOWN_NAME");
        ExpectFailure("foo(1)", kinds, "RULE_EXPRESSION_UNKNOWN_FUNCTION");
        ExpectFailure("abs(1, 2)", kinds, "RULE_EXPRESSION_ARGUMENTS");
        ExpectFailure("Fillage and Enabled", kinds, "RULE_EXPRESSION_TYPE");
        ExpectFailure("if(Enabled, 1, true)", kinds, "RULE_EXPRESSION_TYPE");
        ExpectFailure(new string('1', 600), kinds, "RULE_EXPRESSION_TOO_LONG");
        ExpectFailure(new string('(', 40) + "1" + new string(')', 40), kinds, "RULE_EXPRESSION_TOO_COMPLEX");
        Nesting(kinds, values);

        try
        {
            RuleEvaluator.Evaluate(RuleExpressionParser.Parse("1 / (MinSpeed - 4)"), values);
            throw new InvalidOperationException("Division by zero must fail.");
        }
        catch (RuleExpressionException ex) when (ex.Code == "RULE_EXPRESSION_DIVIDE_BY_ZERO")
        {
        }

        // Overflow anywhere, including inside a function, is a coded failure and never an unhandled OverflowException.
        var huge = new Dictionary<string, RuleValue>(values, StringComparer.Ordinal) { ["Fillage"] = RuleValue.OfNumber(decimal.MaxValue) };
        foreach (var text in new[] { "Fillage + Fillage", "ceil(Fillage, 10)", "floor(Fillage, 2)", "avg(Fillage, Fillage)" })
        {
            try
            {
                RuleEvaluator.Evaluate(RuleExpressionParser.Parse(text), huge);
                throw new InvalidOperationException($"'{text}' must overflow.");
            }
            catch (RuleExpressionException ex) when (ex.Code == "RULE_EXPRESSION_OVERFLOW")
            {
            }
        }
    }

    // Depth is how deep brackets and function calls nest, as an author counts it (gap 55): the grammar's precedence levels
    // and prefix operators add none, so a lookup written as calls inside calls reads as written, up to the limit and no further.
    private static void Nesting(Dictionary<string, RuleValueKind> kinds, Dictionary<string, RuleValue> values)
    {
        const int limit = RuleExpressionParser.MaximumDepth;
        Expect("round(max(min(abs(Fillage - 70), clamp(Fillage, 0, 50)), avg(MinSpeed, 2)), 1)", kinds, values, RuleValueKind.Number, "7.5");
        Expect("if(Fillage > 90, 1, if(Fillage > 60, if(Enabled, max(MinSpeed, min(5, abs(-6))), 0), 3))", kinds, values,
            RuleValueKind.Number, "5");
        Expect(Calls(limit, "Fillage"), kinds, values, RuleValueKind.Number, "62.5");
        Expect(new string('(', limit) + "MinSpeed" + new string(')', limit), kinds, values, RuleValueKind.Number, "4");
        Expect(Calls(limit / 2, "(" + Calls(limit / 2 - 1, "MinSpeed") + ")"), kinds, values, RuleValueKind.Number, "4");
        Expect(string.Concat(Enumerable.Repeat("not ", 60)) + "Enabled", kinds, values, RuleValueKind.Boolean, "true");
        Expect(new string('-', 100) + "MinSpeed", kinds, values, RuleValueKind.Number, "4");
        Expect("-(-(-MinSpeed)) + -abs(-MinSpeed)", kinds, values, RuleValueKind.Number, "-8");

        ExpectFailure(Calls(limit + 1, "Fillage"), kinds, "RULE_EXPRESSION_TOO_COMPLEX");
        ExpectFailure(new string('(', limit + 1) + "1" + new string(')', limit + 1), kinds, "RULE_EXPRESSION_TOO_COMPLEX");
        // A run of prefix operators is read without recursion, so even one past the node limit is a coded failure.
        ExpectFailure(new string('-', 300) + "1", kinds, "RULE_EXPRESSION_TOO_COMPLEX");

        // The failure points at the bracket that goes one level too deep, so the editor can mark it.
        try
        {
            RuleExpressionParser.Parse(Calls(limit + 1, "Fillage"));
            throw new InvalidOperationException("A formula one call too deep must be refused.");
        }
        catch (RuleExpressionException error) when (error.Code == "RULE_EXPRESSION_TOO_COMPLEX")
        {
            Expect(error.Position == limit * 4 + 3, $"The depth failure must point at the bracket that goes too deep, not {error.Position}.");
        }
    }

    private static string Calls(int depth, string inner) => string.Concat(Enumerable.Repeat("abs(", depth)) + inner + new string(')', depth);

    private static void Expect(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private static void Expect(string text, Dictionary<string, RuleValueKind> kinds,
        Dictionary<string, RuleValue> values, RuleValueKind kind, string expected)
    {
        var node = RuleExpressionParser.Parse(text);
        var actualKind = RuleEvaluator.Check(node, kinds);
        var actual = RuleEvaluator.Evaluate(node, values).ToString();
        if (actualKind != kind || actual != expected)
            throw new InvalidOperationException($"'{text}' gave {actualKind} {actual}, expected {kind} {expected}.");
    }

    private static void ExpectFailure(string text, Dictionary<string, RuleValueKind> kinds, string code)
    {
        try
        {
            RuleEvaluator.Check(RuleExpressionParser.Parse(text), kinds);
        }
        catch (RuleExpressionException ex) when (ex.Code == code)
        {
            return;
        }

        throw new InvalidOperationException($"'{text}' should fail with {code}.");
    }
}
