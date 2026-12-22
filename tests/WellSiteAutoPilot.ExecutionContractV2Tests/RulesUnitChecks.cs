using System.Text.Json;
using WellSiteAutoPilot.Application.Logic.Rules;

namespace WellSiteAutoPilot.ExecutionContractV2Tests;

/// <summary>
/// Unit warnings: a formula that puts together numbers in different units, or works out in another unit than the one
/// declared for it. Units are labels a run never converts, so these are warnings in the Editor tab's problems, never
/// validation issues, and a module with them still saves and runs. The shared cases in tests/fixtures/rules-unit-warnings.json
/// run here through RulesUnits and on the web through the expression check (rules-unit-warnings.test.tsx).
/// </summary>
internal static class RulesUnitChecks
{
    private const string Mixed = """
        {
          "parameters": [
            { "id": "MaxFill", "unit": "%", "default": 90, "minimum": 0, "maximum": 100, "assignable": true },
            { "id": "Gap", "unit": "spm", "default": 2, "minimum": 0, "maximum": 5, "assignable": true }
          ],
          "calculations": [
            { "id": "Room", "expression": "MaxFill - Fill", "unit": "%" },
            { "id": "Mixed", "expression": "Fill + Speed", "unit": "%" },
            { "id": "Hours", "expression": "Room + 1", "unit": "h" },
            { "id": "Fraction", "expression": "Fill / 100", "unit": "fraction" },
            { "id": "Busy", "expression": "Fill > 50", "unit": null, "kind": "bool" }
          ],
          "state": [ { "name": "LastFill", "kind": "number" } ],
          "constraints": [ "MaxFill > Gap" ],
          "audits": [ { "id": "Range", "onFail": { "outcomeCode": "HOLD" }, "check": "Fill <= MaxFill + Gap" } ],
          "rules": [
            { "id": "Slow", "when": "Room < 0 and Speed > MaxFill", "reason": "Over by {Room}.", "outcomeCode": "SLOW", "title": null,
              "recommend": { "setpoint": "PumpSpeed", "valueExpression": "Speed - Gap", "unit": "Hz", "currentValue": "Speed", "minimum": 2, "maximum": 12, "maximumChange": null },
              "set": { "LastFill": "Fill + Gap" } },
            { "id": "Retune", "when": "true", "reason": "Retune around {Speed}.", "outcomeCode": "RETUNE", "title": "Retune speeds",
              "reasonCode": "RETUNED", "recommend": null,
              "group": {
                "members": [
                  { "setpoint": "VFDMin", "valueExpression": "Speed - 1", "unit": "spm", "currentValue": "Speed", "minimum": 2, "maximum": 12, "maximumChange": null },
                  { "setpoint": "VFDMax", "valueExpression": "Fill", "unit": "spm", "currentValue": "Speed", "minimum": 2, "maximum": 12, "maximumChange": null }
                ],
                "invariants": [
                  { "id": "Window", "expression": "VFDMax - VFDMin >= Fill", "reason": "The window is too narrow.", "outcomeCode": "HOLD_WINDOW", "reasonCode": "WINDOW_TOO_NARROW" }
                ]
              } }
          ]
        }
        """;

    private static readonly RulesInput[] Inputs = [new("Fill", "%"), new("Speed", "spm")];

    public static void Run()
    {
        SharedCases();
        Definition();
        Diagnostics();
        Console.WriteLine("Rules unit checks passed.");
    }

    private static void SharedCases()
    {
        using var fixture = JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "rules-unit-warnings.json")));
        var units = fixture.RootElement.GetProperty("units").EnumerateObject()
            .ToDictionary(unit => unit.Name, unit => unit.Value.GetString() ?? string.Empty, StringComparer.Ordinal);
        var tables = new Dictionary<string, RulesTableUnits>(StringComparer.Ordinal);
        if (fixture.RootElement.TryGetProperty("tables", out var listed))
            foreach (var table in listed.EnumerateObject())
                tables[table.Name] = new(table.Value.GetProperty("key").GetString(),
                    table.Value.GetProperty("columns").EnumerateObject().Where(column => column.Value.ValueKind == JsonValueKind.String)
                        .ToDictionary(column => column.Name, column => column.Value.GetString()!, StringComparer.Ordinal));
        var cases = fixture.RootElement.GetProperty("cases").EnumerateArray().ToArray();
        Expect(cases.Length > 0, "rules-unit-warnings.json has no cases.");
        foreach (var item in cases)
        {
            var text = item.GetProperty("expression").GetString() ?? string.Empty;
            var unit = item.GetProperty("unit").ValueKind == JsonValueKind.Null ? null : item.GetProperty("unit").GetString();
            var expected = item.GetProperty("mismatches").EnumerateArray()
                .Select(mismatch => new RulesUnitMismatch(mismatch.GetProperty("position").GetInt32(),
                    mismatch.GetProperty("left").GetString() ?? string.Empty, mismatch.GetProperty("right").GetString() ?? string.Empty))
                .ToArray();
            var (found, mismatches) = RulesUnits.Infer(RuleExpressionParser.Parse(text), units, tables);
            Expect(found == unit && expected.SequenceEqual(mismatches),
                $"'{text}' works out in {found ?? "no unit"} with [{string.Join(", ", mismatches)}], but the fixture says {unit ?? "no unit"} with [{string.Join(", ", expected.AsEnumerable())}].");
        }
    }

    private static void Definition()
    {
        var definition = RulesDefinition.Parse(Mixed);
        var issues = RulesEngine.Validate(definition, Inputs);
        Expect(issues.Count == 0, "Units never make a definition invalid: " + string.Join(", ", issues.Select(issue => issue.Code + " at " + issue.Path)));

        var warnings = RulesUnits.Warnings(definition, Inputs);
        var seen = warnings.Select(warning => $"{warning.Code} {warning.Path} {warning.Start}-{warning.End}").ToArray();
        string[] expected =
        [
            Mismatch("calculations[1].expression", "Fill + Speed", "+"),
            $"{RulesUnits.DeclaredCode} calculations[2].expression 0-8",
            Mismatch("rules[0].when", "Room < 0 and Speed > MaxFill", ">"),
            $"{RulesUnits.DeclaredCode} rules[0].recommend.valueExpression 0-11",
            $"{RulesUnits.DeclaredCode} rules[1].group.members[1].valueExpression 0-4",
            Mismatch("rules[1].group.invariants[0].expression", "VFDMax - VFDMin >= Fill", ">="),
            Mismatch("rules[0].set.LastFill", "Fill + Gap", "+"),
            Mismatch("constraints[0]", "MaxFill > Gap", ">"),
            Mismatch("audits[0].check", "Fill <= MaxFill + Gap", "+"),
        ];
        Expect(expected.Order(StringComparer.Ordinal).SequenceEqual(seen.Order(StringComparer.Ordinal), StringComparer.Ordinal),
            "The unit warnings were [" + string.Join("; ", seen) + "].");
        Expect(warnings.Single(warning => warning.Path == "calculations[2].expression").Message == "This works out in %, but its unit is h." &&
               warnings.Single(warning => warning.Path == "calculations[1].expression").Message == "This mixes % with spm. Check the units.",
            "A unit warning says which units it found.");

        var clean = RulesDefinition.Parse(Mixed.Replace("Fill + Speed", "Fill + 1").Replace("Room + 1\", \"unit\": \"h\"", "Room + 1\", \"unit\": \"%\""));
        Expect(RulesUnits.Warnings(clean, Inputs).All(warning => !warning.Path.StartsWith("calculations", StringComparison.Ordinal)),
            "A conversion such as Fill / 100, a condition and matching units do not warn.");
        var broken = RulesDefinition.Parse(Mixed.Replace("Fill + Speed", "Fill + ("));
        Expect(RulesUnits.Warnings(broken, Inputs).All(warning => warning.Path != "calculations[1].expression"),
            "A formula that does not parse is left to validation.");
        var unitless = RulesUnits.Warnings(definition, [new("Fill", null), new("Speed", " ")]);
        Expect(!unitless.Any(warning => warning.Path == "calculations[1].expression"), "An input without a unit is never a mismatch.");
    }

    private static void Diagnostics()
    {
        var analysis = RulesDiagnostics.Analyze(Mixed, Inputs);
        Expect(analysis.Diagnostics.Count == 9 && analysis.Diagnostics.All(item => item.Severity == RulesDiagnostics.Warning) &&
               analysis.Diagnostics.Any(item => item.Code == RulesUnits.MismatchCode && item.Path == "constraints[0]" && item.Start == 8 && item.End == 9),
            "The Editor tab lists unit warnings as warnings, where they are: " +
            string.Join("; ", analysis.Diagnostics.Select(item => $"{item.Severity} {item.Code} {item.Path} {item.Start}-{item.End}")));
        var both = RulesDiagnostics.Analyze(Mixed.Replace("Room < 0 and", "Room < 0 and Nope and"), Inputs);
        Expect(both.Diagnostics.Any(item => item.Severity == RulesDiagnostics.Error && item.Code == "RULE_EXPRESSION_UNKNOWN_NAME") &&
               both.Diagnostics.Any(item => item.Severity == RulesDiagnostics.Warning),
            "Errors and unit warnings are listed together.");
    }

    private static string Mismatch(string path, string expression, string at)
    {
        var start = expression.IndexOf(" " + at + " ", StringComparison.Ordinal) + 1;
        return $"{RulesUnits.MismatchCode} {path} {start}-{start + at.Length}";
    }

    private static void Expect(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
