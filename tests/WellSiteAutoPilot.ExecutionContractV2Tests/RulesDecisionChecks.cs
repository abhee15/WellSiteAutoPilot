using System.Diagnostics;
using System.Text.Json;
using WellSiteAutoPilot.Application.Logic;
using WellSiteAutoPilot.Application.Logic.Rules;
using WellSiteAutoPilot.Domain.Logic;
using WellSiteAutoPilot.Failures;
using WellSiteAutoPilot.ModuleSdk;
using WellSiteAutoPilot.ModuleSdk.Rules;
using WellSiteAutoPilot.Worker.DotNet.Execution;

namespace WellSiteAutoPilot.ExecutionContractV2Tests;

/// <summary>
/// A module that makes several decisions in one run: each decision reaches its own outcome over shared inputs, settings,
/// calculations and state; a held group holds only its own decision; the package runs as its own entry point and needs SDK 1.3;
/// scenarios check each decision. A module without decisions is exactly what it was.
/// </summary>
internal static class RulesDecisionChecks
{
    private const string Decisions = """
        {
          "parameters": [
            { "id": "Low", "unit": "%", "default": 60, "minimum": 0, "maximum": 100, "assignable": true },
            { "id": "Window", "unit": "spm", "default": 2, "minimum": 0, "maximum": 10, "assignable": true },
            { "id": "Lift", "unit": "spm", "default": 1, "minimum": 0, "maximum": 5, "assignable": true }
          ],
          "calculations": [ { "id": "Shortfall", "expression": "Low - Fill", "unit": "%" } ],
          "state": [ { "name": "Slowed", "kind": "bool" } ],
          "clearAlarms": [ "FILL_LOW" ],
          "decisions": [ { "id": "Speed", "title": "Pump speed" }, { "id": "Watch" }, { "id": "Band", "title": "Speed band" } ],
          "rules": [
            {
              "id": "Slow", "decision": "Speed", "when": "Shortfall > 0", "reason": "Short by {Shortfall}.", "reasonCode": "SHORT",
              "outcomeCode": "SLOW", "title": "Slow the pump", "set": { "Slowed": "true" },
              "recommend": { "setpoint": "PumpSpeed", "valueExpression": "Speed - 1", "unit": "spm", "currentValue": "Speed", "minimum": 2, "maximum": 12, "maximumChange": null }
            },
            { "id": "Steady", "decision": "Speed", "when": "true", "reason": "Fine.", "outcomeCode": "STEADY", "title": null, "recommend": null, "set": { "Slowed": "false" } },
            {
              "id": "VeryLow", "decision": "Watch", "when": "Fill < 30", "reason": "Fill is {Fill}.", "reasonCode": "VERY_LOW", "outcomeCode": "ALERT",
              "title": null, "recommend": null, "alarm": { "id": "FILL_LOW", "action": "set" }
            },
            { "id": "Daily", "decision": "Watch", "when": "true", "reason": "Daily check.", "outcomeCode": "DAILY", "title": null, "recommend": null, "oncePer": "day" },
            {
              "id": "Retune", "decision": "Band", "when": "true", "reason": "Retune speeds around {Target}.", "outcomeCode": "RETUNE",
              "title": "Retune speeds", "reasonCode": "RETUNED", "recommend": null,
              "group": {
                "members": [
                  { "setpoint": "VFDMinSPM", "valueExpression": "Target - 1", "unit": "spm", "currentValue": "MinSpm", "minimum": 2, "maximum": 12, "maximumChange": null },
                  { "setpoint": "VFDMaxSPM", "valueExpression": "Target + Lift", "unit": "spm", "currentValue": "MaxSpm", "minimum": 2, "maximum": 12, "maximumChange": null }
                ],
                "invariants": [
                  { "id": "MinWindow", "expression": "VFDMaxSPM - VFDMinSPM >= Window", "reason": "Max {VFDMaxSPM} minus min {VFDMinSPM} must be at least {Window}.", "outcomeCode": "HOLD_SPEED_WINDOW", "reasonCode": "WINDOW_TOO_NARROW" }
                ]
              }
            }
          ]
        }
        """;

    private const string OneDecision = """
        {
          "parameters": [ { "id": "Low", "unit": "%", "default": 60, "minimum": 0, "maximum": 100, "assignable": true } ],
          "calculations": [ { "id": "Shortfall", "expression": "Low - Fill", "unit": "%" } ],
          "rules": [ { "id": "Slow", "when": "Shortfall > 0", "reason": "Short.", "outcomeCode": "SLOW", "title": null, "recommend": null } ]
        }
        """;

    private static readonly RulesInput[] Inputs =
        [new("Fill", "%"), new("Speed", "spm"), new("Target", "spm"), new("MinSpm", "spm"), new("MaxSpm", "spm")];

    private static readonly DateTimeOffset Today = new(2026, 12, 18, 12, 0, 0, TimeSpan.Zero);

    public static async Task RunAsync()
    {
        Engine();
        Validation();
        Limits();
        OneDecisionUnchanged();
        Scenarios();
        await ModuleAsync();
        await PackageAsync();
        WorkerOutput();
        Console.WriteLine("Rules decisions: each decision decides on its own, owns what it changes, packages as v2 with SDK 1.3 and is checked by scenarios.");
    }

    private static void Engine()
    {
        var definition = RulesDefinition.Parse(Decisions);
        Expect(definition.HasDecisions && definition.ModuleEntryPoint == RulesDefinition.DecisionsEntryPoint, "Decisions run under the v2 entry point.");
        var issues = RulesEngine.Validate(definition, Inputs);
        Expect(issues.Count == 0, "The decisions definition must validate: " + string.Join(", ", issues.Select(issue => issue.Code + " " + issue.Message)));

        var run = RulesEngine.Run(definition, Values(50m), Numbers(), new RulesRunContext(Today));
        Expect(run is { OutcomeCode: RulesDefinition.DecisionsOutcome, RuleId: null, Proposal: null, Group: null, ReasonCode: null },
            "The run reports that its decisions were evaluated, and no single rule, proposal or group of its own.");
        var decided = run.Decisions!;
        Expect(decided.Select(item => (item.DecisionId, item.OutcomeCode, item.RuleId)).SequenceEqual(
            [("Speed", "SLOW", (string?)"Slow"), ("Watch", "DAILY", "Daily"), ("Band", "RETUNE", "Retune")]),
            "Each decision reaches its own outcome, in the order the decisions are listed.");
        Expect(decided[0] is { Title: "Slow the pump", ReasonCode: "SHORT", Reason: "Short by 10.", Proposal: { Setpoint: "PumpSpeed", SuggestedValue: 7m } },
            "A decision keeps its rule's title, reason and proposal.");
        Expect(decided[1].Title is null && decided[2].Group is { Status: RulesGroupResult.ProposedStatus, Members.Count: 2 },
            "A decision whose rule has no title takes its own title, and a group is reported with its decision.");
        Expect(run.State!["Slowed"] == "true" && run.State!["oncePer:Daily"] == "2026-12-18", "Every decision's state changes are kept.");
        Expect(run.AlarmIntents!.Single() is { Id: "FILL_LOW", Action: RulesAlarm.ClearAction }, "Alarms no decision raised are cleared.");
        Expect(run.Calculations["Shortfall"] == 10m, "Calculations are shared by every decision.");
        var steps = run.Trace.Where(step => step.Kind == "decision").Select(step => (step.Id, step.Detail));
        Expect(steps.SequenceEqual([("Speed", "evaluating"), ("Speed", "SLOW"), ("Watch", "evaluating"), ("Watch", "DAILY"),
            ("Band", "evaluating"), ("Band", "RETUNE")]), "The trace marks where each decision starts and what it decided.");

        var steady = RulesEngine.Run(definition, Values(80m), Numbers(), new RulesRunContext(Today));
        Expect(steady.Decisions![0] is { OutcomeCode: "STEADY", Title: "Pump speed", Proposal: null } && steady.State!["Slowed"] == "false",
            "A decision whose rule has no title is shown by the decision's title.");

        // The daily rule already decided today, so Watch falls through to no match, while Speed and Band decide as before.
        var again = RulesEngine.Run(definition, Values(50m), Numbers(),
            new RulesRunContext(Today, new Dictionary<string, string> { ["oncePer:Daily"] = "2026-12-18", ["Slowed"] = "true" }));
        Expect(again.Decisions!.Select(item => item.OutcomeCode).SequenceEqual(["SLOW", RulesDefinition.NoMatchOutcome, "RETUNE"]) &&
               again.Decisions![1] is { RuleId: null, Title: null, Proposal: null, ReasonCode: null },
            "A once-per-day rule guards only its own decision.");
        Expect(again.State!["oncePer:Daily"] == "2026-12-18", "A guard mark not renewed today is carried.");

        var alert = RulesEngine.Run(definition, Values(20m), Numbers(), new RulesRunContext(Today));
        Expect(alert.Decisions![1] is { OutcomeCode: "ALERT", ReasonCode: "VERY_LOW" } &&
               alert.AlarmIntents!.Single() is { Id: "FILL_LOW", Action: RulesAlarm.SetAction, Source: "rule:VeryLow" },
            "A decision's alarm is raised and not also cleared.");

        // The band decision's group is held, which holds that decision alone: Speed still proposes and keeps its state.
        var held = RulesEngine.Run(definition, Values(50m), Numbers(("Lift", 0.5m)), new RulesRunContext(Today));
        Expect(held.Decisions![2] is { OutcomeCode: "HOLD_SPEED_WINDOW", ReasonCode: "WINDOW_TOO_NARROW", Group.Status: RulesGroupResult.HeldStatus },
            "A held group holds its decision.");
        Expect(held.Decisions![0] is { OutcomeCode: "SLOW", Proposal.SuggestedValue: 7m } && held.State!["Slowed"] == "true",
            "A held group does not hold the other decisions.");

        // An audit that fails holds the run before any decision is made.
        var audited = definition with
        {
            Audits = [new RulesAudit("Mode", new RulesAuditFailure("HOLD", "NOT_AUTO"), Elements: ["Mode"], Expected: "Auto")]
        };
        var withMode = Inputs.Append(new RulesInput("Mode", null, RulesInput.EnumKind, true, ["Auto", "Manual"])).ToArray();
        Expect(RulesEngine.Validate(audited, withMode).Count == 0, "An audit validates beside decisions.");
        var values = Values(50m);
        values["Mode"] = RuleValue.OfText("Manual");
        var stopped = RulesEngine.Run(audited, values, Numbers(), new RulesRunContext(Today));
        Expect(stopped is { OutcomeCode: "HOLD", ReasonCode: "NOT_AUTO", Decisions: null } && !stopped.Trace.Any(step => step.Kind == "decision"),
            "An audit hold makes no decision.");
        var empty = RulesEngine.Run(definition, Values(50m), Numbers(), new RulesRunContext(Today, EmptyHistoryInputs: ["Fill"]));
        Expect(empty is { OutcomeCode: RulesEngine.HistoryWindowEmpty, Decisions: null }, "An empty history window makes no decision.");
    }

    private static void Validation()
    {
        var definition = RulesDefinition.Parse(Decisions);
        var rules = definition.Rules;

        Reject(definition with { Rules = [rules[0] with { Decision = null }, .. rules.Skip(1)] }, "RULES_DECISION_UNKNOWN", "rules[0].decision");
        Reject(definition with { Rules = [rules[0] with { Decision = "Ghost" }, .. rules.Skip(1)] }, "RULES_DECISION_UNKNOWN", "rules[0].decision");
        Reject(definition with { Decisions = [] }, "RULES_DECISIONS_COUNT", "decisions");
        Reject(definition with { Decisions = [.. definition.Decisions!, .. Enumerable.Range(0, 6).Select(i => new RulesDecision("Extra" + i))] },
            "RULES_DECISIONS_COUNT", "decisions");
        Reject(definition with { Decisions = [new("Speed"), new("Speed"), new("Watch"), new("Band")] }, "RULES_DECISION_ID_INVALID", "decisions[1].id");
        Reject(definition with { Decisions = [new("Pump speed"), .. definition.Decisions!.Skip(1)] }, "RULES_DECISION_ID_INVALID", "decisions[0].id");
        Reject(definition with { Decisions = [new("Speed", new string('t', RulesSyntax.MaximumTitleLength + 1)), .. definition.Decisions!.Skip(1)] },
            "RULES_TITLE_TOO_LONG", "decisions[0].title");
        Reject(definition with { Decisions = [.. definition.Decisions!, new("Idle")] }, "RULES_DECISION_EMPTY", "decisions[3]");
        var crowded = Enumerable.Range(0, RulesDefinition.MaximumItems + 1)
            .Select(i => new RulesRule("Extra" + i, "false", "Extra.", "EXTRA", null, Decision: "Watch"));
        Reject(definition with { Rules = [.. rules, .. crowded] }, "RULES_TOO_MANY_ITEMS", "decisions[1]");
        Reject(definition with { Rules = [.. rules, rules[2] with { Id = "Copy", Decision = "Speed", ReasonCode = null }] }, "RULES_DECISION_OWNERSHIP", "rules[5]");
        Reject(definition with { Rules = [.. rules, rules[1] with { Id = "Remember", Decision = "Watch" }] }, "RULES_DECISION_OWNERSHIP", "rules[5]");
        Reject(definition with { Rules = [.. rules, rules[0] with { Id = "Speedup", Decision = "Band", Set = null }] }, "RULES_DECISION_OWNERSHIP", "rules[5]");
        Reject(definition with { Rules = [rules[0] with { OutcomeCode = RulesDefinition.DecisionsOutcome }, .. rules.Skip(1)] },
            "RULES_OUTCOME_INVALID", "rules[0].outcomeCode");

        // A module that makes one decision names none on its rules.
        var one = RulesDefinition.Parse(OneDecision);
        Reject(one with { Rules = [one.Rules[0] with { Decision = "Speed" }] }, "RULES_DECISION_UNKNOWN", "rules[0].decision");

        // The same setpoint changed by two rules of one decision is still that decision's alone.
        Expect(RulesEngine.Validate(definition with { Rules = [.. rules, rules[0] with { Id = "Slower", When = "Shortfall > 20" }] }, Inputs).Count == 0,
            "Two rules of one decision may change the same things.");
        var roundTrip = RulesDefinition.Parse(definition.ToJson());
        Expect(roundTrip.ToJson() == definition.ToJson() && roundTrip.Decisions!.Select(item => item.Title).SequenceEqual(["Pump speed", null, "Speed band"]),
            "A definition with decisions round-trips through JSON.");
    }

    private static void Limits()
    {
        // A module with decisions may be up to 64 KB; one without keeps its 32 KB limit.
        var padding = new string(' ', RulesDefinition.MaximumDefinitionBytes);
        RejectParse(OneDecision + padding);
        Expect(RulesDefinition.Parse(Decisions + padding).HasDecisions, "A definition with decisions may be larger than 32 KB.");
        RejectParse(Decisions + new string(' ', RulesDefinition.MaximumDecisionsDefinitionBytes));

        // Eight decisions of thirty-two rules each is the largest module, and it validates and runs quickly.
        var largest = string.Join(",", Enumerable.Range(0, RulesDefinition.MaximumDecisions).SelectMany(decision =>
            Enumerable.Range(0, RulesDefinition.MaximumItems).Select(rule => LargestRule(decision, rule))));
        var decisions = string.Join(",", Enumerable.Range(0, RulesDefinition.MaximumDecisions).Select(decision => "{\"id\":\"D" + decision + "\"}"));
        var json = "{\"parameters\":[],\"calculations\":[],\"decisions\":[" + decisions + "],\"rules\":[" + largest + "]}";
        Expect(json.Length <= RulesDefinition.MaximumDecisionsDefinitionBytes, "The largest module must fit its size limit: " + json.Length);
        var clock = Stopwatch.StartNew();
        var parsed = RulesDefinition.Parse(json);
        var issues = RulesEngine.Validate(parsed, Inputs);
        Expect(issues.Count == 0, "The largest module must validate: " + string.Join(", ", issues.Select(issue => issue.Code)));
        var run = RulesEngine.Run(parsed, Values(50m), Numbers(), new RulesRunContext(Today));
        clock.Stop();
        Expect(run.Decisions!.Count == RulesDefinition.MaximumDecisions && run.Decisions.All(item => item.OutcomeCode == "O31"),
            "Every decision of the largest module reaches its last rule.");
        Expect(clock.Elapsed < TimeSpan.FromSeconds(10), "The largest module took too long to read, check and run: " + clock.Elapsed);
        var tooMany = parsed with { Rules = [.. parsed.Rules, parsed.Rules[0] with { Id = "Extra" }] };
        Expect(RulesEngine.Validate(tooMany, Inputs).Any(issue => issue.Code == "RULES_TOO_MANY_ITEMS"), "More than 256 rules is too many.");
    }

    // The last rule of each decision always matches; the others compare the fill with their own number, which 50 never passes.
    private static string LargestRule(int decision, int rule)
    {
        var when = rule == RulesDefinition.MaximumItems - 1 ? "true" : "Fill < " + rule;
        return "{\"id\":\"R" + decision + "_" + rule + "\",\"decision\":\"D" + decision + "\",\"when\":\"" + when +
               "\",\"reason\":\"r\",\"outcomeCode\":\"O" + rule + "\",\"title\":null,\"recommend\":null}";
    }

    private static void OneDecisionUnchanged()
    {
        var one = RulesDefinition.Parse(OneDecision);
        Expect(!one.HasDecisions && one.ModuleEntryPoint == RulesDefinition.EntryPoint, "A module without decisions keeps the v1 entry point.");
        var json = one.ToJson();
        Expect(!json.Contains("decision", StringComparison.Ordinal), "A module without decisions writes no decision members: " + json);
        var run = RulesEngine.Run(one, Values(50m), Numbers());
        Expect(run is { OutcomeCode: "SLOW", RuleId: "Slow", Decisions: null } && !run.Trace.Any(step => step.Kind == "decision"),
            "A module without decisions runs exactly as before.");
    }

    private static void Scenarios()
    {
        var definition = RulesDefinition.Parse(Decisions);
        var passing = Case("short") with
        {
            ExpectedOutcome = RulesDefinition.DecisionsOutcome,
            ExpectedDecisions = new Dictionary<string, RulesDecisionExpectation>
            {
                ["Speed"] = new("SLOW", "SHORT"),
                ["Watch"] = new("DAILY", "NONE", "NONE"),
                ["Band"] = new(GroupStatus: RulesGroupResult.ProposedStatus)
            },
            ExpectedGroup = new Dictionary<string, decimal> { ["VFDMinSPM"] = 7m, ["VFDMaxSPM"] = 9m },
            ExpectedState = new Dictionary<string, string> { ["Slowed"] = "true" },
            ExpectedAlarms = new Dictionary<string, string> { ["FILL_LOW"] = "clear" }
        };
        var evidence = GuidedRulesCases.Run(definition, Inputs, [passing]).Single();
        Expect(evidence.OutcomeCode == RulesDefinition.DecisionsOutcome && evidence.ExpectedDecisions!.Count == 3 &&
               evidence.Decisions!.Select(item => (item.DecisionId, item.OutcomeCode, item.ReasonCode, item.GroupStatus)).SequenceEqual(
                   [("Speed", "SLOW", (string?)"SHORT", (string?)null), ("Watch", "DAILY", null, null), ("Band", "RETUNE", "RETUNED", RulesGroupResult.ProposedStatus)]),
            "The evidence keeps what each decision did beside what was expected.");
        Expect(GuidedRulesCases.ToJson([evidence]).Contains("\"decisions\":[{\"decisionId\":\"Speed\"", StringComparison.Ordinal),
            "The evidence is written with each decision.");

        Fails(definition, passing with { ExpectedDecisions = Expect1("Speed", new("STEADY")) }, GuidedRulesCases.ExpectationFailed,
            "expected decision Speed to produce STEADY but it produced SLOW");
        Fails(definition, passing with { ExpectedDecisions = Expect1("Watch", new(ReasonCode: "VERY_LOW")) }, GuidedRulesCases.ExpectationFailed,
            "expected decision Watch to give reason code VERY_LOW but it gave NONE");
        Fails(definition, passing with { ExpectedDecisions = Expect1("Band", new(GroupStatus: RulesGroupResult.HeldStatus)) },
            GuidedRulesCases.ExpectationFailed, "expected the group of decision Band to be held but it was proposed");
        Fails(definition, passing with { ExpectedGroup = new Dictionary<string, decimal> { ["VFDMinSPM"] = 6m } }, GuidedRulesCases.ExpectationFailed,
            "VFDMinSPM");

        // A decision that no rule decided is expected as NONE.
        var guarded = Case("guarded") with
        {
            PreviousState = new Dictionary<string, string> { ["oncePer:Daily"] = "2000-01-01" },
            ExpectedDecisions = Expect1("Watch", new(GuidedRulesCases.NoOutcome, GuidedRulesCases.NoOutcome, GuidedRulesCases.NoOutcome))
        };
        Expect(GuidedRulesCases.Run(definition, Inputs, [guarded]).Single().Decisions![1].OutcomeCode == RulesDefinition.NoMatchOutcome,
            "A decision no rule decided is checked as NONE.");
        Fails(definition, guarded with { ExpectedDecisions = Expect1("Watch", new("DAILY")) }, GuidedRulesCases.ExpectationFailed,
            "expected decision Watch to produce DAILY but it produced NONE");

        // The band group held: that decision's status is checked on its own, and nothing changes together.
        var held = Case("held") with
        {
            Settings = new Dictionary<string, decimal> { ["Lift"] = 0.5m },
            ExpectedDecisions = new Dictionary<string, RulesDecisionExpectation>
            {
                ["Speed"] = new("SLOW"), ["Band"] = new("HOLD_SPEED_WINDOW", "WINDOW_TOO_NARROW", RulesGroupResult.HeldStatus)
            },
            ExpectedGroup = new Dictionary<string, decimal>()
        };
        Expect(GuidedRulesCases.Run(definition, Inputs, [held]).Single().Decisions![2].GroupStatus == RulesGroupResult.HeldStatus,
            "A held decision is kept as held.");

        // An audit that stops the run before its decisions fails each decision it expected.
        var audited = definition with { Audits = [new RulesAudit("Mode", new RulesAuditFailure("HOLD", "NOT_AUTO"), Elements: ["Mode"], Expected: "Auto")] };
        var withMode = Inputs.Append(new RulesInput("Mode", null, RulesInput.EnumKind, true, ["Auto", "Manual"])).ToArray();
        var stopped = passing with { ExpectedOutcome = null, TextValues = new Dictionary<string, string> { ["Mode"] = "Manual" } };
        Fails(audited, withMode, stopped, GuidedRulesCases.ExpectationFailed, "expected decision Speed to be made but the run stopped with HOLD");

        // Expectations that can never be checked are refused before the run.
        Fails(definition, passing with { ExpectedGroupStatus = RulesGroupResult.ProposedStatus }, GuidedRulesCases.CasesInvalid,
            "expect the group status of each decision instead");
        Fails(definition, passing with { ExpectedDecisions = Expect1("Ghost", new("SLOW")) }, GuidedRulesCases.CasesInvalid,
            "'Ghost' is not a decision of this module");
        Fails(definition, passing with { ExpectedDecisions = Expect1("Speed", null!) }, GuidedRulesCases.CasesInvalid,
            "say what decision 'Speed' should do");
        Fails(definition, passing with { ExpectedDecisions = Expect1("Speed", new(" SLOW")) }, GuidedRulesCases.CasesInvalid,
            "the expected outcome of decision 'Speed' must be a code");
        Fails(definition, passing with { ExpectedDecisions = Expect1("Speed", new(ReasonCode: new string('A', 65))) }, GuidedRulesCases.CasesInvalid,
            "the expected reason code of decision 'Speed' must be a code");
        Fails(definition, passing with { ExpectedDecisions = Expect1("Band", new(GroupStatus: "raised")) }, GuidedRulesCases.CasesInvalid,
            "expect the group of decision 'Band' to be proposed, held or NONE");
        var one = RulesDefinition.Parse(OneDecision);
        Fails(one, Inputs, Case("one") with { ExpectedDecisions = Expect1("Speed", new("SLOW")) }, GuidedRulesCases.CasesInvalid,
            "this module makes one decision");
    }

    private static async Task ModuleAsync()
    {
        var module = await LoadAsync(Decisions, RulesDefinition.DecisionsEntryPoint, "1.3.0");
        var asset = Guid.NewGuid();
        var done = await module.ExecuteAsync(Context(module, asset, 50m, "{}"));
        Expect(done.OutcomeCode == RulesDefinition.DecisionsOutcome && done.ControlIntents.Count == 0, "The module reports its decisions as evaluated.");
        Expect(done.Recommendations.Select(item => (item.Code, item.Title, item.Quantity, item.SuggestedValue)).SequenceEqual(
            [("SLOW", "Slow the pump", "PumpSpeed", 7m), ("RETUNE", "Retune speeds", "VFDMinSPM", 7m), ("RETUNE", "Retune speeds", "VFDMaxSPM", 9m)]),
            "Each decision brings its own recommendations, coded by its own outcome.");
        Expect(done.ActionGroups!.Single() is { GroupId: "Retune", Status: RulesGroupResult.ProposedStatus, ReasonCode: "RETUNED" },
            "A decision's group is kept as evidence.");
        Expect(done.Decisions!.Select(item => (item.DecisionId, item.OutcomeCode, item.RuleId, item.ReasonCode)).SequenceEqual(
            [("Speed", "SLOW", (string?)"Slow", (string?)"SHORT"), ("Watch", "DAILY", "Daily", null), ("Band", "RETUNE", "Retune", "RETUNED")]),
            "The module reports what each decision did.");
        // Gap 64: each decision names its rule's title as the author wrote it, so run details read as the author's words.
        Expect(done.Decisions!.Select(item => item.Title).SequenceEqual(["Slow the pump", null, "Retune speeds"]) && done.Rule is null,
            "Each decision carries its rule's title, and a module that makes several reports no single rule.");
        Expect(done.StateUpdates["Slowed"] == "true" && done.StateUpdates["oncePer:Daily"] == "2026-12-18", "The module keeps every decision's state.");

        var held = await module.ExecuteAsync(Context(module, asset, 50m, """{"Lift":0.5}"""));
        Expect(held.Recommendations.Single() is { Code: "SLOW", Quantity: "PumpSpeed" } &&
               held.ActionGroups!.Single() is { Status: RulesGroupResult.HeldStatus, FailedInvariant: "MinWindow" },
            "A held group emits nothing for its own decision, and the other decisions still advise.");

        var single = await LoadAsync(OneDecision, RulesDefinition.EntryPoint, "1.1.0");
        var alone = await single.ExecuteAsync(Context(single, asset, 50m, "{}"));
        Expect(alone is { OutcomeCode: "SLOW", Decisions: null }, "A module that makes one decision reports no decisions.");
        Expect(alone.Rule is { RuleId: "Slow", Title: null, Reason: "Short." },
            "A module that makes one decision reports the rule that decided it, with its reason (gap 64).");

        // The entry point and the definition must agree, both ways.
        await RejectAsync(() => LoadAsync(Decisions, RulesDefinition.EntryPoint, "1.3.0"), "MODULE_DECLARATIVE_CONTRACT_INVALID");
        await RejectAsync(() => LoadAsync(OneDecision, RulesDefinition.DecisionsEntryPoint, "1.3.0"), "MODULE_DECLARATIVE_CONTRACT_INVALID");
    }

    private static async Task PackageAsync()
    {
        var manifest = Manifest(GuidedContractDraft.UnsetEntryPoint, "1.1.0");
        var several = await RulesPackageBuilder.BuildAsync(manifest, RulesDefinition.Parse(Decisions));
        Expect(several.Package.Manifest is { EntryPoint: RulesDefinition.DecisionsEntryPoint, MinimumSdkVersion: "1.3.0" } &&
               several.Package.RulesModule is { Definition.HasDecisions: true },
            "A module with decisions is packaged under the v2 entry point and needs SDK 1.3.");
        var one = await RulesPackageBuilder.BuildAsync(manifest, RulesDefinition.Parse(OneDecision));
        Expect(one.Package.Manifest is { EntryPoint: RulesDefinition.EntryPoint, MinimumSdkVersion: "1.1.0" },
            "A module without decisions is packaged as before.");

        LogicModulePackageCompatibility.ValidateHost(several.Package.Manifest, LogicRuntimeKind.DotNet, "1.3.0");
        try
        {
            LogicModulePackageCompatibility.ValidateHost(several.Package.Manifest, LogicRuntimeKind.DotNet, "1.2.0");
            throw new InvalidOperationException("A host older than SDK 1.3 must refuse a module with decisions.");
        }
        catch (WellSiteAutoPilotException error) when (error.Code == "MODULE_SDK_INCOMPATIBLE") { }
        LogicModulePackageCompatibility.ValidateHost(one.Package.Manifest, LogicRuntimeKind.DotNet, "1.2.0");
        var host = typeof(ILogicModuleV1).Assembly.GetName().Version!;
        Expect(host >= new Version(1, 3, 0), "This worker's SDK must run modules with decisions: " + host);
    }

    private static void WorkerOutput()
    {
        var result = new LogicModuleExecutionResult(RulesDefinition.DecisionsOutcome, [], [], [], new Dictionary<string, string>())
        {
            Decisions = [new("Speed", "SLOW", "Slow", "Short by 10.", "SHORT"), new("Watch", RulesDefinition.NoMatchOutcome, null, null, null)]
        };
        using var output = JsonDocument.Parse(new ObservedExecutionResult(result, []).SerializeOutput());
        var written = output.RootElement.GetProperty("decisions");
        Expect(written.GetArrayLength() == 2 && written[0].GetProperty("decisionId").GetString() == "Speed" &&
               written[0].GetProperty("reasonCode").GetString() == "SHORT" && written[1].GetProperty("outcomeCode").GetString() == RulesDefinition.NoMatchOutcome,
            "Each decision is written to the run output.");
        using var quiet = JsonDocument.Parse(new ObservedExecutionResult(result with { Decisions = null }, []).SerializeOutput());
        Expect(!quiet.RootElement.TryGetProperty("decisions", out _), "A run of a module that makes one decision writes no decisions.");
    }

    private static LogicModuleManifest Manifest(string entryPoint, string sdk) =>
        new(1, "guided.decisions", "1.0.0", "Decisions", "Test", LogicRuntimeKind.DotNet, ExecutionProfile.ScheduledOneShot, entryPoint, sdk,
            [new("well", 1, 1, null, [])],
            [new("fill", "well", "Fill", "Current", "%", 3600, false),
             new("speed", "well", "Speed", "Current", "spm", 3600, false),
             new("target", "well", "Target", "Current", "spm", 3600, false),
             new("min", "well", "MinSpm", "Current", "spm", 3600, false),
             new("max", "well", "MaxSpm", "Current", "spm", 3600, false)], []);

    private static async Task<DeclarativeRulesModule> LoadAsync(string definition, string entryPoint, string sdk)
    {
        var manifest = Manifest(entryPoint, sdk) with
        {
            ParameterSchema = JsonSerializer.Deserialize<JsonElement>(DeclarativeRulesModule.ParameterSchemaJson(RulesDefinition.Parse(definition)))
        };
        using var bytes = new MemoryStream(RulesModuleChecks.Pack(manifest, definition));
        var inspected = await LogicModulePackageReader.ReadAsync(bytes);
        return inspected.RulesModule ?? throw new InvalidOperationException("A rules package must load a rules module.");
    }

    private static LogicModuleExecutionContext Context(DeclarativeRulesModule module, Guid asset, decimal fill, string settings) =>
        new(Guid.NewGuid(), module.Identity, "corr", Today, settings, [new("well", asset, "{}")],
        [
            new("fill", asset, "Fill", fill, "%", Today.AddMinutes(-5), "Good", "fixture"),
            new("speed", asset, "Speed", 8m, "spm", Today.AddMinutes(-5), "Good", "fixture"),
            new("target", asset, "Target", 8m, "spm", Today.AddMinutes(-5), "Good", "fixture"),
            new("min", asset, "MinSpm", 5m, "spm", Today.AddMinutes(-5), "Good", "fixture"),
            new("max", asset, "MaxSpm", 10m, "spm", Today.AddMinutes(-5), "Good", "fixture")
        ]);

    private static RulesCase Case(string name) =>
        new(name, new Dictionary<string, decimal> { ["Fill"] = 50m, ["Speed"] = 8m, ["Target"] = 8m, ["MinSpm"] = 5m, ["MaxSpm"] = 10m },
            new Dictionary<string, decimal>(), null);

    private static Dictionary<string, RulesDecisionExpectation> Expect1(string id, RulesDecisionExpectation expectation) =>
        new() { [id] = expectation };

    private static Dictionary<string, RuleValue> Values(decimal fill) =>
        Numbers(("Fill", fill), ("Speed", 8m), ("Target", 8m), ("MinSpm", 5m), ("MaxSpm", 10m));

    private static Dictionary<string, RuleValue> Numbers(params (string Name, decimal Value)[] items) =>
        items.ToDictionary(item => item.Name, item => RuleValue.OfNumber(item.Value), StringComparer.Ordinal);

    private static void Reject(RulesDefinition definition, string code, string path)
    {
        var issues = RulesEngine.Validate(definition, Inputs);
        Expect(issues.Any(issue => issue.Code == code && issue.Path == path),
            "Expected " + code + " at " + path + " but got " + string.Join(", ", issues.Select(issue => issue.Code + " at " + issue.Path)));
    }

    private static void RejectParse(string json)
    {
        try
        {
            RulesDefinition.Parse(json);
        }
        catch (RuleExpressionException error) when (error.Code == "RULES_DEFINITION_INVALID") { return; }
        throw new InvalidOperationException("A definition over its size limit must be refused.");
    }

    private static void Fails(RulesDefinition definition, RulesCase scenario, string code, string message) =>
        Fails(definition, Inputs, scenario, code, message);

    private static void Fails(RulesDefinition definition, RulesInput[] inputs, RulesCase scenario, string code, string message)
    {
        try
        {
            GuidedRulesCases.Run(definition, inputs, [scenario]);
        }
        catch (WellSiteAutoPilotException error) when (error.Code == code && error.Message.Contains(message, StringComparison.Ordinal)) { return; }
        catch (WellSiteAutoPilotException error)
        {
            throw new InvalidOperationException("Expected " + code + " with '" + message + "' for scenario '" + scenario.Name + "' but got " +
                error.Code + ": " + error.Message);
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
