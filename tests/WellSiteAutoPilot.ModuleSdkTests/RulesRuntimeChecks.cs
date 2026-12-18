using System.Globalization;
using System.Text.Json;
using WellSiteAutoPilot.Application.Logic.Rules;
using WellSiteAutoPilot.ModuleSdk.Rules;

/// <summary>
/// The SDK's rules runtime run with formulas written in code, as a module written from rules runs it, and the same logic run
/// by the rules engine from its definition: both must reach the same result.
/// </summary>
internal static class RulesRuntimeChecks
{
    private static readonly DateTimeOffset Today = DateTimeOffset.Parse("2026-12-18T12:00:00Z", CultureInfo.InvariantCulture);

    private const string Definition = """
        {
          "parameters": [
            { "id": "target", "unit": null, "default": 85, "minimum": 50, "maximum": 100, "assignable": true },
            { "id": "maxStep", "unit": null, "default": 2, "minimum": 0.5, "maximum": 5, "assignable": true },
            { "id": "mode", "unit": null, "default": null, "minimum": null, "maximum": null, "assignable": true,
              "kind": "enum", "values": ["auto", "manual"], "defaultValue": "auto" }
          ],
          "calculations": [
            { "id": "shortfall", "expression": "target - fill", "unit": null },
            { "id": "pumpedOff", "expression": "fill < 50", "unit": null, "kind": "bool" }
          ],
          "rules": [
            {
              "id": "slowDown", "when": "pumpedOff", "reason": "Fill is {fill}, short by {shortfall}.", "outcomeCode": "SLOW_DOWN",
              "title": null,
              "recommend": { "setpoint": "speed", "valueExpression": "speed - shortfall / 10", "unit": "spm", "currentValue": "speed",
                "minimum": 4, "maximum": null, "maximumChange": null, "maximumChangeFrom": "maxStep", "increment": 0.5 },
              "alarm": { "id": "PUMPED_OFF", "action": "set" },
              "set": { "lastFill": "fill" },
              "oncePer": "day"
            }
          ],
          "constraints": ["maxStep <= 4"],
          "audits": [ { "id": "fillPresent", "onFail": { "outcomeCode": "NO_FILL", "reasonCode": "FILL_UNKNOWN" }, "check": "fill >= 0" } ],
          "state": [ { "name": "lastFill", "kind": "number" } ],
          "clearAlarms": ["PUMPED_OFF", "STALE"]
        }
        """;

    // The definition above, written as a module written from rules would write it.
    private static RulesProgram Written() => new(
        [
            new("target", Default: 85m, Minimum: 50m, Maximum: 100m),
            new("maxStep", Default: 2m, Minimum: 0.5m, Maximum: 5m),
            new("mode", RulesProgramSetting.EnumKind, Values: ["auto", "manual"], DefaultValue: "auto")
        ],
        [
            new("shortfall", RuleFormula.ForNumber("target - fill", v => v.Number("target") - v.Number("fill"))),
            new("pumpedOff", RuleFormula.ForBool("fill < 50", v => v.Number("fill") < 50m), IsCondition: true)
        ],
        [
            new("slowDown", RuleFormula.ForBool("pumpedOff", v => v.Bool("pumpedOff")), "Fill is {fill}, short by {shortfall}.", "SLOW_DOWN",
                Recommend: new("speed",
                    RuleFormula.ForNumber("speed - shortfall / 10", v => v.Number("speed") - RuleMath.Divide(v.Number("shortfall"), 10m)),
                    "spm", CurrentValue: "speed", Minimum: 4m, MaximumChangeFrom: "maxStep", Increment: 0.5m),
                Alarm: new("PUMPED_OFF", RulesProgramAlarm.SetAction),
                Set: [new("lastFill", RuleFormula.ForNumber("fill", v => v.Number("fill")))],
                OncePer: "day")
        ],
        Constraints: [RuleFormula.ForBool("maxStep <= 4", v => v.Number("maxStep") <= 4m)],
        Audits: [new("fillPresent", new("NO_FILL", "FILL_UNKNOWN"), Check: RuleFormula.ForBool("fill >= 0", v => v.Number("fill") >= 0m))],
        State: [new("lastFill", RulesProgramState.NumberKind)],
        ClearAlarms: ["PUMPED_OFF", "STALE"]);

    public static void Run()
    {
        WrittenModuleRuns();
        EngineAndCodeAgree();
        AuditMissingValueFromCode();
        SettingsAndConstraints();
        GroupsHoldOrPropose();
        DecisionsReachTheirOwnOutcome();
        SharedFunctions();
    }

    private static Dictionary<string, RuleValue> Values(params (string Name, decimal Value)[] values) =>
        values.ToDictionary(item => item.Name, item => RuleValue.OfNumber(item.Value), StringComparer.Ordinal);

    private static readonly Dictionary<string, RuleValue> NoSettings = new(StringComparer.Ordinal);

    private static void WrittenModuleRuns()
    {
        var context = new RulesRunContext(Today, new Dictionary<string, string> { ["lastFill"] = "45" });
        var first = RulesRuntime.Run(Written(), Values(("fill", 40m), ("speed", 10m)), NoSettings, context);
        Assert(first.OutcomeCode == "SLOW_DOWN" && first.RuleId == "slowDown" && first.Reason == "Fill is 40, short by 45.",
            "The first rule that matched did not decide: " + first.OutcomeCode);
        Assert(first.Calculations["shortfall"] == 45m && first.Conditions!["pumpedOff"], "Calculations were not worked out in code.");
        Assert(first.Proposal is { Setpoint: "speed", RequestedValue: 5.5m, SuggestedValue: 8m, Unit: "spm", Limited: true },
            "The proposal was not held to the largest change: " + first.Proposal);
        Assert(first.AlarmIntents!.Count == 2 && first.AlarmIntents[0] == new RulesAlarmIntent("PUMPED_OFF", "set", "rule:slowDown") &&
            first.AlarmIntents[1] == new RulesAlarmIntent("STALE", "clear", "clearAlarms"), "Alarm intents changed.");
        Assert(first.State!.Count == 2 && first.State["lastFill"] == "40" && first.State["oncePer:slowDown"] == "2026-12-18",
            "The state the run leaves changed.");
        Assert(first.Trace.Any(step => step == new RulesTraceStep("state", "lastFill", "previous 45")), "The previous state was not read.");

        var again = RulesRuntime.Run(Written(), Values(("fill", 40m), ("speed", 10m)), NoSettings, context with { PreviousState = first.State });
        Assert(again.OutcomeCode == RulesRuntime.NoMatchOutcome && again.Proposal is null &&
            again.Trace.Any(step => step.Kind == "guard" && step.Id == "slowDown"), "A rule guarded once per day decided twice in a day.");
        Assert(again.AlarmIntents!.All(item => item.Action == "clear") && again.State!["lastFill"] == "40",
            "A run that changed nothing did not keep the state and clear the alarms.");
    }

    private static void EngineAndCodeAgree()
    {
        var definition = RulesDefinition.Parse(Definition);
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        foreach (var (fill, previous) in new[] { (40m, "45"), (70m, "45"), (40m, "not a number") })
        {
            var inputs = Values(("fill", fill), ("speed", 10m));
            var context = new RulesRunContext(Today, new Dictionary<string, string> { ["lastFill"] = previous });
            var engine = Outcome(() => RulesEngine.Run(definition, inputs, NoSettings, context), options);
            var code = Outcome(() => RulesRuntime.Run(Written(), inputs, NoSettings, context), options);
            Assert(engine == code, $"The engine and the module written in code disagree for fill {fill}:\n{engine}\n{code}");
        }
    }

    private static string Outcome(Func<RulesRunResult> run, JsonSerializerOptions options)
    {
        try
        {
            return JsonSerializer.Serialize(run(), options);
        }
        catch (RuleExpressionException error)
        {
            return error.Code + ": " + error.Message;
        }
    }

    private static void AuditMissingValueFromCode()
    {
        var result = RulesRuntime.Run(Written(), Values(("speed", 10m)), NoSettings, new RulesRunContext(Today));
        Assert(result.OutcomeCode == "NO_FILL" && result.ReasonCode == RulesRuntime.AuditElementMissing &&
            result.Reason == "Audit fillPresent: no value for fill." && result.Audits!.Single().Missing.SequenceEqual(["fill"]),
            "A check written in code that reads a missing value did not fail as missing: " + result.Reason);
        Assert(result.Calculations.Count == 0 && result.Proposal is null, "A failed audit did not stop the run.");
    }

    private static void SettingsAndConstraints()
    {
        Expect(() => RulesRuntime.Run(Written(), Values(("fill", 40m), ("speed", 10m)), Values(("maxStep", 6m)), new RulesRunContext(Today)),
            RulesRuntime.SettingOutOfRange);
        Expect(() => RulesRuntime.Run(Written(), Values(("fill", 40m), ("speed", 10m)), Values(("maxStep", 4.5m)), new RulesRunContext(Today)),
            RulesRuntime.ConstraintViolated);
        var settings = RulesRuntime.SettingValues(Written().Settings, NoSettings);
        Assert(settings["target"].Number == 85m && settings["mode"].Text == "auto", "A setting not chosen did not keep its default.");
    }

    private static RulesProgram Group(decimal limit) => new([], [],
    [
        new("both", RuleFormula.ForBool("true", _ => true), "Move both.", "MOVE",
            Group: new(
            [
                new("a", RuleFormula.ForNumber("aNow + 1", v => v.Number("aNow") + 1m), CurrentValue: "aNow"),
                new("b", RuleFormula.ForNumber("bNow + 1", v => v.Number("bNow") + 1m), CurrentValue: "bNow")
            ],
            [new("sum", RuleFormula.ForBool("a + b <= limit", v => v.Number("a") + v.Number("b") <= limit), "A would be {a}.", "HELD")]))
    ]);

    private static void GroupsHoldOrPropose()
    {
        var held = RulesRuntime.Run(Group(10m), Values(("aNow", 4m), ("bNow", 5m)), NoSettings);
        Assert(held.OutcomeCode == "HELD" && held.Reason == "A would be 5." && held.Group is { Status: "held", FailedInvariant: "sum" },
            "A group that breaks its invariant was not held whole.");
        var proposed = RulesRuntime.Run(Group(10m), Values(("aNow", 3m), ("bNow", 4m)), NoSettings);
        Assert(proposed.OutcomeCode == "MOVE" && proposed.Group is { Status: "proposed" } group &&
            group.Rollback.Select(step => step.Setpoint).SequenceEqual(["b", "a"]) && group.Rollback[0].Value == 4m,
            "A group that meets its invariant was not proposed with a rollback in reverse order.");
    }

    private static void DecisionsReachTheirOwnOutcome()
    {
        var program = new RulesProgram([], [],
        [
            new("fast", RuleFormula.ForBool("fill > 90", v => v.Number("fill") > 90m), "Full.", "SPEED_UP", Decision: "speed"),
            new("watch", RuleFormula.ForBool("fill < 10", v => v.Number("fill") < 10m), "Empty.", "WATCH", Decision: "watch")
        ], Decisions: [new("speed"), new("watch", "Watch")]);
        var result = RulesRuntime.Run(program, Values(("fill", 95m)), NoSettings);
        Assert(result.OutcomeCode == RulesRuntime.DecisionsOutcome && result.Decisions!.Count == 2 &&
            result.Decisions[0].OutcomeCode == "SPEED_UP" && result.Decisions[1].OutcomeCode == RulesRuntime.NoMatchOutcome,
            "Each decision did not reach its own outcome.");
    }

    private static void SharedFunctions()
    {
        Assert(RuleMath.Round(2.5m) == 3m && RuleMath.Round(-2.5m) == -3m && RuleMath.Round(1.235m, 2m) == 1.24m,
            "Halves must round away from zero.");
        Assert(RuleMath.Ceil(1.231m, 2m) == 1.24m && RuleMath.Floor(-1.231m, 2m) == -1.24m && RuleMath.Clamp(12m, 0m, 10m) == 10m &&
            RuleMath.Avg(2m, 4m) == 3m && RuleMath.Min(3m, 1m, 2m) == 1m && RuleMath.Max(3m, 1m, 2m) == 3m, "A shared function changed.");
        Expect(() => RuleMath.Divide(1m, 0m), "RULE_EXPRESSION_DIVIDE_BY_ZERO");
        var big = new RuleValues(Values(("big", decimal.MaxValue)));
        Expect(() => RuleFormula.ForNumber("big * 2", v => v.Number("big") * 2m).Evaluate(big), "RULE_EXPRESSION_OVERFLOW");
        Expect(() => big.Previous("big"), RuleValues.NoPreviousCode);
        Assert(!big.HasPrevious("big") && big.Has("big") && !big.Has("small"), "Has and HasPrevious do not read the run's values.");
    }

    private static void Expect(Func<object> action, string code)
    {
        try
        {
            action();
        }
        catch (RuleExpressionException error) when (error.Code == code)
        {
            return;
        }

        throw new InvalidOperationException("Expected the run to fail with " + code + ".");
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
