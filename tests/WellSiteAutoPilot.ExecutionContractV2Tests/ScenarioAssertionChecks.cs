using WellSiteAutoPilot.Application.Logic.Rules;
using WellSiteAutoPilot.Failures;

namespace WellSiteAutoPilot.ExecutionContractV2Tests;

/// <summary>
/// A scenario can check calculated values, the reason code and the alarms a run asks for, beside the outcome; Run all reports
/// every scenario, passed or not, the same way submission checks them.
/// </summary>
internal static class ScenarioAssertionChecks
{
    private const string Fillage = """
        {
          "parameters": [ { "id": "Low", "unit": "%", "default": 60, "minimum": 0, "maximum": 100, "assignable": false } ],
          "calculations": [ { "id": "Shortfall", "expression": "Low - Fill", "unit": "%" }, { "id": "Third", "expression": "Fill / 3", "unit": "%" } ],
          "audits": [ { "id": "Mode", "elements": ["Mode"], "expected": "Auto", "onFail": { "outcomeCode": "HOLD", "reasonCode": "NOT_AUTO", "alarm": { "id": "MODE_AUDIT", "action": "set" } } } ],
          "clearAlarms": ["FILL_LOW", "STALE"],
          "rules": [
            { "id": "Short", "when": "Shortfall > 0", "reason": "Short by {Shortfall}.", "reasonCode": "SHORT", "outcomeCode": "LOW", "title": null, "recommend": null, "alarm": { "id": "FILL_LOW", "action": "set" } },
            { "id": "Fine", "when": "true", "reason": "Fine.", "outcomeCode": "OK", "title": null, "recommend": null }
          ]
        }
        """;

    private static readonly RulesInput[] Inputs = [new("Fill", "%"), new("Mode", null, RulesInput.EnumKind, true, ["Auto", "Manual"])];

    public static void Run()
    {
        var definition = RulesDefinition.Parse(Fillage);
        var low = Case("low", 50m) with
        {
            ExpectedOutcome = "LOW",
            ExpectedReasonCode = "SHORT",
            // 50 / 3 through a JavaScript number keeps about sixteen digits, which must still match.
            ExpectedCalculations = new Dictionary<string, decimal> { ["Shortfall"] = 10m, ["Third"] = 16.666666666666668m },
            ExpectedAlarms = new Dictionary<string, string> { ["FILL_LOW"] = "set", ["STALE"] = "clear", ["MODE_AUDIT"] = "none" }
        };
        var fine = Case("fine", 70m) with
        {
            ExpectedOutcome = "OK",
            ExpectedReasonCode = "NONE",
            ExpectedAlarms = new Dictionary<string, string> { ["FILL_LOW"] = "clear" }
        };
        var evidence = GuidedRulesCases.Run(definition, Inputs, [low, fine]);
        var kept = evidence[0];
        Expect(kept.ReasonCode == "SHORT" && kept.ExpectedReasonCode == "SHORT" && kept.ExpectedCalculations!["Shortfall"] == 10m &&
               kept.Alarms!.Any(alarm => alarm is { Id: "FILL_LOW", Action: "set" }) && kept.ExpectedAlarms!["MODE_AUDIT"] == "none",
            "The evidence must keep each expectation beside what the run produced.");
        Expect(evidence[1].ReasonCode is null, "A run with no reason code keeps none in the evidence.");

        Fails(definition, low with { ExpectedReasonCode = "OTHER" }, GuidedRulesCases.ExpectationFailed, "reason code OTHER but produced SHORT");
        Fails(definition, fine with { ExpectedReasonCode = "SHORT" }, GuidedRulesCases.ExpectationFailed, "but produced NONE");
        Fails(definition, low with { ExpectedCalculations = new Dictionary<string, decimal> { ["Shortfall"] = 10.01m } },
            GuidedRulesCases.ExpectationFailed, "Shortfall to be 10.01 but it was 10");
        Fails(definition, low with { ExpectedCalculations = new Dictionary<string, decimal> { ["Third"] = 16.6667m } },
            GuidedRulesCases.ExpectationFailed, "Third to be 16.6667");
        Fails(definition, low with { ExpectedAlarms = new Dictionary<string, string> { ["FILL_LOW"] = "clear" } },
            GuidedRulesCases.ExpectationFailed, "alarm FILL_LOW to be clear but it was set");
        Fails(definition, fine with { ExpectedAlarms = new Dictionary<string, string> { ["MODE_AUDIT"] = "set" } },
            GuidedRulesCases.ExpectationFailed, "alarm MODE_AUDIT to be set but it was none");

        // An audit that fails stops before calculations, so a calculation it expects was not calculated.
        var held = Case("held", 50m, "Manual") with
        {
            ExpectedOutcome = "HOLD", ExpectedReasonCode = "NOT_AUTO",
            ExpectedAlarms = new Dictionary<string, string> { ["MODE_AUDIT"] = "set", ["FILL_LOW"] = "clear" }
        };
        Expect(GuidedRulesCases.Run(definition, Inputs, [held]).Single().OutcomeCode == "HOLD", "An audit's reason code and alarm can be expected.");
        Fails(definition, held with { ExpectedCalculations = new Dictionary<string, decimal> { ["Shortfall"] = 10m } },
            GuidedRulesCases.ExpectationFailed, "it was not calculated");

        // An expectation that can never be checked is the author's mistake, refused before the run.
        Fails(definition, low with { ExpectedCalculations = new Dictionary<string, decimal> { ["Ghost"] = 1m } },
            GuidedRulesCases.CasesInvalid, "'Ghost' is not a calculation");
        Fails(definition, low with { ExpectedAlarms = new Dictionary<string, string> { ["GHOST"] = "set" } },
            GuidedRulesCases.CasesInvalid, "'GHOST' is not an alarm");
        Fails(definition, low with { ExpectedAlarms = new Dictionary<string, string> { ["FILL_LOW"] = "raise" } },
            GuidedRulesCases.CasesInvalid, "set, clear or none");
        Fails(definition, low with { ExpectedReasonCode = " SHORT" }, GuidedRulesCases.CasesInvalid, "reason code must be a code");
        Fails(definition, low with { ExpectedReasonCode = new string('A', 65) }, GuidedRulesCases.CasesInvalid, "reason code must be a code");

        // Run all reports every scenario in order, passed or not, and the one whose values cannot run has no run.
        var unrunnable = Case("no mode", 50m) with { TextValues = null };
        var checks = GuidedRulesCases.Check(definition, Inputs, [low, fine with { ExpectedOutcome = "LOW" }, unrunnable, held]);
        Expect(checks.Select(check => (check.Case.Name, check.Passed, check.FailureCode)).SequenceEqual(
            [("low", true, (string?)null), ("fine", false, GuidedRulesCases.ExpectationFailed), ("no mode", false, GuidedRulesCases.CasesInvalid),
             ("held", true, null)]), "Run all must report each scenario.");
        Expect(checks[1].Run?.OutcomeCode == "OK" && checks[2].Run is null && checks[2].Failure!.Contains("'Mode' needs a value", StringComparison.Ordinal),
            "A failed scenario keeps its run; one that cannot run says why.");
        Fails(definition, unrunnable, GuidedRulesCases.CasesInvalid, "'Mode' needs a value");
        try
        {
            GuidedRulesCases.Check(definition, Inputs, [low, low]);
            throw new InvalidOperationException("Two scenarios with one name must be refused as a whole.");
        }
        catch (WellSiteAutoPilotException error) when (error.Code == GuidedRulesCases.CasesInvalid) { }

        Expect(GuidedRulesCases.AlarmIds(definition).Order(StringComparer.Ordinal).SequenceEqual(["FILL_LOW", "MODE_AUDIT", "STALE"]),
            "A module's alarms come from its rules, audits and the alarms every run clears.");
        Console.WriteLine("Scenario assertions: calculated values, reason codes and alarms are checked and kept as evidence; Run all reports every scenario.");
    }

    private static RulesCase Case(string name, decimal fill, string mode = "Auto") =>
        new(name, new Dictionary<string, decimal> { ["Fill"] = fill }, new Dictionary<string, decimal>(), null,
            TextValues: new Dictionary<string, string> { ["Mode"] = mode });

    private static void Fails(RulesDefinition definition, RulesCase scenario, string code, string message)
    {
        try
        {
            GuidedRulesCases.Run(definition, Inputs, [scenario]);
        }
        catch (WellSiteAutoPilotException error) when (error.Code == code && error.Message.Contains(message, StringComparison.Ordinal)) { return; }
        throw new InvalidOperationException("Expected " + code + " with '" + message + "' for scenario '" + scenario.Name + "'.");
    }

    private static void Expect(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
