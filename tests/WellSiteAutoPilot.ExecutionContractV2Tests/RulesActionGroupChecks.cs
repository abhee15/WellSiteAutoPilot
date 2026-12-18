using System.Text.Json;
using WellSiteAutoPilot.Application.Logic;
using WellSiteAutoPilot.Application.Logic.Rules;
using WellSiteAutoPilot.Domain.Logic;
using WellSiteAutoPilot.ModuleSdk;
using WellSiteAutoPilot.ModuleSdk.Rules;
using WellSiteAutoPilot.Worker.DotNet.Execution;

namespace WellSiteAutoPilot.ExecutionContractV2Tests;

/// <summary>Action groups: setpoints proposed together with invariants and a rollback plan, through the real rules engine and module.</summary>
internal static class RulesActionGroupChecks
{
    private const string Retune = """
        {
          "parameters": [
            { "id": "Window", "unit": "spm", "default": 2, "minimum": 0, "maximum": 10, "assignable": true },
            { "id": "Lift", "unit": "spm", "default": 1, "minimum": 0, "maximum": 5, "assignable": true }
          ],
          "calculations": [],
          "rules": [
            {
              "id": "Retune", "when": "true", "reason": "Retune speeds around {Target}.", "outcomeCode": "RETUNE", "title": "Retune speeds",
              "reasonCode": "RETUNED", "recommend": null,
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

    private static readonly RulesInput[] Inputs = [new("Target", "spm"), new("MinSpm", "spm"), new("MaxSpm", "spm")];

    public static async Task RunAsync()
    {
        Engine();
        Diagnostics();
        await ModuleAsync();
        WorkerOutput();
    }

    private static void Engine()
    {
        var definition = RulesDefinition.Parse(Retune);
        Expect(RulesEngine.Validate(definition, Inputs).Count == 0, "The group definition must validate.");

        var applied = RulesEngine.Run(definition, Numbers(("Target", 8m), ("MinSpm", 5m), ("MaxSpm", 10m)), Numbers());
        Expect(applied.OutcomeCode == "RETUNE" && applied.Proposal is null && applied.ReasonCode == "RETUNED", "A met group is proposed as a group.");
        Expect(applied.Group is { Status: "proposed", Members.Count: 2 } group &&
            group.Members.Select(m => (m.Setpoint, m.SuggestedValue, m.PreviousValue)).SequenceEqual([("VFDMinSPM", 7m, 5m), ("VFDMaxSPM", 9m, 10m)]),
            "Every member is proposed with the value it had.");
        Expect(applied.Group!.Rollback.Select(step => (step.Setpoint, step.Value)).SequenceEqual([("VFDMaxSPM", 10m), ("VFDMinSPM", 5m)]),
            "The rollback restores previous values in reverse order.");

        var held = RulesEngine.Run(definition, Numbers(("Target", 8m), ("MinSpm", 5m), ("MaxSpm", 10m)), Numbers(("Lift", 0.5m)));
        Expect(held.OutcomeCode == "HOLD_SPEED_WINDOW" && held.ReasonCode == "WINDOW_TOO_NARROW" && held.Proposal is null,
            "A violated invariant holds the whole group.");
        Expect(held.Reason == "Max 8.5 minus min 7 must be at least 2.", "The hold reason names the proposed values: " + held.Reason);
        Expect(held.Group is { Status: "held", FailedInvariant: "MinWindow", Rollback.Count: 0 }, "A held group carries no rollback.");

        var partial = RulesEngine.Run(definition, Numbers(("Target", 8m), ("MinSpm", 7m), ("MaxSpm", 10m)), Numbers());
        Expect(partial.Group!.Members.Select(m => m.Changed).SequenceEqual([false, true]) && partial.Group.Rollback.Single().Setpoint == "VFDMaxSPM",
            "A member already at its value stays in the group but is not rolled back.");

        // Invariants judge the set that results: here min stays at 7 while max is lowered to 8.5, which is too narrow.
        var current = RulesEngine.Run(definition, Numbers(("Target", 8m), ("MinSpm", 7m), ("MaxSpm", 10m)), Numbers(("Lift", 0.5m)));
        Expect(current.OutcomeCode == "HOLD_SPEED_WINDOW", "Unchanged members count with their current value in the invariants.");

        var none = RulesEngine.Run(definition, Numbers(("Target", 8m), ("MinSpm", 7m), ("MaxSpm", 9m)), Numbers());
        Expect(none.OutcomeCode == "RETUNE" && none.Group is null, "A group whose members all hold their values proposes nothing.");

        try
        {
            RulesEngine.Run(definition, Numbers(("Target", 8m), ("MinSpm", 5m)), Numbers());
            throw new InvalidOperationException("A group that cannot read a member must fail the run, not emit part of it.");
        }
        catch (RuleExpressionException error) when (error.Code == "RULES_VALUE_MISSING") { }
    }

    private static void Diagnostics()
    {
        Reject(Retune.Replace("\"setpoint\": \"VFDMaxSPM\"", "\"setpoint\": \"VFDMinSPM\"", StringComparison.Ordinal), Inputs, "RULES_GROUP_SETPOINT_DUPLICATE");
        Reject(Retune.Replace("VFDMaxSPM - VFDMinSPM >= Window", "VFDMaxSPM - Ghost >= Window", StringComparison.Ordinal), Inputs, "RULE_EXPRESSION_UNKNOWN_NAME");
        Reject(Retune.Replace("Max {VFDMaxSPM}", "Max {Ghost}", StringComparison.Ordinal), Inputs, "RULES_REASON_UNKNOWN_NAME");
        Reject(Retune.Replace("VFDMaxSPM - VFDMinSPM >= Window", "VFDMaxSPM - VFDMinSPM", StringComparison.Ordinal), Inputs, "RULE_EXPRESSION_TYPE");
        Reject(Retune, [new("Target", "spm"), new("MinSpm", "spm"), new("MaxSpm", "spm"), new("VFDMinSPM", "spm")], "RULES_GROUP_SETPOINT_INVALID");
        Reject(Retune.Replace("\"setpoint\": \"VFDMaxSPM\"", "\"setpoint\": \"Max SPM\"", StringComparison.Ordinal), Inputs, "RULES_GROUP_SETPOINT_INVALID");
        Reject(Retune.Replace("\"currentValue\": \"MaxSpm\"", "\"currentValue\": null", StringComparison.Ordinal), Inputs, "RULES_CURRENT_VALUE_REQUIRED");
        Reject(Retune.Replace("\"unit\": \"spm\", \"currentValue\": \"MinSpm\"", "\"unit\": \"spm\", \"command\": \"SET_MIN\", \"currentValue\": \"MinSpm\"", StringComparison.Ordinal), Inputs, "RULES_GROUP_COMMAND_MIXED");
        Reject(Retune.Replace("\"recommend\": null", "\"recommend\": { \"setpoint\": \"X\", \"valueExpression\": \"Target\", \"unit\": \"spm\", \"currentValue\": null, \"minimum\": null, \"maximum\": null, \"maximumChange\": null }", StringComparison.Ordinal), Inputs, "RULES_GROUP_RECOMMEND_CONFLICT");
        Reject(Retune.Replace("\"outcomeCode\": \"HOLD_SPEED_WINDOW\"", "\"outcomeCode\": \"hold\"", StringComparison.Ordinal), Inputs, "RULES_OUTCOME_INVALID");
        Reject(Retune.Replace("\"id\": \"MinWindow\"", "\"id\": \"Min Window\"", StringComparison.Ordinal), Inputs, "RULES_ID_INVALID");

        Expect(RulesDefinition.Parse(Retune.Replace(" \"recommend\": null,", "", StringComparison.Ordinal)).Rules[0].Group is not null,
            "A group rule must parse without an explicit recommend.");

        var single = RulesDefinition.Parse(Retune);
        var oneMember = single with { Rules = [single.Rules[0] with { Group = single.Rules[0].Group! with { Members = [single.Rules[0].Group!.Members[0]] } }] };
        Expect(RulesEngine.Validate(oneMember, Inputs).Any(issue => issue.Code == "RULES_GROUP_SIZE"), "A group needs at least two setpoints.");
        Expect(RulesDefinition.Parse(oneMember.ToJson()).Rules[0].Group!.Members.Count == 1, "A definition with a group must round-trip through JSON.");
    }

    private static async Task ModuleAsync()
    {
        var now = DateTimeOffset.UtcNow;
        var asset = Guid.NewGuid();
        var advisory = await LoadAsync(Retune, []);
        var done = await advisory.ExecuteAsync(Context(advisory, asset, now, 5m, 10m, "{}"));
        Expect(done.Recommendations.Count == 2 && done.ControlIntents.Count == 0 &&
            done.Recommendations.Select(r => (r.Quantity, r.SuggestedValue)).SequenceEqual([("VFDMinSPM", 7m), ("VFDMaxSPM", 9m)]),
            "An advisory group emits one recommendation per changed setpoint.");
        var evidence = done.ActionGroups!.Single();
        Expect(evidence is { GroupId: "Retune", Status: "proposed", ReasonCode: "RETUNED" } && evidence.Rollback.Count == 2 &&
            evidence.Members.Select(m => m.PreviousValue).SequenceEqual([5m, 10m]), "The group evidence records the rollback values.");

        var held = await advisory.ExecuteAsync(Context(advisory, asset, now, 5m, 10m, """{"Lift":0.5}"""));
        Expect(held.OutcomeCode == "HOLD_SPEED_WINDOW" && held.Recommendations.Count == 0 && held.ControlIntents.Count == 0,
            "A held group emits no intent at all.");
        Expect(held.ActionGroups!.Single() is { Status: "held", FailedInvariant: "MinWindow", Reason: "Max 8.5 minus min 7 must be at least 2." },
            "A held group is recorded with its templated reason.");

        var commanded = Retune.Replace("\"unit\": \"spm\", \"currentValue\": \"MinSpm\"", "\"unit\": \"spm\", \"command\": \"SET_MIN\", \"currentValue\": \"MinSpm\"", StringComparison.Ordinal)
            .Replace("\"unit\": \"spm\", \"currentValue\": \"MaxSpm\"", "\"unit\": \"spm\", \"command\": \"SET_MAX\", \"currentValue\": \"MaxSpm\"", StringComparison.Ordinal);
        var controlled = await LoadAsync(commanded, [new("cmd-min", "well", "SET_MIN", "VFDMinSPM", "spm"), new("cmd-max", "well", "SET_MAX", "VFDMaxSPM", "spm")]);
        var sent = await controlled.ExecuteAsync(Context(controlled, asset, now, 5m, 10m, "{}"));
        Expect(sent.Recommendations.Count == 0 && sent.ControlIntents.Select(c => (c.Command, c.RequestedValue)).SequenceEqual([("SET_MIN", 7m), ("SET_MAX", 9m)]),
            "A commanded group emits one control intent per changed setpoint.");

        try
        {
            await LoadAsync(commanded, [new("cmd-min", "well", "SET_MIN", "VFDMinSPM", "spm")]);
            throw new InvalidOperationException("A group command the module does not declare must be refused.");
        }
        catch (WellSiteAutoPilot.Failures.WellSiteAutoPilotException error) when (error.Code == "MODULE_DECLARATIVE_CONTRACT_INVALID") { }
    }

    private static void WorkerOutput()
    {
        var group = new ActionGroupDraft("Retune", "proposed", "Retune speeds.", "RETUNED",
            [new("VFDMinSPM", 7m, 5m, "spm", true)], [new("VFDMinSPM", 5m, "spm")], null);
        var result = new LogicModuleExecutionResult("RETUNE", [], [], [], new Dictionary<string, string>()) { ActionGroups = [group] };
        using var output = JsonDocument.Parse(new ObservedExecutionResult(result, []).SerializeOutput());
        var written = output.RootElement.GetProperty("actionGroups")[0];
        Expect(written.GetProperty("status").GetString() == "proposed" && written.GetProperty("rollback")[0].GetProperty("value").GetDecimal() == 5m &&
            written.GetProperty("members")[0].GetProperty("previousValue").GetDecimal() == 5m, "Action groups were not written to the run output.");
        using var quiet = JsonDocument.Parse(new ObservedExecutionResult(result with { ActionGroups = null }, []).SerializeOutput());
        Expect(!quiet.RootElement.TryGetProperty("actionGroups", out _), "A run without a group must not write a group member.");
    }

    private static async Task<DeclarativeRulesModule> LoadAsync(string definition, LogicCommandRequirement[] commands)
    {
        var parsed = RulesDefinition.Parse(definition);
        var manifest = new LogicModuleManifest(1, "guided.vsd-retune", "1.0.0", "VSD retune", "Test",
            LogicRuntimeKind.DotNet, ExecutionProfile.ScheduledOneShot, RulesDefinition.EntryPoint, "1.1.0",
            [new("well", 1, 1, null, [])],
            [new("target", "well", "Target", "Current", "spm", 3600, false),
             new("min", "well", "MinSpm", "Current", "spm", 3600, false),
             new("max", "well", "MaxSpm", "Current", "spm", 3600, false)], commands,
            ParameterSchema: JsonSerializer.Deserialize<JsonElement>(DeclarativeRulesModule.ParameterSchemaJson(parsed)));
        using var bytes = new MemoryStream(RulesModuleChecks.Pack(manifest, definition));
        var inspected = await LogicModulePackageReader.ReadAsync(bytes);
        return inspected.RulesModule ?? throw new InvalidOperationException("A rules package must load a rules module.");
    }

    private static LogicModuleExecutionContext Context(DeclarativeRulesModule module, Guid asset, DateTimeOffset now,
        decimal min, decimal max, string settings) =>
        new(Guid.NewGuid(), module.Identity, "corr", now, settings, [new("well", asset, "{}")],
        [
            new("target", asset, "Target", 8m, "spm", now.AddMinutes(-5), "Good", "fixture"),
            new("min", asset, "MinSpm", min, "spm", now.AddMinutes(-5), "Good", "fixture"),
            new("max", asset, "MaxSpm", max, "spm", now.AddMinutes(-5), "Good", "fixture")
        ]);

    private static void Reject(string json, RulesInput[] inputs, string code)
    {
        var issues = RulesEngine.Validate(RulesDefinition.Parse(json), inputs);
        Expect(issues.Any(issue => issue.Code == code), "Expected " + code + " but got " + string.Join(",", issues.Select(i => i.Code)));
    }

    private static void Expect(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private static Dictionary<string, RuleValue> Numbers(params (string Name, decimal Value)[] items) =>
        items.ToDictionary(item => item.Name, item => RuleValue.OfNumber(item.Value), StringComparer.Ordinal);
}
