using System.Text.Json;
using WellSiteAutoPilot.Application.Logic.Rules;
using WellSiteAutoPilot.ModuleSdk.Rules;

namespace WellSiteAutoPilot.ExecutionContractV2Tests;

/// <summary>
/// Runs the shared cases in tests/fixtures/rules-expression-names.json through the server's parser and reason templates.
/// The web app runs the same file through the name finder its renames use (rules-references.test.tsx), so a rename in the
/// editor rewrites exactly the names the server reads, and a change to either side fails CI until the other follows.
/// </summary>
internal static class RulesExpressionNameFixtureChecks
{
    public static void Run()
    {
        using var fixture = JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "rules-expression-names.json")));
        var expressions = fixture.RootElement.GetProperty("expressions").EnumerateArray().ToArray();
        var templates = fixture.RootElement.GetProperty("templates").EnumerateArray().ToArray();
        Expect(expressions.Length > 0 && templates.Length > 0, "rules-expression-names.json has no cases.");

        foreach (var item in expressions)
        {
            var text = item.GetProperty("expression").GetString() ?? string.Empty;
            var expected = item.GetProperty("names").EnumerateArray()
                .Select(name => Describe(name.GetProperty("name").GetString() ?? string.Empty, name.GetProperty("start").GetInt32(),
                    name.GetProperty("state").GetBoolean(), name.TryGetProperty("table", out var table) && table.GetBoolean()))
                .ToArray();
            var found = new List<(string Name, int Start, bool State, bool Table)>();
            Collect(RuleExpressionParser.Parse(text), false, false, found);
            var actual = found.OrderBy(name => name.Start).Select(name => Describe(name.Name, name.Start, name.State, name.Table)).ToArray();
            Expect(expected.SequenceEqual(actual, StringComparer.Ordinal),
                $"'{text}' reads [{string.Join(", ", actual)}], but the fixture says [{string.Join(", ", expected)}].");
        }

        foreach (var item in templates)
        {
            var text = item.GetProperty("template").GetString() ?? string.Empty;
            var expected = item.GetProperty("names").EnumerateArray()
                .Select(name => Describe(name.GetProperty("name").GetString() ?? string.Empty, name.GetProperty("state").GetBoolean()))
                .ToArray();
            var actual = RuleTemplate.Placeholders(text).Select(placeholder => Describe(placeholder.Name, placeholder.Previous)).ToArray();
            Expect(expected.SequenceEqual(actual, StringComparer.Ordinal),
                $"The reason '{text}' writes [{string.Join(", ", actual)}], but the fixture says [{string.Join(", ", expected)}].");
        }

        Console.WriteLine($"Rules expression name fixture checks passed: {expressions.Length} expressions and {templates.Length} reasons.");
    }

    private static string Describe(string name, int start, bool state, bool table) =>
        $"{name}@{start}{(state ? " (state)" : string.Empty)}{(table ? " (table)" : string.Empty)}";

    // A reason's placeholder is a run state when it is written {previous(Name)}.
    private static string Describe(string name, bool state) => name + (state ? " (state)" : string.Empty);

    // A name is a run state when it is the whole first argument of previous or hasPrevious, and a table when it is the first
    // argument of lookup or inTable; brackets add no node, so previous((Count)) still reads the state Count. The second
    // argument of lookup names a column of the table, which is no name of the module.
    private static void Collect(RuleNode node, bool state, bool table, List<(string Name, int Start, bool State, bool Table)> found)
    {
        switch (node)
        {
            case RuleReference reference:
                found.Add((reference.Name, reference.Position, state, table));
                break;
            case RuleUnary unary:
                Collect(unary.Operand, false, false, found);
                break;
            case RuleBinary binary:
                Collect(binary.Left, false, false, found);
                Collect(binary.Right, false, false, found);
                break;
            case RuleCall call:
                for (var i = 0; i < call.Arguments.Count; i++)
                {
                    if (call.Name == "lookup" && i == 1 && call.Arguments[i] is RuleReference) continue;
                    Collect(call.Arguments[i], i == 0 && (call.Name is "previous" or "hasprevious"),
                        i == 0 && (call.Name is "lookup" or "intable"), found);
                }
                break;
        }
    }

    private static void Expect(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
