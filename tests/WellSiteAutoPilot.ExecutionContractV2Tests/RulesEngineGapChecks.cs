using WellSiteAutoPilot.Application.Logic.Rules;
using WellSiteAutoPilot.ModuleSdk.Rules;

namespace WellSiteAutoPilot.ExecutionContractV2Tests;

/// <summary>Optional settings, the empty history window hold, parse messages, saved previous state and inputs in group invariants.</summary>
internal static class RulesEngineGapChecks
{
    private const string Capped = """
        {
          "parameters": [ { "id": "Cap", "unit": "spm", "default": null, "minimum": null, "maximum": null, "assignable": false, "optional": true } ],
          "calculations": [],
          "state": [ { "name": "Last", "kind": "number" } ],
          "rules": [
            { "id": "Capped", "when": "hasValue(Cap)", "reason": "Capped at {Cap}.", "outcomeCode": "CAPPED", "title": null, "recommend": null, "set": { "Last": "Target" } },
            { "id": "Free", "when": "true", "reason": "No cap.", "outcomeCode": "FREE", "title": null, "recommend": null }
          ]
        }
        """;

    private const string Spread = """
        {
          "parameters": [ { "id": "Gap", "unit": "spm", "default": 2, "minimum": 0, "maximum": 10, "assignable": false } ],
          "calculations": [],
          "rules": [
            {
              "id": "Retune", "when": "true", "reason": "Retune.", "outcomeCode": "RETUNE", "title": "Retune", "reasonCode": "RETUNED",
              "group": {
                "members": [
                  { "setpoint": "VFDMinSPM", "valueExpression": "Target - 1", "unit": "spm", "currentValue": "MinSpm", "minimum": 0, "maximum": 20, "maximumChange": null },
                  { "setpoint": "VFDMaxSPM", "valueExpression": "Target + 1", "unit": "spm", "currentValue": "MaxSpm", "minimum": 0, "maximum": 20, "maximumChange": null }
                ],
                "invariants": [
                  { "id": "Ceiling", "expression": "VFDMaxSPM <= Limit + Gap", "reason": "Max {VFDMaxSPM} exceeds limit {Limit} plus {Gap}.", "outcomeCode": "HOLD_CEILING", "reasonCode": "OVER_LIMIT" }
                ]
              }
            }
          ]
        }
        """;

    private static readonly RulesInput[] SpreadInputs = [new("Target", "spm"), new("MinSpm", "spm"), new("MaxSpm", "spm"), new("Limit", "spm")];

    public static void Run()
    {
        OptionalSettings();
        EmptyHistory();
        ParseMessages();
        PreviousState();
        InvariantInputs();
    }

    private static void OptionalSettings()
    {
        var definition = RulesDefinition.Parse(Capped);
        RulesInput[] inputs = [new("Target", "spm")];
        Expect(RulesEngine.Validate(definition, inputs).Count == 0, "An optional setting with no default must validate.");

        var without = RulesEngine.Run(definition, Numbers(("Target", 5m)), Numbers());
        Expect(without.OutcomeCode == "FREE", "A setting nobody chose is absent, so hasValue is false.");
        var chosen = RulesEngine.Run(definition, Numbers(("Target", 5m)), Numbers(("Cap", 6m)));
        Expect(chosen.OutcomeCode == "CAPPED" && chosen.Reason == "Capped at 6.", "A chosen optional setting is present, so hasValue is true.");

        var withDefault = definition with { Parameters = [definition.Parameters[0] with { Default = 3m }] };
        Expect(RulesEngine.Validate(withDefault, inputs).Any(issue => issue.Code == "RULES_OPTIONAL_DEFAULT"), "An optional setting must not carry a default.");
        var required = definition with { Parameters = [definition.Parameters[0] with { Optional = false }] };
        Expect(RulesEngine.Validate(required, inputs).Any(issue => issue.Code == "RULES_DEFAULT_REQUIRED"), "A required number setting needs a default.");
        Expect(RulesDefinition.Parse(definition.ToJson()).Parameters[0] is { Optional: true, Default: null }, "An optional setting must round-trip through JSON.");
    }

    private static void EmptyHistory()
    {
        var definition = RulesDefinition.Parse(Capped);
        var now = DateTimeOffset.UtcNow;
        var held = RulesEngine.Run(definition, Numbers(), Numbers(("Cap", 6m)),
            new RulesRunContext(now, new Dictionary<string, string> { ["Last"] = "4" }, ["Target"]));
        Expect(held.OutcomeCode == RulesEngine.HistoryWindowEmpty && held.Proposal is null && held.RuleId is null, "An empty window is a named hold.");
        Expect(held.Reason!.Contains("Target", StringComparison.Ordinal), "The hold reason names the input: " + held.Reason);
        Expect(held.State!["Last"] == "4", "A hold keeps the state the last run left.");
    }

    private static void ParseMessages()
    {
        try
        {
            RulesDefinition.Parse(Capped.Replace("\"reason\": \"No cap.\", ", "", StringComparison.Ordinal));
            throw new InvalidOperationException("A rule without a reason must not parse.");
        }
        catch (RuleExpressionException error) when (error.Message.Contains("'reason'", StringComparison.Ordinal) && error.Message.Contains("rules[1]", StringComparison.Ordinal)) { }
    }

    private static void PreviousState()
    {
        var definition = RulesDefinition.Parse(Capped);
        RulesInput[] inputs = [new("Target", "spm")];
        var scenario = new RulesCase("kept", new Dictionary<string, decimal> { ["Target"] = 5m }, new Dictionary<string, decimal> { ["Cap"] = 6m },
            "CAPPED", PreviousState: new Dictionary<string, string> { ["Last"] = "4" }, ExpectedState: new Dictionary<string, string> { ["Last"] = "5" });
        var evidence = GuidedRulesCases.Run(definition, inputs, [scenario]);
        Expect(evidence.Single().ExpectedState!["Last"] == "5", "A scenario state expectation must be kept in the evidence.");

        Fails(definition, inputs, scenario with { ExpectedState = new Dictionary<string, string> { ["Last"] = "9" } }, "GUIDED_RULES_EXPECTATION_FAILED");
        Fails(definition, inputs, scenario with { ExpectedGroupStatus = "proposed" }, "GUIDED_RULES_EXPECTATION_FAILED");
        Fails(definition, inputs, scenario with { PreviousState = new Dictionary<string, string> { ["Ghost"] = "1" } }, "GUIDED_RULES_CASES_INVALID");
    }

    private static void InvariantInputs()
    {
        var definition = RulesDefinition.Parse(Spread);
        Expect(RulesEngine.Validate(definition, SpreadInputs).Count == 0, "A group invariant may read inputs, settings and members.");
        var inside = RulesEngine.Run(definition, Numbers(("Target", 8m), ("MinSpm", 5m), ("MaxSpm", 10m), ("Limit", 8m)), Numbers());
        Expect(inside.Group is { Status: "proposed" }, "An invariant reading an input passes when it holds.");
        var over = RulesEngine.Run(definition, Numbers(("Target", 8m), ("MinSpm", 5m), ("MaxSpm", 10m), ("Limit", 5m)), Numbers());
        Expect(over.OutcomeCode == "HOLD_CEILING" && over.Reason == "Max 9 exceeds limit 5 plus 2.", "An invariant reading an input holds the group: " + over.Reason);

        var scenario = new RulesCase("over", new Dictionary<string, decimal> { ["Target"] = 8m, ["MinSpm"] = 5m, ["MaxSpm"] = 10m, ["Limit"] = 5m },
            new Dictionary<string, decimal>(), "HOLD_CEILING", ExpectedGroupStatus: "held");
        Expect(GuidedRulesCases.Run(definition, SpreadInputs, [scenario]).Count == 1, "A scenario may assert a held group.");
        Fails(definition, SpreadInputs, scenario with { ExpectedGroupStatus = "proposed" }, "GUIDED_RULES_EXPECTATION_FAILED");
    }

    private static void Fails(RulesDefinition definition, RulesInput[] inputs, RulesCase scenario, string code)
    {
        try
        {
            GuidedRulesCases.Run(definition, inputs, [scenario]);
        }
        catch (WellSiteAutoPilot.Failures.WellSiteAutoPilotException error) when (error.Code == code) { return; }
        throw new InvalidOperationException("Expected " + code + " for scenario '" + scenario.Name + "'.");
    }

    private static void Expect(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private static Dictionary<string, RuleValue> Numbers(params (string Name, decimal Value)[] items) =>
        items.ToDictionary(item => item.Name, item => RuleValue.OfNumber(item.Value), StringComparer.Ordinal);
}
