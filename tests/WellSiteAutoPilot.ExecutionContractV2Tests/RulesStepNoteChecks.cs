using System.Text.Json.Nodes;
using WellSiteAutoPilot.Application.Logic;
using WellSiteAutoPilot.Application.Logic.Rules;
using WellSiteAutoPilot.Domain.Logic;
using WellSiteAutoPilot.ModuleSdk.Rules;

namespace WellSiteAutoPilot.ExecutionContractV2Tests;

/// <summary>
/// Notes on the steps of a module: plain text on a setting, calculation, rule, audit, state item, decision or input that
/// says why it is there. They are checked, kept through a round trip and shown in the editor's catalogue, but a run never
/// reads them: the same logic decides the same way with or without them, and the package a module runs from leaves them
/// out, so a note never makes a module need a newer worker.
/// </summary>
internal static class RulesStepNoteChecks
{
    private const string Noted = """
        {
          "parameters": [ { "id": "MaxFill", "unit": "%", "default": 90, "minimum": 0, "maximum": 100, "assignable": true, "note": "Above this the pump is over-filled." } ],
          "calculations": [ { "id": "Room", "expression": "MaxFill - Fill", "unit": "%", "note": "How far the fill is from the limit." } ],
          "audits": [ { "id": "Range", "onFail": { "outcomeCode": "HOLD" }, "check": "Fill >= 0", "note": "A negative fill is a bad reading." } ],
          "state": [ { "name": "LastFill", "kind": "number", "note": "The fill of the run before." } ],
          "rules": [
            { "id": "Full", "when": "Room < 0", "reason": "Fill {Fill} is over {MaxFill}.", "outcomeCode": "OVER", "title": null, "recommend": null,
              "set": { "LastFill": "Fill" }, "note": "Report only; an operator decides what to change." },
            { "id": "Ok", "when": "true", "reason": "Room {Room}.", "outcomeCode": "OK", "title": null, "recommend": null }
          ],
          "inputNotes": { "Fill": "Pump fillage from the controller card." }
        }
        """;

    private static readonly RulesInput[] Inputs = [new("Fill", "%")];
    private static readonly DateTimeOffset Today = new(2026, 12, 18, 12, 0, 0, TimeSpan.Zero);

    public static async Task RunAsync()
    {
        Kept();
        NotRead();
        Validation();
        await PackageAsync();
        Console.WriteLine("Rules step note checks passed.");
    }

    private static void Kept()
    {
        var definition = RulesDefinition.Parse(Noted);
        Expect(RulesEngine.Validate(definition, Inputs).Count == 0, "Notes on every kind of step are valid.");
        Expect(definition.Parameters[0].Note == "Above this the pump is over-filled." && definition.Calculations[0].Note is not null &&
               definition.Audits![0].Note is not null && definition.State![0].Note is not null && definition.Rules[0].Note is not null &&
               definition.Rules[1].Note is null && definition.InputNotes!["Fill"] == "Pump fillage from the controller card.",
            "Each note is read onto its step.");
        var json = definition.ToJson();
        Expect(JsonNode.DeepEquals(JsonNode.Parse(RulesDefinition.Parse(json).ToJson()), JsonNode.Parse(json)), "Notes survive a round trip.");
        var rule = JsonNode.Parse(json)!["rules"]![1]!.AsObject();
        Expect(!rule.ContainsKey("note") && !JsonNode.Parse(RulesDefinition.Empty.ToJson())!.AsObject().ContainsKey("inputNotes"),
            "A step without a note writes none: " + json);
        // The formula check needs SDK 1.3 on its own; with or without it, the notes add nothing to what the module needs.
        Expect(definition.MinimumSdkVersion == "1.3.0" && (definition with { Audits = null }).MinimumSdkVersion == "1.1.0",
            "A note does not need a newer module SDK.");

        var decisions = RulesDefinition.Parse(Noted.Replace("\"inputNotes\"",
            "\"decisions\": [ { \"id\": \"Watch\", \"note\": \"Watches the fill.\" } ], \"inputNotes\"", StringComparison.Ordinal)
            .Replace("\"recommend\": null", "\"recommend\": null, \"decision\": \"Watch\"", StringComparison.Ordinal));
        Expect(RulesEngine.Validate(decisions, Inputs).Count == 0 && decisions.Decisions![0].Note == "Watches the fill.", "A decision may carry a note.");

        var catalogue = RulesDiagnostics.Analyze(Noted, Inputs).Catalogue;
        Expect(catalogue.Parameters[0].Note is not null && catalogue.Calculations[0].Note is not null && catalogue.State![0].Note is not null,
            "The editor's catalogue carries the notes.");
    }

    private static void NotRead()
    {
        var noted = RulesDefinition.Parse(Noted);
        var plain = noted.WithoutNotes();
        Expect(plain.Parameters.All(item => item.Note is null) && plain.Calculations.All(item => item.Note is null) &&
               plain.Rules.All(item => item.Note is null) && plain.Audits!.All(item => item.Note is null) &&
               plain.State!.All(item => item.Note is null) && plain.InputNotes is null,
            "The run's copy of the logic has no notes.");
        Expect(plain is { Parameters.Count: 1, Calculations.Count: 1, Rules.Count: 2 } && plain.Audits![0].Check == "Fill >= 0",
            "Leaving the notes out keeps every step.");
        foreach (var fill in new[] { 50m, 95m, -1m })
        {
            var values = new Dictionary<string, RuleValue>(StringComparer.Ordinal) { ["Fill"] = RuleValue.OfNumber(fill) };
            var context = new RulesRunContext(Today);
            var withNotes = RulesEngine.Run(noted, values, new Dictionary<string, RuleValue>(), context);
            var without = RulesEngine.Run(plain, values, new Dictionary<string, RuleValue>(), context);
            Expect(withNotes.OutcomeCode == without.OutcomeCode && withNotes.Reason == without.Reason && withNotes.RuleId == without.RuleId &&
                   withNotes.Trace.Count == without.Trace.Count,
                $"A run decides the same with or without notes at fill {fill}: {withNotes.OutcomeCode} and {without.OutcomeCode}.");
        }
    }

    private static void Validation()
    {
        var definition = RulesDefinition.Parse(Noted);
        var tooLong = new string('a', RulesSyntax.MaximumNoteLength + 1);
        Reject(definition with { Parameters = [definition.Parameters[0] with { Note = " " }] }, "RULES_NOTE_INVALID", "parameters[0].note");
        Reject(definition with { Calculations = [definition.Calculations[0] with { Note = tooLong }] }, "RULES_NOTE_INVALID", "calculations[0].note");
        Reject(definition with { Rules = [definition.Rules[0] with { Note = "" }, definition.Rules[1]] }, "RULES_NOTE_INVALID", "rules[0].note");
        Reject(definition with { Audits = [definition.Audits![0] with { Note = tooLong }] }, "RULES_NOTE_INVALID", "audits[0].note");
        Reject(definition with { State = [definition.State![0] with { Note = "\t" }] }, "RULES_NOTE_INVALID", "state[0].note");
        Reject(definition with { InputNotes = new Dictionary<string, string> { ["Fill"] = tooLong } }, "RULES_NOTE_INVALID", "inputNotes.Fill");
        var stale = RulesEngine.Validate(definition with { InputNotes = new Dictionary<string, string> { ["Torque"] = "Gone." } }, Inputs)
            .SingleOrDefault(issue => issue.Path == "inputNotes.Torque");
        Expect(stale is { Code: "RULES_NOTE_INPUT_UNKNOWN" } && stale.Message.Contains("Torque", StringComparison.Ordinal),
            "A note for an input the module does not have is refused by name: " + stale?.Message);
        var longest = new string('a', RulesSyntax.MaximumNoteLength);
        Expect(RulesEngine.Validate(definition with { Parameters = [definition.Parameters[0] with { Note = longest }] }, Inputs).Count == 0,
            "A note of the longest length is fine.");
    }

    private static async Task PackageAsync()
    {
        var manifest = new LogicModuleManifest(1, "guided.step.notes", "1.0.0", "Step notes", "Test", LogicRuntimeKind.DotNet,
            ExecutionProfile.ScheduledOneShot, GuidedContractDraft.UnsetEntryPoint, "1.1.0",
            [new("well", 1, 1, null, [])], [new("fill", "well", "Fill", "Current", "%", 3600, false)], []);
        // Without the formula check, which needs SDK 1.3 by itself, the module asks for the oldest SDK that runs rules.
        var built = await RulesPackageBuilder.BuildAsync(manifest, RulesDefinition.Parse(Noted) with { Audits = null });
        Expect(built.Package.Manifest is { EntryPoint: RulesDefinition.EntryPoint, MinimumSdkVersion: "1.1.0" },
            "A module with notes is packaged for the same workers as one without.");
        var packaged = built.Package.RulesModule?.Definition ?? throw new InvalidOperationException("A rules package must load a rules module.");
        Expect(packaged.Parameters[0].Note is null && packaged.Rules[0].Note is null && packaged.InputNotes is null &&
               packaged.Rules.Count == 2 && packaged.Calculations[0].Note is null && packaged.State![0].Note is null,
            "The package carries the logic without its notes.");
        LogicModulePackageCompatibility.ValidateHost(built.Package.Manifest, LogicRuntimeKind.DotNet, "1.1.0");
    }

    private static void Reject(RulesDefinition definition, string code, string path)
    {
        var issues = RulesEngine.Validate(definition, Inputs);
        Expect(issues.Any(issue => issue.Code == code && issue.Path == path),
            "Expected " + code + " at " + path + " but got " + string.Join(", ", issues.Select(issue => issue.Code + " at " + issue.Path)));
    }

    private static void Expect(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
