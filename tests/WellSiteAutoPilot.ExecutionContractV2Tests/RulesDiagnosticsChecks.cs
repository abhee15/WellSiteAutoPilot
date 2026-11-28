using WellSiteAutoPilot.Application.Logic.Rules;

namespace WellSiteAutoPilot.ExecutionContractV2Tests;

internal static class RulesDiagnosticsChecks
{
    private const string Template = """
        {
          "parameters": [
            { "id": "LowFillage", "unit": "%", "default": 70, "minimum": 0, "maximum": 100, "assignable": true }
          ],
          "calculations": [
            { "id": "Shortfall", "expression": "LowFillage - PumpFillage", "unit": "%" }
          ],
          "rules": [
            {
              "id": "SlowDown",
              "when": "WHEN",
              "reason": "Fillage is below the limit.",
              "outcomeCode": "SLOW_PUMP",
              "title": null,
              "recommend": null
            }
          ]
        }
        """;

    private static readonly RulesInput[] Inputs = [new("PumpFillage", "%"), new("CurrentSpeed", "spm")];

    public static void Run()
    {
        var clean = Analyze("Shortfall > 0 and CurrentSpeed > 3");
        if (clean.Diagnostics.Count != 0)
            throw new InvalidOperationException("A valid definition must have no diagnostics: " + clean.Diagnostics[0].Message);
        var catalogue = clean.Catalogue;
        if (catalogue.Inputs.Count != 2 || catalogue.Parameters.Single().Id != "LowFillage" ||
            catalogue.Calculations.Single().Id != "Shortfall" ||
            catalogue.Functions.Count != RuleEvaluator.FunctionNames.Count || catalogue.Operators.Count == 0)
            throw new InvalidOperationException("The catalogue must list the module's names and the language's functions and operators.");
        var signatures = catalogue.Functions.ToDictionary(function => function.Name, function => function.Signature);
        if (signatures["min"] != "min(a, b, ...)" || signatures["round"] != "round(value, decimals?)" ||
            signatures["if"] != "if(condition, then, otherwise)")
            throw new InvalidOperationException("Function signatures must come from the declared parameters.");
        foreach (var op in catalogue.Operators)
            RuleExpressionParser.Parse(op.Symbol == "not" ? "not a" : $"a {op.Symbol} b");

        ExpectAt("Shortfall > 0 and Speed > 3", "RULE_EXPRESSION_UNKNOWN_NAME", "Speed");
        ExpectAt("Shortfall + 1", "RULE_EXPRESSION_TYPE", "Shortfall + 1");
        ExpectAt("1 + (Shortfall > 0)", "RULE_EXPRESSION_TYPE", "+");
        ExpectAt("Shortfall > 0 and Shortfall", "RULE_EXPRESSION_TYPE", "and");
        ExpectAt("Shortfall > 0 and sqrt(2) > 1", "RULE_EXPRESSION_UNKNOWN_FUNCTION", "sqrt");
        ExpectAt("max(1) > 0", "RULE_EXPRESSION_ARGUMENTS", "max");
        ExpectAt("Shortfall > 0 #", "RULE_EXPRESSION_SYNTAX", "#");
        ExpectAt("Shortfall == \"high", "RULE_EXPRESSION_SYNTAX", "\"high");

        var ended = Analyze("Shortfall >").Diagnostics.Single();
        if (ended.Start != 11 || ended.End != 11)
            throw new InvalidOperationException("An expression that ends too soon must point at its end.");

        var unsaved = RulesDiagnostics.Analyze("{ \"parameters\": [", Inputs);
        if (unsaved.Diagnostics.Single() is not { Code: "RULES_DEFINITION_INVALID", Path: "", Start: null, End: null })
            throw new InvalidOperationException("Text that is not a definition must be one diagnostic without a position.");
        if (unsaved.Catalogue.Functions.Count == 0 || unsaved.Catalogue.Inputs.Count != 2)
            throw new InvalidOperationException("Autocomplete must keep working while the text is not valid.");

        var unknownInput = RulesDiagnostics.Analyze(Template.Replace("WHEN", "PumpFillage < 10"), [new("Other", null)]);
        if (!unknownInput.Diagnostics.Any(item => item.Path == "rules[0].when" && item.Code == "RULE_EXPRESSION_UNKNOWN_NAME"))
            throw new InvalidOperationException("Inputs come from the request, not from a saved draft.");
    }

    private static RulesDiagnosticsResult Analyze(string when) => RulesDiagnostics.Analyze(Template.Replace("WHEN", when.Replace("\"", "\\\"")), Inputs);

    private static void ExpectAt(string when, string code, string marked)
    {
        var diagnostic = Analyze(when).Diagnostics.Single();
        var start = when.IndexOf(marked, StringComparison.Ordinal);
        if (diagnostic.Code != code || diagnostic.Path != "rules[0].when" || diagnostic.Severity != RulesDiagnostics.Error ||
            diagnostic.Start != start || diagnostic.End != start + marked.Length)
            throw new InvalidOperationException($"'{when}' must be {code} at {start}, was {diagnostic}.");
    }
}