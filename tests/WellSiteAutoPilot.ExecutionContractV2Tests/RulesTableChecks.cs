using System.Text.Json.Nodes;
using WellSiteAutoPilot.Application.Logic;
using WellSiteAutoPilot.Application.Logic.Rules;
using WellSiteAutoPilot.Domain.Logic;
using WellSiteAutoPilot.Failures;
using WellSiteAutoPilot.ModuleSdk.Rules;

namespace WellSiteAutoPilot.ExecutionContractV2Tests;

/// <summary>
/// Lookup tables (ADR-015): engineering data a module holds, such as a pumping unit's speed table, read with
/// lookup(Table, Column, key) and inTable(Table, key). A table is checked as strictly as any other step, read the same way by
/// every match, fails a run closed on a key it has no row for, warns on units like the other functions, and needs module SDK
/// 1.6, so an older worker refuses the package instead of misreading it.
/// </summary>
internal static class RulesTableChecks
{
    private const string Tabled = """
        {
          "parameters": [
            { "id": "UnitModel", "unit": null, "default": null, "minimum": null, "maximum": null, "assignable": true, "kind": "enum",
              "values": [ "RF-900", "RF-1100", "RF-1150" ], "defaultValue": "RF-1100" }
          ],
          "calculations": [
            { "id": "Corner", "expression": "lookup(UnitSpeeds, CornerSpeed, Spm)", "unit": "rpm" },
            { "id": "Step", "expression": "lookup(FillSteps, Step, Fill)", "unit": "spm" },
            { "id": "Cap", "expression": "if(inTable(Models, UnitModel), lookup(Models, MaxSpm, UnitModel), 0)", "unit": "spm" }
          ],
          "rules": [
            { "id": "Raise", "when": "Step > 0 and Cap > Spm", "reason": "Corner {Corner}.", "outcomeCode": "RAISE", "title": null, "recommend": null },
            { "id": "Hold", "when": "true", "reason": "Hold.", "outcomeCode": "HOLD", "title": null, "recommend": null }
          ],
          "tables": [
            { "id": "UnitSpeeds", "keyColumn": { "id": "Speed", "unit": "spm" },
              "columns": [ { "id": "MaxSpeed", "unit": "spm" }, { "id": "CornerSpeed", "unit": "rpm" } ], "match": "interpolate",
              "rows": [ { "key": 2, "values": [ 4.5, 600 ] }, { "key": 4, "values": [ 6.1, 900 ] }, { "key": 7, "values": [ 8, 1000 ] } ],
              "note": "Made-up numbers for the checks." },
            { "id": "FillSteps", "keyColumn": { "id": "Fill", "unit": "%" }, "columns": [ { "id": "Step", "unit": "spm" } ], "match": "below",
              "rows": [ { "key": 0, "values": [ -1 ] }, { "key": 50, "values": [ 0 ] }, { "key": 80, "values": [ 0.5 ] } ] },
            { "id": "Models", "keyColumn": { "id": "Model", "kind": "text" }, "columns": [ { "id": "MaxSpm", "unit": "spm" } ],
              "rows": [ { "keyText": "RF-900", "values": [ 4.5 ] }, { "keyText": "RF-1100", "values": [ 6.5 ] } ] }
          ]
        }
        """;

    private static readonly RulesInput[] Inputs = [new("Fill", "%"), new("Spm", "spm")];
    private static readonly DateTimeOffset Today = new(2026, 12, 22, 12, 0, 0, TimeSpan.Zero);

    public static async Task RunAsync()
    {
        Read();
        Runs();
        Validation();
        Formulas();
        Units();
        await PackageAsync();
        Console.WriteLine("Rules table checks passed.");
    }

    private static void Read()
    {
        var definition = RulesDefinition.Parse(Tabled);
        Expect(RulesEngine.Validate(definition, Inputs).Count == 0,
            "A module with tables is valid: " + string.Join("; ", RulesEngine.Validate(definition, Inputs).Select(issue => issue.Path + " " + issue.Code)));
        var json = definition.ToJson();
        Expect(JsonNode.DeepEquals(JsonNode.Parse(RulesDefinition.Parse(json).ToJson()), JsonNode.Parse(json)), "Tables survive a round trip.");
        var models = JsonNode.Parse(json)!["tables"]![2]!.AsObject();
        Expect(!models.ContainsKey("match") && !models["rows"]![0]!.AsObject().ContainsKey("key"),
            "A table that matches exactly writes no match, and a text row writes no number key: " + models.ToJsonString());
        Expect(definition.MinimumSdkVersion == RulesDefinition.TablesSdkVersion && (definition with { Tables = null }).MinimumSdkVersion == "1.1.0",
            "Tables need module SDK 1.6; without them the module needs what it needed before.");
        var plain = definition.WithoutNotes();
        Expect(plain.Tables![0].Note is null && plain.Tables[0].Rows.Count == 3 && plain.Tables[0].Rows[1].Values[1] == 900m,
            "The run's copy of the logic keeps every row and leaves the note out.");
        Expect(RuleExpressionParser.References(RuleExpressionParser.Parse("lookup(UnitSpeeds, CornerSpeed, Spm + Gain)"))
                .SequenceEqual(["UnitSpeeds", "Spm", "Gain"]),
            "A formula reads the table and the key, never the column as a value.");
    }

    private static void Runs()
    {
        var definition = RulesDefinition.Parse(Tabled);
        RulesRunResult Run(decimal fill, decimal spm, string model = "RF-1100") =>
            RulesEngine.Run(definition, new Dictionary<string, RuleValue>(StringComparer.Ordinal)
            {
                ["Fill"] = RuleValue.OfNumber(fill),
                ["Spm"] = RuleValue.OfNumber(spm)
            }, new Dictionary<string, RuleValue>(StringComparer.Ordinal) { ["UnitModel"] = RuleValue.OfText(model) }, new RulesRunContext(Today));

        var between = Run(90m, 3m);
        Expect(between.Calculations["Corner"] == 750m && between.Calculations["Step"] == 0.5m && between.Calculations["Cap"] == 6.5m &&
               between.OutcomeCode == "RAISE" && between.Reason == "Corner 750.",
            "Interpolate draws the line between rows, below takes the row at or below, and a text key finds its row.");
        var onRow = Run(50m, 4.0m);
        Expect(onRow.Calculations["Corner"] == 900m && onRow.Calculations["Corner"].Scale == 0 && onRow.Calculations["Step"] == 0m,
            "On a row interpolate gives the row's own value, and below gives the row at the key.");
        Expect(Run(90m, 5m).Calculations["Corner"] == 900m + 100m / 3m, "A value between rows is worked out in decimal arithmetic.");
        Expect(Run(90m, 3m, "RF-1150").Calculations["Cap"] == 0m, "inTable guards a key with no row.");

        Fails(() => Run(90m, 7.5m), "above the last row of an interpolated table");
        Fails(() => Run(-5m, 3m), "below the first row of a step table");
        Fails(() => RulesEngine.Run(definition with
            {
                Calculations = [new RulesCalculation("Max", "lookup(Models, MaxSpm, UnitModel)", "spm")],
                Rules = [definition.Rules[1]]
            }, new Dictionary<string, RuleValue> { ["Fill"] = RuleValue.OfNumber(1m), ["Spm"] = RuleValue.OfNumber(3m) },
            new Dictionary<string, RuleValue> { ["UnitModel"] = RuleValue.OfText("RF-1150") }, new RulesRunContext(Today)),
            "a text key the table does not hold");
    }

    private static void Fails(Func<RulesRunResult> run, string what)
    {
        try
        {
            run();
        }
        catch (RuleExpressionException ex) when (ex.Code == RuleTables.NoRowCode)
        {
            Expect(ex.Message.Contains("inTable", StringComparison.Ordinal), "The failure says how to guard the read: " + ex.Message);
            return;
        }
        throw new InvalidOperationException("A key " + what + " must fail the run with " + RuleTables.NoRowCode + ".");
    }

    private static void Validation()
    {
        var definition = RulesDefinition.Parse(Tabled);
        var all = definition.Tables!;
        var speeds = all[0];
        var steps = all[1];
        var models = all[2];
        RulesDefinition With(params RulesTable[] tables) => definition with { Tables = [.. tables, steps, models] };

        Reject(With(speeds, speeds), "RULES_ID_INVALID", "tables[1].id");
        Reject(With(speeds with { Id = "UnitModel" }), "RULES_ID_INVALID", "tables[0].id");
        Reject(With(speeds with { Id = "Fill" }), "RULES_ID_INVALID", "tables[0].id");
        Reject(With(speeds with { Id = "lookup" }), "RULES_ID_INVALID", "tables[0].id");
        Reject(With(speeds with { KeyColumn = speeds.KeyColumn with { Id = "1st" } }), "RULES_TABLE_COLUMN_INVALID", "tables[0].keyColumn.id");
        Reject(With(speeds with { KeyColumn = speeds.KeyColumn with { Kind = "bool" } }), "RULES_TABLE_KEY_KIND_INVALID", "tables[0].keyColumn.kind");
        Reject(With(speeds with { Columns = [] }), "RULES_TABLE_COLUMNS", "tables[0].columns");
        Reject(With(speeds with { Columns = [speeds.Columns[0], speeds.Columns[0]] }), "RULES_TABLE_COLUMN_INVALID", "tables[0].columns[1].id");
        Reject(With(speeds with { Columns = [new RulesTableColumn("Speed"), speeds.Columns[1]] }), "RULES_TABLE_COLUMN_INVALID", "tables[0].columns[0].id");
        Reject(With(speeds with { Columns = [speeds.Columns[0], speeds.Columns[1] with { Kind = "text" }] }), "RULES_TABLE_COLUMN_INVALID",
            "tables[0].columns[1].kind");
        Reject(With(speeds with { Match = "nearest" }), "RULES_TABLE_MATCH_INVALID", "tables[0].match");
        Reject(definition with { Tables = [speeds, steps, models with { Match = "below" }] }, "RULES_TABLE_MATCH_INVALID", "tables[2].match");
        Reject(With(speeds with { Rows = [] }), "RULES_TABLE_ROWS", "tables[0].rows");
        Reject(With(speeds with { Rows = [speeds.Rows[0] with { Values = [1m] }] }), "RULES_TABLE_ROW_VALUES", "tables[0].rows[0].values");
        Reject(With(speeds with { Rows = [speeds.Rows[0] with { Key = null, KeyText = "2" }] }), "RULES_TABLE_ROW_KEY", "tables[0].rows[0]");
        Reject(With(speeds with { Rows = [speeds.Rows[1], speeds.Rows[0]] }), "RULES_TABLE_KEYS_ORDER", "tables[0].rows[1].key");
        Reject(With(speeds with { Rows = [speeds.Rows[0], speeds.Rows[0]] }), "RULES_TABLE_KEYS_ORDER", "tables[0].rows[1].key");
        Reject(definition with { Tables = [speeds, steps, models with { Rows = [models.Rows[0], models.Rows[0]] }] },
            "RULES_TABLE_KEYS_ORDER", "tables[2].rows[1].keyText");
        Reject(definition with { Tables = [speeds, steps, models with { Rows = [models.Rows[0] with { KeyText = " " }] }] },
            "RULES_TABLE_ROW_KEY", "tables[2].rows[0]");
        Reject(definition with { Tables = [.. Enumerable.Range(0, RulesDefinition.MaximumTables + 1).Select(i => speeds with { Id = "T" + i })] },
            "RULES_TOO_MANY_ITEMS", "tables");
        Reject(With(speeds with { Note = " " }), "RULES_NOTE_INVALID", "tables[0].note");
        var rows = Enumerable.Range(0, RulesTable.MaximumRows + 1).Select(i => new RulesTableRow([1m, 2m], i)).ToArray();
        Reject(With(speeds with { Rows = rows }), "RULES_TABLE_ROWS", "tables[0].rows");
        Expect(RulesEngine.Validate(With(speeds with { Rows = rows[..RulesTable.MaximumRows] }), Inputs).Count == 0,
            "A table may have the most rows allowed.");
    }

    private static void Formulas()
    {
        var definition = RulesDefinition.Parse(Tabled);
        void Formula(string expression, string code)
        {
            var changed = definition with { Calculations = [.. definition.Calculations, new RulesCalculation("Extra", expression, null)] };
            var issue = RulesEngine.Validate(changed, Inputs).FirstOrDefault(item => item.Path == $"calculations[{definition.Calculations.Count}].expression");
            Expect(issue?.Code == code, $"'{expression}' is refused with {code}, not {issue?.Code}: {issue?.Message}");
        }

        Formula("lookup(Nowhere, MaxSpeed, Spm)", "RULE_EXPRESSION_UNKNOWN_TABLE");
        Formula("lookup(Spm, MaxSpeed, Spm)", "RULE_EXPRESSION_UNKNOWN_TABLE");
        Formula("lookup(UnitSpeeds, Torque, Spm)", "RULE_EXPRESSION_UNKNOWN_COLUMN");
        Formula("lookup(UnitSpeeds, Spm + 1, Spm)", "RULE_EXPRESSION_UNKNOWN_COLUMN");
        Formula("lookup(UnitSpeeds, MaxSpeed, UnitModel)", "RULE_EXPRESSION_TYPE");
        Formula("lookup(Models, MaxSpm, Spm)", "RULE_EXPRESSION_TYPE");
        Formula("inTable(UnitSpeeds)", "RULE_EXPRESSION_ARGUMENTS");
        Formula("UnitSpeeds + 1", "RULE_EXPRESSION_TABLE_VALUE");
        Formula("lookup(UnitSpeeds, MaxSpeed, Spm) > 1", "RULE_EXPRESSION_TYPE");
        Expect(RulesEngine.Validate(definition with
        {
            Calculations = [.. definition.Calculations, new RulesCalculation("Ok", "inTable(UnitSpeeds, Spm) and Corner > 0", null, RulesCalculation.BoolKind)]
        }, Inputs).Count == 0, "inTable is a yes or no a condition can read.");

        // Constraints run over the settings alone, before anything else, so they read no table.
        var constrained = RulesEngine.Validate(definition with { Constraints = ["inTable(Models, UnitModel)"] }, Inputs);
        Expect(constrained.Any(issue => issue is { Code: "RULE_EXPRESSION_UNKNOWN_TABLE", Path: "constraints[0]" }), "A constraint reads no table.");
        var audited = definition with
        {
            Audits = [new RulesAudit("InRange", new RulesAuditFailure("HOLD_RANGE"), Check: "inTable(UnitSpeeds, Spm)")]
        };
        Expect(RulesEngine.Validate(audited, Inputs).Count == 0, "A check may read a table.");
    }

    private static void Units()
    {
        var definition = RulesDefinition.Parse(Tabled);
        Expect(RulesUnits.Warnings(definition, Inputs).Count == 0, "A module that reads its tables in their units has no warning.");
        var mixed = definition with
        {
            Calculations =
            [
                new RulesCalculation("Corner", "lookup(UnitSpeeds, CornerSpeed, Fill)", "rpm"),
                new RulesCalculation("Wrong", "lookup(UnitSpeeds, MaxSpeed, Spm)", "rpm"),
                new RulesCalculation("Known", "inTable(UnitSpeeds, Fill)", null, RulesCalculation.BoolKind)
            ],
            Rules = [definition.Rules[1]]
        };
        var warnings = RulesUnits.Warnings(mixed, Inputs);
        Expect(warnings.Any(issue => issue is { Code: RulesUnits.MismatchCode, Path: "calculations[0].expression" } && issue.Message.Contains("% with spm", StringComparison.Ordinal)),
            "A key in another unit than the key column is a warning.");
        Expect(warnings.Any(issue => issue is { Code: RulesUnits.DeclaredCode, Path: "calculations[1].expression" } && issue.Message.Contains("in spm", StringComparison.Ordinal)),
            "lookup works out in its column's unit.");
        Expect(warnings.Any(issue => issue is { Code: RulesUnits.MismatchCode, Path: "calculations[2].expression" }), "inTable's key is checked too.");
        Expect(RulesEngine.Validate(mixed, Inputs).Count == 0, "A unit warning never refuses the module.");
    }

    private static async Task PackageAsync()
    {
        var manifest = new LogicModuleManifest(1, "guided.tables", "1.0.0", "Tables", "Test", LogicRuntimeKind.DotNet,
            ExecutionProfile.ScheduledOneShot, GuidedContractDraft.UnsetEntryPoint, "1.1.0",
            [new("well", 1, 1, null, [])],
            [new("fill", "well", "Fill", "Current", "%", 3600, false), new("spm", "well", "Spm", "Current", "spm", 3600, false)], []);
        var built = await RulesPackageBuilder.BuildAsync(manifest, RulesDefinition.Parse(Tabled));
        Expect(built.Package.Manifest.MinimumSdkVersion == RulesDefinition.TablesSdkVersion, "A package with tables needs module SDK 1.6.");
        var packaged = built.Package.RulesModule?.Definition ?? throw new InvalidOperationException("A rules package must load a rules module.");
        Expect(packaged.Tables is { Count: 3 } tables && tables[0].Note is null && tables[0].Rows.Count == 3, "The package carries the tables without their notes.");
        LogicModulePackageCompatibility.ValidateHost(built.Package.Manifest, LogicRuntimeKind.DotNet, RulesDefinition.TablesSdkVersion);
        try
        {
            LogicModulePackageCompatibility.ValidateHost(built.Package.Manifest, LogicRuntimeKind.DotNet, RulesDefinition.PreviousInReasonsSdkVersion);
            throw new InvalidOperationException("A worker on module SDK 1.5 must refuse a package with tables.");
        }
        catch (WellSiteAutoPilotException ex) when (ex.Code == "MODULE_SDK_INCOMPATIBLE")
        {
        }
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
