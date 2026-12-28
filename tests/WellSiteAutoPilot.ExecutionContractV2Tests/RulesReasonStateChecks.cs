using System.Text.Json;
using WellSiteAutoPilot.Application.Logic;
using WellSiteAutoPilot.Application.Logic.Rules;
using WellSiteAutoPilot.Domain.Logic;
using WellSiteAutoPilot.Failures;
using WellSiteAutoPilot.ModuleSdk.Rules;

namespace WellSiteAutoPilot.ExecutionContractV2Tests;

/// <summary>
/// Reasons that write a remembered value (gap 55): {previous(Name)} writes the value a state item had after the last
/// completed run, in a rule's reason, an invariant's reason and a failed audit's reason. Only a declared state item can be
/// named, a state item written as {Name} is pointed at previous, a run that has no previous value fails with the state's own
/// code, and a module that writes one needs SDK 1.5.
/// </summary>
internal static class RulesReasonStateChecks
{
    private const string Remembered = """
        {
          "parameters": [ { "id": "Window", "unit": "spm", "default": 2, "minimum": 0, "maximum": 10, "assignable": true } ],
          "state": [ { "name": "LastPeak", "kind": "number" }, { "name": "LastMode", "kind": "text" } ],
          "audits": [
            { "id": "Jump", "check": "not hasPrevious(LastPeak) or Fill <= previous(LastPeak) + 50",
              "onFail": { "outcomeCode": "HOLD_JUMP", "reason": "{Audit}: fill {Fill} jumped past the last peak of {previous(LastPeak)}." } }
          ],
          "calculations": [],
          "rules": [
            {
              "id": "Retune", "when": "hasPrevious(LastPeak) and Fill > previous(LastPeak)",
              "reason": "Fill {Fill} is above the last peak of {previous(LastPeak)}, set by {Previous(LastMode)}.",
              "outcomeCode": "RETUNE", "title": null, "recommend": null,
              "group": {
                "members": [
                  { "setpoint": "VFDMinSPM", "valueExpression": "MinSpm", "unit": "spm", "currentValue": "MinSpm", "minimum": 0, "maximum": 20, "maximumChange": null },
                  { "setpoint": "VFDMaxSPM", "valueExpression": "Fill / 10", "unit": "spm", "currentValue": "MaxSpm", "minimum": 0, "maximum": 20, "maximumChange": null }
                ],
                "invariants": [
                  { "id": "MinWindow", "expression": "VFDMaxSPM - VFDMinSPM >= Window",
                    "reason": "The window is below {Window}; the last peak was {previous(LastPeak)}.", "outcomeCode": "HOLD_WINDOW" }
                ]
              },
              "set": { "LastPeak": "Fill", "LastMode": "\"Retune\"" }
            },
            { "id": "Track", "when": "true", "reason": "Tracking from {previous(LastPeak)} {{last}}.", "outcomeCode": "TRACK", "title": null,
              "recommend": null, "set": { "LastPeak": "Fill", "LastMode": "\"Track\"" } }
          ]
        }
        """;

    private const string Peak = "{previous(LastPeak)}";

    private static readonly RulesInput[] Inputs = [new("Fill", "%"), new("MinSpm", "spm"), new("MaxSpm", "spm")];
    private static readonly DateTimeOffset Today = new(2026, 12, 22, 9, 0, 0, TimeSpan.Zero);

    public static async Task RunAsync()
    {
        Validation();
        Runs();
        await PackageAsync();
    }

    private static void Validation()
    {
        var definition = RulesDefinition.Parse(Remembered);
        var issues = RulesEngine.Validate(definition, Inputs);
        Expect(issues.Count == 0, "A reason may write a remembered value: " + string.Join(", ", issues.Select(issue => issue.Code + " at " + issue.Path)));

        var bare = Reject(Remembered.Replace("Tracking from " + Peak, "Tracking from {LastPeak}", StringComparison.Ordinal),
            "RULES_REASON_UNKNOWN_NAME", "rules[1].reason");
        Expect(bare.Message.Contains(Peak, StringComparison.Ordinal),
            "A state item written as {Name} must point the author at {previous(Name)}: " + bare.Message);
        Reject(Remembered.Replace("Tracking from " + Peak, "Tracking from {previous(Ghost)}", StringComparison.Ordinal),
            "RULES_REASON_UNKNOWN_NAME", "rules[1].reason");
        // previous reads run state only: an input has no previous value.
        Reject(Remembered.Replace("Tracking from " + Peak, "Tracking from {previous(Fill)}", StringComparison.Ordinal),
            "RULES_REASON_UNKNOWN_NAME", "rules[1].reason");
        Reject(Remembered.Replace("Tracking from " + Peak, "Tracking from {previous( LastPeak)}", StringComparison.Ordinal),
            "RULES_REASON_TEMPLATE_INVALID", "rules[1].reason");
        Reject(Remembered.Replace("the last peak was " + Peak, "the last peak was {previous(Ghost)}", StringComparison.Ordinal),
            "RULES_REASON_UNKNOWN_NAME", "rules[0].group.invariants[0].reason");
        Reject(Remembered.Replace("the last peak of " + Peak + ".\" } }", "the last peak of {previous(Ghost)}.\" } }", StringComparison.Ordinal),
            "RULES_REASON_UNKNOWN_NAME", "audits[0].onFail.reason");

        var placeholders = RuleTemplate.Placeholders("{Fill} {previous(LastPeak)} {PREVIOUS(LastMode)} {{previous(Fill)}}");
        Expect(placeholders.SequenceEqual([new RuleTemplatePlaceholder("Fill", false), new RuleTemplatePlaceholder("LastPeak", true),
                   new RuleTemplatePlaceholder("LastMode", true)]) &&
               placeholders[1].Key == RuleValues.PreviousKey("LastPeak") && placeholders[0].Key == "Fill",
            "A template reads names and remembered values, and braces written twice are text.");
    }

    private static void Runs()
    {
        var definition = RulesDefinition.Parse(Remembered);

        // A first run has no previous value, so the reason that names one cannot be written: the run fails closed with the
        // state's own code and says how to guard it, as previous() in a formula does.
        try
        {
            Run(definition, 30m, null);
            throw new InvalidOperationException("A reason that names a previous value with none stored must fail the run.");
        }
        catch (RuleExpressionException error) when (error.Code == RuleValues.NoPreviousCode)
        {
            Expect(error.Message.Contains("hasPrevious(LastPeak)", StringComparison.Ordinal), "The failure must say how to guard it: " + error.Message);
        }

        var tracked = Run(definition, 30m, new Dictionary<string, string> { ["LastPeak"] = "60.456", ["LastMode"] = "Track" });
        Expect(tracked.OutcomeCode == "TRACK" && tracked.Reason == "Tracking from 60.46 {last}.", "A rule's reason writes the previous value: " + tracked.Reason);
        Expect(tracked.State!["LastPeak"] == "30", "The run still leaves its own state.");

        var retuned = Run(definition, 90m, new Dictionary<string, string> { ["LastPeak"] = "60", ["LastMode"] = "Track" });
        Expect(retuned.OutcomeCode == "RETUNE" && retuned.Group is { Status: "proposed" } &&
               retuned.Reason == "Fill 90 is above the last peak of 60, set by Track.",
            "A group's rule writes previous text and numbers: " + retuned.Reason);

        var held = Run(definition, 50m, new Dictionary<string, string> { ["LastPeak"] = "40", ["LastMode"] = "Retune" });
        Expect(held.OutcomeCode == "HOLD_WINDOW" && held.Group is { Status: "held" } && held.Reason == "The window is below 2; the last peak was 40.",
            "A held group's invariant reason writes the previous value: " + held.Reason);

        var jumped = Run(definition, 70m, new Dictionary<string, string> { ["LastPeak"] = "10", ["LastMode"] = "Track" });
        Expect(jumped.OutcomeCode == "HOLD_JUMP" && jumped.Reason == "Jump: fill 70 jumped past the last peak of 10.",
            "A failed audit's reason writes the previous value: " + jumped.Reason);
    }

    private static async Task PackageAsync()
    {
        var definition = RulesDefinition.Parse(Remembered);
        Expect(definition.WritesPreviousInReasons && definition.MinimumSdkVersion == RulesDefinition.PreviousInReasonsSdkVersion,
            "A definition whose reasons write a remembered value needs SDK " + RulesDefinition.PreviousInReasonsSdkVersion + ".");

        // Each kind of reason alone raises the SDK; with none of them, the module needs what it needed before.
        var plain = Plain(definition);
        Expect(!plain.WritesPreviousInReasons && plain.MinimumSdkVersion == "1.3.0", "A module whose reasons write no remembered value is packaged as before.");
        var ruleOnly = plain with { Rules = plain.Rules.Select((rule, at) => at == 1 ? rule with { Reason = "From " + Peak + "." } : rule).ToArray() };
        var invariantOnly = plain with
        {
            Rules = plain.Rules.Select((rule, at) => at == 0
                ? rule with { Group = rule.Group! with { Invariants = [rule.Group.Invariants![0] with { Reason = "Was " + Peak + "." }] } }
                : rule).ToArray()
        };
        var auditOnly = plain with { Audits = [plain.Audits![0] with { OnFail = plain.Audits![0].OnFail with { Reason = "Was " + Peak + "." } }] };
        foreach (var (name, variant) in new[] { ("rule", ruleOnly), ("invariant", invariantOnly), ("audit", auditOnly) })
            Expect(variant.MinimumSdkVersion == RulesDefinition.PreviousInReasonsSdkVersion, "A remembered value in a " + name + " reason needs SDK 1.5.");

        // The SDK that ships with the app must read what it says definitions need.
        var shipped = typeof(RuleTemplate).Assembly.GetName().Version!;
        Expect(shipped >= Version.Parse(RulesDefinition.PreviousInReasonsSdkVersion),
            $"The module SDK is {shipped}, older than the {RulesDefinition.PreviousInReasonsSdkVersion} that remembered values in reasons need.");

        var built = await RulesPackageBuilder.BuildAsync(Manifest(GuidedContractDraft.UnsetEntryPoint, "1.1.0"), definition);
        Expect(built.Package.Manifest.MinimumSdkVersion == RulesDefinition.PreviousInReasonsSdkVersion, "The package declares the SDK its reasons need.");
        try
        {
            LogicModulePackageCompatibility.ValidateHost(built.Package.Manifest, LogicRuntimeKind.DotNet, "1.4.0");
            throw new InvalidOperationException("A host older than SDK 1.5 must refuse a module whose reasons write remembered values.");
        }
        catch (WellSiteAutoPilotException error) when (error.Code == "MODULE_SDK_INCOMPATIBLE") { }

        try
        {
            await LoadAsync("1.4.0");
            throw new InvalidOperationException("A package that declares SDK 1.4 must not load a definition that needs 1.5.");
        }
        catch (WellSiteAutoPilotException error) when (error.Code == "MODULE_DECLARATIVE_CONTRACT_INVALID") { }
        _ = await LoadAsync(RulesDefinition.PreviousInReasonsSdkVersion);
    }

    // The same module with every remembered value in a reason written as an input instead.
    private static RulesDefinition Plain(RulesDefinition definition)
    {
        static string Strip(string reason) =>
            reason.Replace(Peak, "{Fill}", StringComparison.Ordinal).Replace("{Previous(LastMode)}", "{Fill}", StringComparison.Ordinal);
        return definition with
        {
            Audits = definition.Audits!.Select(audit => audit with { OnFail = audit.OnFail with { Reason = Strip(audit.OnFail.Reason!) } }).ToArray(),
            Rules = definition.Rules.Select(rule => rule with
            {
                Reason = Strip(rule.Reason),
                Group = rule.Group is { } group
                    ? group with { Invariants = group.Invariants!.Select(item => item with { Reason = Strip(item.Reason) }).ToArray() }
                    : null
            }).ToArray()
        };
    }

    private static RulesRunResult Run(RulesDefinition definition, decimal fill, IReadOnlyDictionary<string, string>? previous) =>
        RulesEngine.Run(definition,
            new Dictionary<string, RuleValue>(StringComparer.Ordinal)
            {
                ["Fill"] = RuleValue.OfNumber(fill), ["MinSpm"] = RuleValue.OfNumber(4m), ["MaxSpm"] = RuleValue.OfNumber(8m)
            },
            new Dictionary<string, RuleValue>(), new RulesRunContext(Today, previous));

    private static LogicModuleManifest Manifest(string entryPoint, string sdk) =>
        new(1, "guided.remembered.reasons", "1.0.0", "Remembered reasons", "Test", LogicRuntimeKind.DotNet, ExecutionProfile.ScheduledOneShot,
            entryPoint, sdk,
            [new("well", 1, 1, null, [])],
            [
                new("fill", "well", "Fill", "Current", "%", 3600, false), new("min", "well", "MinSpm", "Current", "spm", 3600, false),
                new("max", "well", "MaxSpm", "Current", "spm", 3600, false)
            ], []);

    private static async Task<DeclarativeRulesModule> LoadAsync(string sdk)
    {
        var manifest = Manifest(RulesDefinition.EntryPoint, sdk) with
        {
            ParameterSchema = JsonSerializer.Deserialize<JsonElement>(DeclarativeRulesModule.ParameterSchemaJson(RulesDefinition.Parse(Remembered)))
        };
        using var bytes = new MemoryStream(RulesModuleChecks.Pack(manifest, Remembered));
        var inspected = await LogicModulePackageReader.ReadAsync(bytes);
        return inspected.RulesModule ?? throw new InvalidOperationException("A rules package must load a rules module.");
    }

    private static RulesIssue Reject(string json, string code, string path)
    {
        var issues = RulesEngine.Validate(RulesDefinition.Parse(json), Inputs);
        return issues.FirstOrDefault(issue => issue.Code == code && issue.Path == path) ?? throw new InvalidOperationException(
            "Expected " + code + " at " + path + " but got " + string.Join(", ", issues.Select(issue => issue.Code + " at " + issue.Path)));
    }

    private static void Expect(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
