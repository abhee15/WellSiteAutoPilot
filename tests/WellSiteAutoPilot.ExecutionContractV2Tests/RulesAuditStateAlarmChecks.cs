using System.Text.Json;
using WellSiteAutoPilot.Application.Logic.Rules;
using WellSiteAutoPilot.ModuleSdk;
using WellSiteAutoPilot.ModuleSdk.Rules;
using WellSiteAutoPilot.Worker.DotNet.Execution;

namespace WellSiteAutoPilot.ExecutionContractV2Tests;

/// <summary>Audits, run state with previous(), the once-per-day guard and alarm intents, through the real rules engine.</summary>
internal static class RulesAuditStateAlarmChecks
{
    private const string RodBuckling = """
        {
          "parameters": [],
          "calculations": [],
          "auditMode": "all",
          "audits": [
            { "id": "Speed", "elements": ["Sec1Spd", "Sec2Spd"], "expected": "1-Fixed", "onFail": { "outcomeCode": "HOLD", "reasonCode": "AUDIT_SPEED", "reason": "{Audit} failed on {Failed}.", "alarm": { "id": "RB_AUDIT", "action": "set" } } },
            { "id": "Stroke", "elements": ["Sec4Loc"], "expected": "1-Downstroke", "onFail": { "outcomeCode": "HOLD" } }
          ],
          "clearAlarms": ["RB_OLD"],
          "rules": [ { "id": "Ok", "when": "true", "reason": "Audits passed.", "outcomeCode": "OK", "title": null, "recommend": null } ]
        }
        """;

    private static readonly RulesInput[] RodInputs =
    [
        new("Sec1Spd", null, RulesInput.EnumKind, true, ["1-Fixed", "0-Variable"]),
        new("Sec2Spd", null, RulesInput.EnumKind, true, ["1-Fixed", "0-Variable"]),
        new("Sec4Loc", null, RulesInput.EnumKind, false, ["1-Downstroke", "0-Upstroke"])
    ];

    private const string Gate = """
        {
          "parameters": [],
          "calculations": [],
          "state": [ { "name": "LastMean", "kind": "number" } ],
          "rules": [
            { "id": "Drop", "when": "hasPrevious(LastMean) and Mean < previous(LastMean) - 1", "reason": "Mean fell.", "outcomeCode": "DROP", "title": null, "recommend": null, "set": { "LastMean": "Mean" } },
            { "id": "Track", "when": "true", "reason": "Tracking.", "outcomeCode": "TRACK", "title": null, "recommend": null, "set": { "LastMean": "Mean" } }
          ]
        }
        """;

    private const string Daily = """
        {
          "parameters": [],
          "calculations": [],
          "rules": [
            { "id": "Reduce", "when": "Fill < 50", "reason": "Fill low.", "outcomeCode": "REDUCE", "title": null, "recommend": null, "oncePer": "day", "alarm": { "id": "VSD_Minimum_Fillage", "action": "set" } },
            { "id": "Hold", "when": "true", "reason": "Hold.", "outcomeCode": "HOLD", "title": null, "recommend": null }
          ]
        }
        """;

    public static void Run()
    {
        Audits();
        PreviousState();
        OncePerDay();
        Diagnostics();
        WorkerOutput();
    }

    // The persistence layer reads previous state back from this camelCase JSON, so its shape is part of the contract.
    private static void WorkerOutput()
    {
        var result = new LogicModuleExecutionResult("REDUCE", [], [], [], new Dictionary<string, string> { ["LastMean"] = "12.5" })
        {
            AlarmIntents = [new AlarmIntentDraft("VSD_Minimum_Fillage", "set", "Reduce")]
        };
        using var output = JsonDocument.Parse(new ObservedExecutionResult(result, []).SerializeOutput());
        var root = output.RootElement;
        Expect(root.GetProperty("stateUpdates").GetProperty("LastMean").GetString() == "12.5", "State updates were not written to the run output.");
        var intent = root.GetProperty("alarmIntents")[0];
        Expect(intent.GetProperty("alarmId").GetString() == "VSD_Minimum_Fillage" && intent.GetProperty("action").GetString() == "set",
            "Alarm intents were not written to the run output.");
        using var quiet = JsonDocument.Parse(new ObservedExecutionResult(result with { AlarmIntents = null }, []).SerializeOutput());
        Expect(!quiet.RootElement.TryGetProperty("alarmIntents", out _), "A run without alarms must not write an alarm member.");
    }

    private static void Audits()
    {
        var definition = RulesDefinition.Parse(RodBuckling);
        Expect(RulesEngine.Validate(definition, RodInputs).Count == 0, "The audit definition must validate.");
        var good = Values(("Sec1Spd", "1-Fixed"), ("Sec2Spd", "1-Fixed"), ("Sec4Loc", "1-Downstroke"));
        var ok = RulesEngine.Run(definition, good, Values());
        Expect(ok.OutcomeCode == "OK" && ok.Audits!.All(a => a.Passed), "Passing audits run the rules.");
        Expect(ok.AlarmIntents!.Single() is { Id: "RB_OLD", Action: "clear" }, "clearAlarms emits a clear every run.");

        var bad = RulesEngine.Run(definition, Values(("Sec1Spd", "1-Fixed"), ("Sec2Spd", "0-Variable"), ("Sec4Loc", "0-Upstroke")), Values());
        Expect(bad.OutcomeCode == "HOLD" && bad.ReasonCode == "AUDIT_SPEED" && bad.Reason == "Speed failed on Sec2Spd. Audit Stroke failed: Sec4Loc must be 1-Downstroke.",
            "Report-all lists every failed audit: " + bad.Reason);
        Expect(bad.AlarmIntents!.Any(i => i is { Id: "RB_AUDIT", Action: "set", Source: "audit:Speed" }), "A failing audit raises its alarm intent.");

        var missing = RulesEngine.Run(definition, Values(("Sec1Spd", "1-Fixed"), ("Sec2Spd", "1-Fixed")), Values());
        Expect(missing.ReasonCode == "AUDIT_ELEMENT_MISSING" && missing.Audits!.Single(a => a.Id == "Stroke").Missing.Contains("Sec4Loc"),
            "A missing element is its own coded failure.");

        var first = RulesDefinition.Parse(RodBuckling.Replace("\"auditMode\": \"all\"", "\"auditMode\": \"first\"", StringComparison.Ordinal));
        var one = RulesEngine.Run(first, Values(("Sec1Spd", "0-Variable"), ("Sec2Spd", "1-Fixed"), ("Sec4Loc", "0-Upstroke")), Values());
        Expect(one.Audits!.Count == 1 && one.Reason == "Speed failed on Sec1Spd.", "First-fail stops at the first failed audit.");
    }

    private static void PreviousState()
    {
        var definition = RulesDefinition.Parse(Gate);
        var inputs = new RulesInput[] { new("Mean", "spm") };
        Expect(RulesEngine.Validate(definition, inputs).Count == 0, "The state definition must validate.");
        var now = new DateTimeOffset(2026, 5, 1, 9, 0, 0, TimeSpan.Zero);
        var first = RulesEngine.Run(definition, Numbers(("Mean", 6m)), Values(), new RulesRunContext(now));
        Expect(first.OutcomeCode == "TRACK" && first.State!["LastMean"] == "6", "A first run tracks and records state.");
        var second = RulesEngine.Run(definition, Numbers(("Mean", 4m)), Values(), new RulesRunContext(now, first.State));
        Expect(second.OutcomeCode == "DROP" && second.State!["LastMean"] == "4", "The next run reads the previous run's value.");

        var unguarded = RulesDefinition.Parse(Gate.Replace("hasPrevious(LastMean) and ", "", StringComparison.Ordinal));
        try
        {
            RulesEngine.Run(unguarded, Numbers(("Mean", 4m)), Values(), new RulesRunContext(now));
            throw new InvalidOperationException("previous() without a stored value must fail closed.");
        }
        catch (RuleExpressionException error) when (error.Code == "RULES_STATE_NO_PREVIOUS") { }
    }

    private static void OncePerDay()
    {
        var definition = RulesDefinition.Parse(Daily);
        var inputs = new RulesInput[] { new("Fill", "%") };
        Expect(RulesEngine.Validate(definition, inputs).Count == 0, "The once-per-day definition must validate.");
        var morning = new DateTimeOffset(2026, 5, 1, 6, 0, 0, TimeSpan.Zero);
        var one = RulesEngine.Run(definition, Numbers(("Fill", 40m)), Values(), new RulesRunContext(morning));
        Expect(one.OutcomeCode == "REDUCE" && one.AlarmIntents!.Any(i => i.Id == "VSD_Minimum_Fillage"), "The first run of the day reduces.");
        var same = RulesEngine.Run(definition, Numbers(("Fill", 40m)), Values(), new RulesRunContext(morning.AddHours(5), one.State));
        Expect(same.OutcomeCode == "HOLD" && same.Trace.Any(s => s.Kind == "guard"), "A second run the same UTC day is guarded.");
        var next = RulesEngine.Run(definition, Numbers(("Fill", 40m)), Values(), new RulesRunContext(morning.AddDays(1), same.State));
        Expect(next.OutcomeCode == "REDUCE", "The next UTC day reduces again.");
        try
        {
            RulesEngine.Run(definition, Numbers(("Fill", 40m)), Values());
            throw new InvalidOperationException("A guarded rule without a run context must fail closed.");
        }
        catch (RuleExpressionException error) when (error.Code == "RULES_STATE_CONTEXT_REQUIRED") { }
    }

    private static void Diagnostics()
    {
        var inputs = new RulesInput[] { new("Mean", "spm") };
        Reject(Gate.Replace("\"set\": { \"LastMean\": \"Mean\" } },", "\"set\": { \"Ghost\": \"Mean\" } },", StringComparison.Ordinal), inputs, "RULES_STATE_UNKNOWN");
        Reject(Gate.Replace("previous(LastMean)", "previous(Ghost)", StringComparison.Ordinal), inputs, "RULE_EXPRESSION_UNKNOWN_STATE");
        Reject(Gate.Replace("\"number\"", "\"matrix\"", StringComparison.Ordinal), inputs, "RULES_STATE_KIND_INVALID");
        Reject(Daily.Replace("\"day\"", "\"week\"", StringComparison.Ordinal), [new("Fill", "%")], "RULES_ONCE_PER_INVALID");
        Reject(Daily.Replace("\"set\"", "\"toggle\"", StringComparison.Ordinal), [new("Fill", "%")], "RULES_ALARM_ACTION_INVALID");
        Reject(RodBuckling.Replace("\"Sec2Spd\"]", "\"Ghost\"]", StringComparison.Ordinal), RodInputs, "RULES_AUDIT_ELEMENT_UNKNOWN");
        Reject(RodBuckling.Replace("\"1-Fixed\"", "\"9-Nope\"", StringComparison.Ordinal), RodInputs, "RULES_AUDIT_EXPECTED_INVALID");
        Reject(RodBuckling.Replace("\"all\"", "\"some\"", StringComparison.Ordinal), RodInputs, "RULES_AUDIT_MODE_INVALID");
    }

    private static void Reject(string json, RulesInput[] inputs, string code)
    {
        var issues = RulesEngine.Validate(RulesDefinition.Parse(json), inputs);
        Expect(issues.Any(issue => issue.Code == code), "Expected " + code + " but got " + string.Join(",", issues.Select(i => i.Code)));
    }

    private static void Expect(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private static Dictionary<string, RuleValue> Values(params (string Name, string Text)[] items) =>
        items.ToDictionary(item => item.Name, item => RuleValue.OfText(item.Text), StringComparer.Ordinal);

    private static Dictionary<string, RuleValue> Numbers(params (string Name, decimal Value)[] items) =>
        items.ToDictionary(item => item.Name, item => RuleValue.OfNumber(item.Value), StringComparer.Ordinal);
}
