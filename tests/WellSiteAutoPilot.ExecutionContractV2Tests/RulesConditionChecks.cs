using System.Text.Json;
using System.Text.Json.Nodes;
using WellSiteAutoPilot.Application.Logic;
using WellSiteAutoPilot.Application.Logic.Rules;
using WellSiteAutoPilot.Domain.Logic;
using WellSiteAutoPilot.Failures;
using WellSiteAutoPilot.ModuleSdk;
using WellSiteAutoPilot.ModuleSdk.Rules;

namespace WellSiteAutoPilot.ExecutionContractV2Tests;

/// <summary>
/// Yes or no calculations: a condition is named once and read by name in rules, reasons and state updates; it is worked out
/// with the calculations, kept apart from the numbers, checked by scenarios, and a package that uses one needs SDK 1.3.
/// A definition whose calculations are all numbers is exactly what it was.
/// </summary>
internal static class RulesConditionChecks
{
    private const string Conditions = """
        {
          "parameters": [ { "id": "Low", "unit": "%", "default": 60, "minimum": 0, "maximum": 100, "assignable": true } ],
          "calculations": [
            { "id": "PumpedOff", "expression": "Fill < Low", "unit": null, "kind": "bool" },
            { "id": "Shortfall", "expression": "Low - Fill", "unit": "%" },
            { "id": "Running", "expression": "Speed > 0", "unit": null, "kind": "bool" },
            { "id": "SlowDown", "expression": "PumpedOff and Running", "unit": null, "kind": "bool" }
          ],
          "state": [ { "name": "WasPumpedOff", "kind": "bool" } ],
          "rules": [
            {
              "id": "Slow", "when": "SlowDown", "reason": "Pumped off is {PumpedOff}, short by {Shortfall}.", "outcomeCode": "SLOW",
              "title": "Slow the pump", "set": { "WasPumpedOff": "PumpedOff" },
              "recommend": { "setpoint": "PumpSpeed", "valueExpression": "Speed - 1", "unit": "spm", "currentValue": "Speed", "minimum": 2, "maximum": 12, "maximumChange": null }
            },
            { "id": "Steady", "when": "not PumpedOff", "reason": "Pumped off is {PumpedOff}.", "outcomeCode": "STEADY", "title": null, "recommend": null,
              "set": { "WasPumpedOff": "PumpedOff" } }
          ]
        }
        """;

    private const string Numbers = """
        {
          "parameters": [ { "id": "Low", "unit": "%", "default": 60, "minimum": 0, "maximum": 100, "assignable": true } ],
          "calculations": [ { "id": "Shortfall", "expression": "Low - Fill", "unit": "%" } ],
          "rules": [ { "id": "Slow", "when": "Shortfall > 0", "reason": "Short.", "outcomeCode": "SLOW", "title": null, "recommend": null } ]
        }
        """;

    private static readonly RulesInput[] Inputs = [new("Fill", "%"), new("Speed", "spm")];
    private static readonly DateTimeOffset Today = new(2026, 12, 18, 12, 0, 0, TimeSpan.Zero);

    public static async Task RunAsync()
    {
        Engine();
        Validation();
        Shape();
        Scenarios();
        await PackageAsync();
        Console.WriteLine("Rules condition checks passed.");
    }

    private static void Engine()
    {
        var definition = RulesDefinition.Parse(Conditions);
        Expect(RulesEngine.Validate(definition, Inputs).Count == 0,
            "A valid definition with yes or no calculations: " + string.Join(", ", RulesEngine.Validate(definition, Inputs).Select(issue => issue.Code + " " + issue.Message)));

        var run = RulesEngine.Run(definition, Values(50m, 8m), new Dictionary<string, RuleValue>(), new RulesRunContext(Today));
        Expect(run is { OutcomeCode: "SLOW", RuleId: "Slow", Reason: "Pumped off is true, short by 10." }, "A rule reads a condition by name, and a reason shows it.");
        Expect(run.Conditions!.OrderBy(pair => pair.Key, StringComparer.Ordinal).SequenceEqual(
                [new("PumpedOff", true), new("Running", true), new KeyValuePair<string, bool>("SlowDown", true)]),
            "Each yes or no calculation is worked out, and a later one reads earlier ones.");
        Expect(run.Calculations.Keys.SequenceEqual(["Shortfall"]) && run.Calculations["Shortfall"] == 10m,
            "Numbers stay apart from conditions.");
        Expect(run.State!["WasPumpedOff"] == "true", "A state update reads a condition.");
        Expect(run.Trace.Any(step => step is { Kind: "calculation", Id: "PumpedOff", Detail: "true" }), "The trace shows each condition's value.");

        var steady = RulesEngine.Run(definition, Values(80m, 8m), new Dictionary<string, RuleValue>(), new RulesRunContext(Today));
        Expect(steady is { OutcomeCode: "STEADY", Reason: "Pumped off is false." } && !steady.Conditions!["PumpedOff"] &&
               steady.State!["WasPumpedOff"] == "false", "A false condition reads as false.");

        var stopped = RulesEngine.Run(definition, Values(50m, 0m), new Dictionary<string, RuleValue>(), new RulesRunContext(Today));
        Expect(stopped.OutcomeCode == RulesDefinition.NoMatchOutcome && stopped.Conditions!["PumpedOff"] && !stopped.Conditions!["SlowDown"],
            "Conditions combine with and, or and not.");

        var plain = RulesEngine.Run(RulesDefinition.Parse(Numbers), Values(50m, 8m), new Dictionary<string, RuleValue>(), new RulesRunContext(Today));
        Expect(plain.Conditions is { Count: 0 } && plain.Calculations["Shortfall"] == 10m, "A module without conditions works out its numbers as before.");
    }

    private static void Validation()
    {
        var definition = RulesDefinition.Parse(Conditions);
        Reject(Calculation(definition, 0, item => item with { Expression = "Low - Fill" }), "RULE_EXPRESSION_TYPE", "calculations[0].expression");
        Reject(Calculation(definition, 1, item => item with { Expression = "Fill < Low" }), "RULE_EXPRESSION_TYPE", "calculations[1].expression");
        Reject(Calculation(definition, 0, item => item with { Unit = "%" }), "RULES_CALCULATION_UNIT", "calculations[0].unit");
        Reject(Calculation(definition, 0, item => item with { Kind = "text" }), "RULES_CALCULATION_KIND_INVALID", "calculations[0].kind");
        Reject(Calculation(definition, 1, item => item with { Expression = "PumpedOff + 1" }), "RULE_EXPRESSION_TYPE", "calculations[1].expression");
        Expect(RulesEngine.Validate(Calculation(definition, 0, item => item with { Kind = RulesCalculation.NumberKind, Expression = "Low - Fill" }), Inputs)
                .Any(issue => issue.Path == "rules[1].when"),
            "A rule that reads a calculation as yes or no is refused once the calculation is a number.");

        var limited = definition with
        {
            Rules = [definition.Rules[0] with { Recommend = definition.Rules[0].Recommend! with { MinimumFrom = "PumpedOff" } }, definition.Rules[1]]
        };
        Reject(limited, "RULE_EXPRESSION_UNKNOWN_NAME", "rules[0].recommend.minimumFrom");
    }

    private static void Shape()
    {
        var definition = RulesDefinition.Parse(Conditions);
        var json = definition.ToJson();
        var written = JsonNode.Parse(json)!["calculations"]!.AsArray();
        var condition = written[0]!.AsObject();
        var number = written[1]!.AsObject();
        Expect((string?)condition["kind"] == "bool" && condition.ContainsKey("unit") && condition["unit"] is null &&
               !number.ContainsKey("kind") && (string?)number["unit"] == "%",
            "A yes or no calculation writes its kind; a number calculation writes none: " + json);
        Expect(RulesDefinition.Parse(json) is { } again && again.Calculations.Select(item => item.EffectiveKind)
                .SequenceEqual(["bool", "number", "bool", "bool"]), "The kind survives a round trip.");

        var catalogue = RulesDiagnostics.Analyze(Conditions, Inputs).Catalogue;
        Expect(catalogue.Calculations.Select(item => (item.Id, item.EffectiveKind)).SequenceEqual(
                [("PumpedOff", "bool"), ("Shortfall", "number"), ("Running", "bool"), ("SlowDown", "bool")]),
            "The editor's catalogue tells a condition from a number.");
        Expect(RulesSyntax.CalculationKinds.SequenceEqual([RulesCalculation.NumberKind, RulesCalculation.BoolKind]),
            "The published kinds are number and bool.");
    }

    private static void Scenarios()
    {
        var definition = RulesDefinition.Parse(Conditions);
        var passing = Case("short") with
        {
            ExpectedOutcome = "SLOW",
            ExpectedConditions = new Dictionary<string, bool> { ["PumpedOff"] = true, ["SlowDown"] = true },
            ExpectedCalculations = new Dictionary<string, decimal> { ["Shortfall"] = 10m }
        };
        var evidence = GuidedRulesCases.Run(definition, Inputs, [passing]).Single();
        Expect(evidence.ExpectedConditions!.Count == 2 && evidence.Conditions!["PumpedOff"] && evidence.Calculations.Keys.SequenceEqual(["Shortfall"]),
            "The evidence keeps the conditions beside what was expected.");
        Expect(GuidedRulesCases.ToJson([evidence]).Contains("\"conditions\":{\"PumpedOff\":true,\"Running\":true,\"SlowDown\":true}", StringComparison.Ordinal),
            "The evidence is written with the conditions.");

        Fails(definition, passing with { ExpectedConditions = new Dictionary<string, bool> { ["PumpedOff"] = false } },
            GuidedRulesCases.ExpectationFailed, "expected PumpedOff to be false but it was true");
        Fails(definition, passing with { ExpectedConditions = null, ExpectedCalculations = new Dictionary<string, decimal> { ["PumpedOff"] = 1m } },
            GuidedRulesCases.CasesInvalid, "'PumpedOff' is a yes or no calculation; expect it to be true or false.");
        Fails(definition, passing with { ExpectedConditions = new Dictionary<string, bool> { ["Shortfall"] = true } },
            GuidedRulesCases.CasesInvalid, "'Shortfall' is a number calculation; expect its value.");
        Fails(definition, passing with { ExpectedConditions = new Dictionary<string, bool> { ["Ghost"] = true } },
            GuidedRulesCases.CasesInvalid, "'Ghost' is not a yes or no calculation of this module.");

        var quiet = GuidedRulesCases.Run(RulesDefinition.Parse(Numbers), Inputs, [Case("plain")]).Single();
        Expect(quiet.Conditions is null && !GuidedRulesCases.ToJson([quiet]).Contains("onditions", StringComparison.Ordinal),
            "A module without conditions writes the evidence it always did.");
    }

    private static async Task PackageAsync()
    {
        var manifest = Manifest(GuidedContractDraft.UnsetEntryPoint, "1.1.0");
        var built = await RulesPackageBuilder.BuildAsync(manifest, RulesDefinition.Parse(Conditions));
        Expect(built.Package.Manifest is { EntryPoint: RulesDefinition.EntryPoint, MinimumSdkVersion: "1.3.0" },
            "A module with a yes or no calculation keeps its entry point and needs SDK 1.3.");
        var plain = await RulesPackageBuilder.BuildAsync(manifest, RulesDefinition.Parse(Numbers));
        Expect(plain.Package.Manifest.MinimumSdkVersion == "1.1.0", "A module of numbers only is packaged as before.");
        try
        {
            LogicModulePackageCompatibility.ValidateHost(built.Package.Manifest, LogicRuntimeKind.DotNet, "1.2.0");
            throw new InvalidOperationException("A host older than SDK 1.3 must refuse a module with yes or no calculations.");
        }
        catch (WellSiteAutoPilotException error) when (error.Code == "MODULE_SDK_INCOMPATIBLE") { }

        // A package that understates the SDK its definition needs is refused when it is read, not misread by an older worker.
        await RejectAsync(() => LoadAsync(Conditions, "1.1.0"), "MODULE_DECLARATIVE_CONTRACT_INVALID");
        var module = await LoadAsync(Conditions, "1.3.0");
        var asset = Guid.NewGuid();
        var result = await module.ExecuteAsync(new LogicModuleExecutionContext(Guid.NewGuid(), module.Identity, "corr", Today, "{}",
            [new("well", asset, "{}")],
            [
                new("fill", asset, "Fill", 50m, "%", Today.AddMinutes(-5), "Good", "fixture"),
                new("speed", asset, "Speed", 8m, "spm", Today.AddMinutes(-5), "Good", "fixture")
            ]));
        Expect(result.OutcomeCode == "SLOW" && result.StateUpdates["WasPumpedOff"] == "true" &&
               result.EngineeringResults.Select(item => item.Quantity).SequenceEqual(["Shortfall"]),
            "A hosted run decides on its conditions and reports only numbers with units as engineering results.");
    }

    private static RulesDefinition Calculation(RulesDefinition definition, int index, Func<RulesCalculation, RulesCalculation> change) =>
        definition with { Calculations = definition.Calculations.Select((item, at) => at == index ? change(item) : item).ToArray() };

    private static LogicModuleManifest Manifest(string entryPoint, string sdk) =>
        new(1, "guided.conditions", "1.0.0", "Conditions", "Test", LogicRuntimeKind.DotNet, ExecutionProfile.ScheduledOneShot, entryPoint, sdk,
            [new("well", 1, 1, null, [])],
            [new("fill", "well", "Fill", "Current", "%", 3600, false), new("speed", "well", "Speed", "Current", "spm", 3600, false)], []);

    private static async Task<DeclarativeRulesModule> LoadAsync(string definition, string sdk)
    {
        var manifest = Manifest(RulesDefinition.EntryPoint, sdk) with
        {
            ParameterSchema = JsonSerializer.Deserialize<JsonElement>(DeclarativeRulesModule.ParameterSchemaJson(RulesDefinition.Parse(definition)))
        };
        using var bytes = new MemoryStream(RulesModuleChecks.Pack(manifest, definition));
        var inspected = await LogicModulePackageReader.ReadAsync(bytes);
        return inspected.RulesModule ?? throw new InvalidOperationException("A rules package must load a rules module.");
    }

    private static RulesCase Case(string name) =>
        new(name, new Dictionary<string, decimal> { ["Fill"] = 50m, ["Speed"] = 8m }, new Dictionary<string, decimal>(), null);

    private static Dictionary<string, RuleValue> Values(decimal fill, decimal speed) =>
        new(StringComparer.Ordinal) { ["Fill"] = RuleValue.OfNumber(fill), ["Speed"] = RuleValue.OfNumber(speed) };

    private static void Reject(RulesDefinition definition, string code, string path)
    {
        var issues = RulesEngine.Validate(definition, Inputs);
        Expect(issues.Any(issue => issue.Code == code && issue.Path == path),
            "Expected " + code + " at " + path + " but got " + string.Join(", ", issues.Select(issue => issue.Code + " at " + issue.Path)));
    }

    private static void Fails(RulesDefinition definition, RulesCase scenario, string code, string message)
    {
        try
        {
            GuidedRulesCases.Run(definition, Inputs, [scenario]);
        }
        catch (WellSiteAutoPilotException error) when (error.Code == code && error.Message.Contains(message, StringComparison.Ordinal)) { return; }
        catch (WellSiteAutoPilotException error)
        {
            throw new InvalidOperationException("Expected " + code + " with '" + message + "' but got " + error.Code + ": " + error.Message);
        }

        throw new InvalidOperationException("Expected " + code + " with '" + message + "' for scenario '" + scenario.Name + "'.");
    }

    private static async Task RejectAsync(Func<Task> operation, string code)
    {
        try { await operation(); }
        catch (WellSiteAutoPilotException error) when (error.Code == code) { return; }
        throw new InvalidOperationException("Expected rejection: " + code);
    }

    private static void Expect(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
