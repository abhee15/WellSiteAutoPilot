using System.Text.Json;
using WellSiteAutoPilot.Application.Logic.Rules;

namespace WellSiteAutoPilot.ExecutionContractV2Tests;

/// <summary>
/// Runs the shared naming cases in tests/fixtures/logic-names.json through the server's validation. The web app runs the
/// same file through its own name check (rulesModel.test.tsx), so a name the editor accepts at entry is one the server
/// accepts at save, and a change to either side fails CI until the other follows.
/// </summary>
internal static class RulesNameFixtureChecks
{
    private static readonly string[] Inputs = ["Fill"];

    public static void Run()
    {
        using var fixture = JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "logic-names.json")));
        var valid = Names(fixture, "valid");
        var invalid = Names(fixture, "invalid");
        var reserved = Names(fixture, "reservedForExpressions");

        // Every function the engine knows must be listed, so the web app's reserved list is held to the same set.
        var listed = reserved.ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var function in RuleEvaluator.FunctionNames)
            Expect(listed.Contains(function), $"Function '{function}' is missing from logic-names.json reservedForExpressions.");

        foreach (var name in valid)
        {
            Expect(!RuleIdRejected(name), $"Rule name '{name}' should be accepted.");
            Expect(!CalculationIdRejected(name), $"Calculation name '{name}' should be accepted.");
        }

        foreach (var name in invalid)
        {
            Expect(RuleIdRejected(name), $"Rule name '{name}' should be rejected.");
            Expect(CalculationIdRejected(name), $"Calculation name '{name}' should be rejected.");
        }

        // A rule name is a label, so a keyword or function name is fine there; a calculation is read by expressions, so not.
        foreach (var name in reserved)
        {
            Expect(!RuleIdRejected(name), $"Rule name '{name}' should be accepted.");
            Expect(CalculationIdRejected(name), $"Calculation name '{name}' should be rejected.");
        }

        Console.WriteLine("Rules name fixture checks passed.");
    }

    private static string[] Names(JsonDocument fixture, string section)
    {
        var names = fixture.RootElement.GetProperty(section).EnumerateArray().Select(item => item.GetString() ?? string.Empty).ToArray();
        Expect(names.Length > 0, $"logic-names.json has no {section} cases.");
        return names;
    }

    private static bool RuleIdRejected(string name) => Rejected(Definition("Total", name));

    private static bool CalculationIdRejected(string name) => Rejected(Definition(name, "Report"));

    private static RulesDefinition Definition(string calculation, string rule) => new(
        [],
        [new RulesCalculation(calculation, "Fill + 1", null)],
        [new RulesRule(rule, "Fill > 0", "Fill is above zero.", "FILL_ABOVE_ZERO", null)]);

    private static bool Rejected(RulesDefinition definition) =>
        RulesEngine.Validate(definition, Inputs).Any(issue => issue.Code == "RULES_ID_INVALID");

    private static void Expect(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
