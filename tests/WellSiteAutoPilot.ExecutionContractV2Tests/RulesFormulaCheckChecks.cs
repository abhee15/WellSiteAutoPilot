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
/// Checks written as one yes or no formula: a range, a relationship between inputs, a guarded optional input. They read
/// inputs, settings and previous run state but no calculation, fail like a listed check, say what was not true, and a
/// package that uses one needs SDK 1.3. A module whose checks all list inputs is exactly what it was.
/// </summary>
internal static class RulesFormulaCheckChecks
{
    private const string Formulas = """
        {
          "parameters": [ { "id": "MaxFill", "unit": "%", "default": 100, "minimum": 0, "maximum": 100, "assignable": true } ],
          "calculations": [ { "id": "Room", "expression": "MaxFill - Fill", "unit": "%" } ],
          "auditMode": "all",
          "audits": [
            { "id": "FillRange", "onFail": { "outcomeCode": "HOLD", "reasonCode": "FILL_RANGE", "reason": "{Audit}: {Check} is not true at {Fill}.", "alarm": { "id": "FILL_BAD", "action": "set" } },
              "check": "Fill >= 0 and Fill <= MaxFill" },
            { "id": "Speeds", "onFail": { "outcomeCode": "HOLD" }, "check": "MinSpeed < MaxSpeed" },
            { "id": "Torque", "onFail": { "outcomeCode": "HOLD" }, "check": "not hasValue(Torque) or Torque < 90" },
            { "id": "Load", "onFail": { "outcomeCode": "HOLD" }, "check": "Load < 30000" }
          ],
          "rules": [ { "id": "Ok", "when": "true", "reason": "Room {Room}.", "outcomeCode": "OK", "title": null, "recommend": null } ]
        }
        """;

    private const string Listed = """
        {
          "parameters": [],
          "calculations": [],
          "audits": [ { "id": "Mode", "elements": ["Mode"], "expected": "Auto", "onFail": { "outcomeCode": "HOLD" } } ],
          "rules": [ { "id": "Ok", "when": "true", "reason": "Fine.", "outcomeCode": "OK", "title": null, "recommend": null } ]
        }
        """;

    private static readonly RulesInput[] Inputs =
    [
        new("Fill", "%"), new("MinSpeed", "spm"), new("MaxSpeed", "spm"),
        new("Torque", "%", Required: false), new("Load", "lb", Required: false)
    ];

    private static readonly RulesInput[] ModeInputs = [new("Mode", null, RulesInput.EnumKind, true, ["Auto", "Manual"])];
    private static readonly DateTimeOffset Today = new(2026, 12, 18, 12, 0, 0, TimeSpan.Zero);

    public static async Task RunAsync()
    {
        Engine();
        Validation();
        Shape();
        await PackageAsync();
        Console.WriteLine("Rules formula check checks passed.");
    }

    private static void Engine()
    {
        var definition = RulesDefinition.Parse(Formulas);
        var issues = RulesEngine.Validate(definition, Inputs);
        Expect(issues.Count == 0, "A valid definition with formula checks: " + string.Join(", ", issues.Select(issue => issue.Code + " " + issue.Message)));

        var ok = Run(definition, Values(50m, 2m, 8m, torque: 40m, load: 20000m));
        Expect(ok is { OutcomeCode: "OK", Reason: "Room 50." } && ok.Audits!.All(audit => audit.Passed) && ok.Audits!.Count == 4,
            "Every formula that is true lets the rules run.");
        Expect(ok.Trace.Count(step => step is { Kind: "audit", Detail: "passed" }) == 4, "The trace shows each check that passed.");

        var guarded = Run(definition, Values(50m, 2m, 8m, load: 20000m));
        Expect(guarded.OutcomeCode == "OK", "A formula that tests hasValue passes when an optional input has no value.");

        var range = Run(definition, Values(120m, 2m, 8m, load: 20000m));
        Expect(range is { OutcomeCode: "HOLD", RuleId: "FillRange", ReasonCode: "FILL_RANGE", Reason: "FillRange: Fill >= 0 and Fill <= MaxFill is not true at 120." },
            "A range check fails with its reason, which can show the formula and the values it read: " + range.Reason);
        Expect(range.AlarmIntents!.Single() is { Id: "FILL_BAD", Action: "set", Source: "audit:FillRange" }, "A failed formula check raises its alarm.");
        Expect(range.Trace.Any(step => step is { Kind: "audit", Id: "FillRange", Detail: "not true: Fill >= 0 and Fill <= MaxFill" }),
            "The trace says which formula was not true.");
        Expect(range.Calculations.Count == 0, "A failed check stops the run before the calculations.");

        var setting = RulesEngine.Run(definition, Values(90m, 2m, 8m, load: 20000m),
            new Dictionary<string, RuleValue> { ["MaxFill"] = RuleValue.OfNumber(80m) }, new RulesRunContext(Today));
        Expect(setting.RuleId == "FillRange", "A formula check reads a setting's assigned value.");

        var crossed = Run(definition, Values(50m, 9m, 8m, torque: 95m, load: 20000m));
        Expect(crossed is { OutcomeCode: "HOLD", RuleId: "Speeds", ReasonCode: null } &&
               crossed.Reason == "Audit Speeds failed: MinSpeed < MaxSpeed is not true. Audit Torque failed: not hasValue(Torque) or Torque < 90 is not true." &&
               crossed.Audits!.Where(audit => !audit.Passed).Select(audit => audit.Id).SequenceEqual(["Speeds", "Torque"]),
            "A relationship between inputs is checked, and report-all lists every formula that was not true: " + crossed.Reason);

        var missing = Run(definition, Values(50m, 2m, 8m));
        var load = missing.Audits!.Single(audit => audit.Id == "Load");
        Expect(missing is { OutcomeCode: "HOLD", RuleId: "Load", ReasonCode: RulesEngine.AuditElementMissing, Reason: "Audit Load: no value for Load." } &&
               !load.Passed && load.Missing.SequenceEqual(["Load"]),
            "A formula that reads an optional input without hasValue fails as missing when the input has no value: " + missing.Reason);
        Expect(missing.Trace.Any(step => step is { Kind: "audit", Id: "Load", Detail: "no value for Load" }), "The trace names the missing input.");

        var first = RulesDefinition.Parse(Formulas.Replace("\"auditMode\": \"all\"", "\"auditMode\": \"first\"", StringComparison.Ordinal));
        var stops = Run(first, Values(120m, 9m, 8m, load: 20000m));
        Expect(stops.Audits!.Count == 1 && stops.RuleId == "FillRange", "First-fail stops at the first formula that is not true.");
    }

    private static void Validation()
    {
        var definition = RulesDefinition.Parse(Formulas);
        var calculation = Audit(definition, 1, item => item with { Check = "Room > 0" });
        var refused = RulesEngine.Validate(calculation, Inputs).SingleOrDefault(issue => issue.Path == "audits[1].check");
        Expect(refused is { Code: "RULE_EXPRESSION_UNKNOWN_NAME" } &&
               refused.Message == "Checks run before the calculations, so 'Room' has no value yet. Read inputs, settings and previous values.",
            "A formula check that reads a calculation is refused with the reason: " + refused?.Message);
        Reject(Audit(definition, 1, item => item with { Check = "Ghost > 0" }), "RULE_EXPRESSION_UNKNOWN_NAME", "audits[1].check");
        Expect(RulesEngine.Validate(Audit(definition, 1, item => item with { Check = "Ghost > 0" }), Inputs)
                .Single(issue => issue.Path == "audits[1].check").Message.Contains("Ghost", StringComparison.Ordinal),
            "An unknown name is refused as it always was.");
        Reject(Audit(definition, 1, item => item with { Check = "MaxSpeed - MinSpeed" }), "RULE_EXPRESSION_TYPE", "audits[1].check");
        Reject(Audit(definition, 1, item => item with { Check = " " }), "RULE_EXPRESSION_SYNTAX", "audits[1].check");
        Reject(Audit(definition, 1, item => item with { Check = "MinSpeed <" }), "RULE_EXPRESSION_SYNTAX", "audits[1].check");
        Reject(Audit(definition, 1, item => item with { Elements = ["MinSpeed"] }), "RULES_AUDIT_FORM_INVALID", "audits[1]");
        Reject(Audit(definition, 1, item => item with { Expected = "1" }), "RULES_AUDIT_FORM_INVALID", "audits[1]");
        Reject(Audit(definition, 1, item => item with { Mode = RulesAudit.AllMode }), "RULES_AUDIT_FORM_INVALID", "audits[1]");
        Reject(Audit(definition, 1, item => item with { OnFail = item.OnFail with { Reason = "{Failed} broke." } }),
            "RULES_REASON_UNKNOWN_NAME", "audits[1].onFail.reason");
        Reject(Audit(definition, 1, item => item with { OnFail = item.OnFail with { Reason = "{Torque} broke." } }),
            "RULES_REASON_UNKNOWN_NAME", "audits[1].onFail.reason");

        var listed = RulesDefinition.Parse(Listed);
        Reject(listed with { Audits = [listed.Audits![0] with { Expected = null }] }, "RULES_AUDIT_EXPECTED_INVALID", "audits[0].expected", ModeInputs);
        Reject(listed with { Audits = [listed.Audits![0] with { Elements = null }] }, "RULES_AUDIT_ELEMENTS_INVALID", "audits[0].elements", ModeInputs);

        var state = RulesDefinition.Parse(Formulas.Replace("\"rules\":", "\"state\": [ { \"name\": \"LastFill\", \"kind\": \"number\" } ], \"rules\":", StringComparison.Ordinal));
        var reads = Audit(state, 1, item => item with { Check = "not hasPrevious(LastFill) or Fill - previous(LastFill) < 50" });
        Expect(RulesEngine.Validate(reads, Inputs).Count == 0, "A formula check may read previous run state.");
        var jump = RulesEngine.Run(reads, Values(80m, 2m, 8m, load: 20000m), new Dictionary<string, RuleValue>(),
            new RulesRunContext(Today, new Dictionary<string, string> { ["LastFill"] = "10" }));
        Expect(jump.RuleId == "Speeds", "A check against the previous run fails when the jump is too large.");
    }

    private static void Shape()
    {
        var json = RulesDefinition.Parse(Formulas).ToJson();
        var audits = JsonNode.Parse(json)!["audits"]!.AsArray();
        var formula = audits[1]!.AsObject();
        Expect(formula.Select(pair => pair.Key).SequenceEqual(["id", "onFail", "check"]) && (string?)formula["check"] == "MinSpeed < MaxSpeed",
            "A formula check writes its name, what happens when it fails and its formula, nothing else: " + json);
        var again = RulesDefinition.Parse(json);
        Expect(again.Audits!.All(audit => audit.IsFormula) && JsonNode.DeepEquals(JsonNode.Parse(again.ToJson()), JsonNode.Parse(json)),
            "A formula check survives a round trip.");

        var listedJson = RulesDefinition.Parse(Listed).ToJson();
        var listed = JsonNode.Parse(listedJson)!["audits"]![0]!.AsObject();
        Expect(listed.Select(pair => pair.Key).SequenceEqual(["id", "elements", "expected", "onFail"]) && !RulesDefinition.Parse(Listed).Audits![0].IsFormula,
            "A check that lists inputs is written as it always was: " + listedJson);

        var catalogue = RulesDiagnostics.Analyze(Formulas, Inputs).Catalogue;
        Expect(catalogue.Audits!.Select(audit => audit.Check).SequenceEqual(
                ["Fill >= 0 and Fill <= MaxFill", "MinSpeed < MaxSpeed", "not hasValue(Torque) or Torque < 90", "Load < 30000"]),
            "The editor's catalogue carries each formula.");
        var diagnostic = RulesDiagnostics.Analyze(Formulas.Replace("\"MinSpeed < MaxSpeed\"", "\"Room > 0\"", StringComparison.Ordinal), Inputs)
            .Diagnostics.Single();
        Expect(diagnostic is { Path: "audits[1].check", Start: 0, End: 4 }, "A refused formula points at the name it could not read.");
    }

    private static async Task PackageAsync()
    {
        var manifest = Manifest(GuidedContractDraft.UnsetEntryPoint, "1.1.0");
        var built = await RulesPackageBuilder.BuildAsync(manifest, RulesDefinition.Parse(Formulas));
        Expect(built.Package.Manifest is { EntryPoint: RulesDefinition.EntryPoint, MinimumSdkVersion: "1.3.0" },
            "A module with a formula check needs SDK 1.3.");
        Expect(RulesDefinition.Parse(Listed).MinimumSdkVersion == "1.1.0", "A module whose checks list inputs is packaged as before.");
        try
        {
            LogicModulePackageCompatibility.ValidateHost(built.Package.Manifest, LogicRuntimeKind.DotNet, "1.2.0");
            throw new InvalidOperationException("A host older than SDK 1.3 must refuse a module with formula checks.");
        }
        catch (WellSiteAutoPilotException error) when (error.Code == "MODULE_SDK_INCOMPATIBLE") { }

        await RejectAsync(() => LoadAsync("1.1.0"), "MODULE_DECLARATIVE_CONTRACT_INVALID");
        var module = await LoadAsync("1.3.0");
        var asset = Guid.NewGuid();
        var result = await module.ExecuteAsync(new LogicModuleExecutionContext(Guid.NewGuid(), module.Identity, "corr", Today, "{}",
            [new("well", asset, "{}")],
            [
                new("fill", asset, "Fill", 120m, "%", Today.AddMinutes(-5), "Good", "fixture"),
                new("min", asset, "MinSpeed", 2m, "spm", Today.AddMinutes(-5), "Good", "fixture"),
                new("max", asset, "MaxSpeed", 8m, "spm", Today.AddMinutes(-5), "Good", "fixture"),
                new("load", asset, "Load", 20000m, "lb", Today.AddMinutes(-5), "Good", "fixture")
            ]));
        Expect(result.OutcomeCode == "HOLD", "A hosted run holds when a formula check is not true.");
    }

    private static RulesRunResult Run(RulesDefinition definition, Dictionary<string, RuleValue> values) =>
        RulesEngine.Run(definition, values, new Dictionary<string, RuleValue>(), new RulesRunContext(Today));

    private static RulesDefinition Audit(RulesDefinition definition, int index, Func<RulesAudit, RulesAudit> change) =>
        definition with { Audits = definition.Audits!.Select((item, at) => at == index ? change(item) : item).ToArray() };

    private static LogicModuleManifest Manifest(string entryPoint, string sdk) =>
        new(1, "guided.formula.checks", "1.0.0", "Formula checks", "Test", LogicRuntimeKind.DotNet, ExecutionProfile.ScheduledOneShot, entryPoint, sdk,
            [new("well", 1, 1, null, [])],
            [
                new("fill", "well", "Fill", "Current", "%", 3600, false), new("min", "well", "MinSpeed", "Current", "spm", 3600, false),
                new("max", "well", "MaxSpeed", "Current", "spm", 3600, false), new("torque", "well", "Torque", "Current", "%", 3600, false, Required: false),
                new("load", "well", "Load", "Current", "lb", 3600, false, Required: false)
            ], []);

    private static async Task<DeclarativeRulesModule> LoadAsync(string sdk)
    {
        var manifest = Manifest(RulesDefinition.EntryPoint, sdk) with
        {
            ParameterSchema = JsonSerializer.Deserialize<JsonElement>(DeclarativeRulesModule.ParameterSchemaJson(RulesDefinition.Parse(Formulas)))
        };
        using var bytes = new MemoryStream(RulesModuleChecks.Pack(manifest, Formulas));
        var inspected = await LogicModulePackageReader.ReadAsync(bytes);
        return inspected.RulesModule ?? throw new InvalidOperationException("A rules package must load a rules module.");
    }

    private static Dictionary<string, RuleValue> Values(decimal fill, decimal minimum, decimal maximum, decimal? torque = null, decimal? load = null)
    {
        var values = new Dictionary<string, RuleValue>(StringComparer.Ordinal)
        {
            ["Fill"] = RuleValue.OfNumber(fill), ["MinSpeed"] = RuleValue.OfNumber(minimum), ["MaxSpeed"] = RuleValue.OfNumber(maximum)
        };
        if (torque is { } t) values["Torque"] = RuleValue.OfNumber(t);
        if (load is { } l) values["Load"] = RuleValue.OfNumber(l);
        return values;
    }

    private static void Reject(RulesDefinition definition, string code, string path, IReadOnlyList<RulesInput>? inputs = null)
    {
        var issues = RulesEngine.Validate(definition, inputs ?? Inputs);
        Expect(issues.Any(issue => issue.Code == code && issue.Path == path),
            "Expected " + code + " at " + path + " but got " + string.Join(", ", issues.Select(issue => issue.Code + " at " + issue.Path)));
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
