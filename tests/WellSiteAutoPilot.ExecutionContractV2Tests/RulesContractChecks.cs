using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using WellSiteAutoPilot.Application.Logic.Rules;

namespace WellSiteAutoPilot.ExecutionContractV2Tests;

/// <summary>
/// Holds the published rules contract (modules/authoring/schemas) to the code it describes. The checked-in files must be
/// exactly what <see cref="RulesContract"/> produces now, so a change to a rules record, an engine limit or the function
/// list fails here until the contract, and the web types generated from it, are regenerated and committed. A complete
/// definition (tests/fixtures/rules-definition-complete.json) must be valid, use every property the schema lists and read
/// back unchanged; the web app reads and writes the same file, so the two can't disagree about a field without CI failing.
/// </summary>
internal static class RulesContractChecks
{
    public static void Run()
    {
        ContractIsCurrent();
        CompleteDefinition();
        PatternsMatchTheEngine();
        Console.WriteLine("Rules contract checks passed.");
    }

    private static void ContractIsCurrent()
    {
        foreach (var (name, expected) in RulesContract.Files())
        {
            var path = Path.Combine(AppContext.BaseDirectory, "rules-contract", name);
            Expect(File.Exists(path), $"{RulesContract.Folder}/{name} is missing. Run: {RulesContract.RegenerateCommand}");
            var actual = File.ReadAllText(path).ReplaceLineEndings("\n");
            Expect(actual == expected,
                $"{RulesContract.Folder}/{name} is out of date with the C# rules code. Run: {RulesContract.RegenerateCommand}\n{FirstDifference(actual, expected)}");
        }
    }

    // Names the first line that differs, with the lines around it, so the change is clear from the log alone.
    private static string FirstDifference(string actual, string expected)
    {
        var have = actual.Split('\n');
        var want = expected.Split('\n');
        var line = 0;
        while (line < have.Length && line < want.Length && have[line] == want[line]) line++;
        var from = Math.Max(0, line - 3);
        string Around(string[] lines) => string.Join("\n", lines.Skip(from).Take(line - from + 4).Select((text, i) => $"{from + i + 1,5}: {text}"));
        return $"First difference at line {line + 1}.\nChecked in:\n{Around(have)}\nGenerated:\n{Around(want)}";
    }

    private static void CompleteDefinition()
    {
        var fixture = JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "rules-definition-complete.json")))!;
        var text = fixture["definition"]!.ToJsonString();
        var inputs = fixture["inputs"]!.AsArray()
            .Select(input => new RulesInput(input!["name"]!.GetValue<string>(), input["unit"]?.GetValue<string>())).ToArray();

        var definition = RulesDefinition.Parse(text);
        var issues = RulesEngine.Validate(definition, inputs);
        Expect(issues.Count == 0, "The complete definition must be valid: " + string.Join("; ", issues.Select(issue => $"{issue.Path} {issue.Code}")));
        Expect(JsonNode.DeepEquals(JsonNode.Parse(definition.ToJson()), fixture["definition"]),
            "The complete definition must be in the form the server writes, so it reads back unchanged.");

        var schema = RulesContract.DefinitionSchema();
        var used = new HashSet<string>(StringComparer.Ordinal);
        Visit(schema, schema, "definition", fixture["definition"], used);
        var listed = Properties(schema, "definition")
            .Concat(schema["$defs"]!.AsObject().SelectMany(def => Properties(def.Value!, def.Key)));
        var unused = listed.Where(property => !used.Contains(property)).ToList();
        Expect(unused.Count == 0, "tests/fixtures/rules-definition-complete.json must use every property of the schema; missing: " + string.Join(", ", unused));
    }

    private static IEnumerable<string> Properties(JsonNode type, string name) =>
        type["properties"]!.AsObject().Select(property => name + "." + property.Key);

    // Walks the instance alongside its schema and notes each schema property it sets, by the record it belongs to.
    private static void Visit(JsonObject schema, JsonNode node, string name, JsonNode? instance, HashSet<string> used)
    {
        if (instance is null) return;
        if (node["$ref"] is { } reference)
        {
            var defName = reference.GetValue<string>()["#/$defs/".Length..];
            Visit(schema, schema["$defs"]![defName]!, defName, instance, used);
            return;
        }

        if (node["anyOf"] is JsonArray options)
        {
            foreach (var option in options.Where(option => option?["$ref"] is not null)) Visit(schema, option!, name, instance, used);
            return;
        }

        if (instance is JsonArray items && node["items"] is { } itemSchema)
        {
            foreach (var item in items) Visit(schema, itemSchema, name, item, used);
            return;
        }

        if (instance is JsonObject value && node["properties"] is JsonObject properties)
        {
            foreach (var (key, child) in value)
            {
                Expect(properties[key] is not null, $"{name}.{key} in the complete definition is not in the schema.");
                used.Add(name + "." + key);
                Visit(schema, properties[key]!, name, child, used);
            }
        }
    }

    private static readonly string[] NameSections = ["valid", "invalid", "reservedForExpressions"];

    // The published patterns are what the web app checks names with, so they must accept exactly what the engine does.
    private static void PatternsMatchTheEngine()
    {
        using var names = JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "logic-names.json")));
        var identifiers = NameSections
            .SelectMany(section => names.RootElement.GetProperty(section).EnumerateArray().Select(item => item.GetString()!))
            .Append("Fill\n");
        Agree(RulesSyntax.IdentifierPattern, RulesSyntax.IsIdentifier, identifiers);
        Agree(RulesSyntax.CodePattern, RulesSyntax.IsCode,
            ["HOLD", "CHANGE_SETPOINT", "X", "A1_B2", new string('A', 128), new string('A', 129), "hold", "1HOLD", "_HOLD", "HOLD-1", "HOLD ", "", "HOLD\n"]);
        Agree(RulesSyntax.AlarmIdPattern, RulesSyntax.IsAlarmId,
            ["comms", "high-fill", "A_1", "-x", new string('a', 64), new string('a', 65), "a b", "a.b", "", "a\n"]);
    }

    private static void Agree(string pattern, Func<string, bool> engine, IEnumerable<string> cases)
    {
        foreach (var value in cases)
        {
            var published = Regex.Match(value, pattern).Value == value && value.Length > 0;
            Expect(published == engine(value), $"Pattern {pattern} and the engine disagree about '{value}'.");
        }
    }

    private static void Expect(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
