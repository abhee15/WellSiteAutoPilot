using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Schema;
using System.Text.Json.Serialization.Metadata;

namespace WellSiteAutoPilot.Application.Logic.Rules;

/// <summary>
/// The published contract of a rules module, worked out from the code that reads and checks it so it can't drift:
/// <list type="bullet">
/// <item>the definition schema, a JSON Schema (2020-12) of <see cref="RulesDefinition"/> exactly as the server reads and
/// writes it, with the names, codes, kinds and limits <see cref="RulesEngine"/> checks;</item>
/// <item>the language, the functions, operators, keywords, patterns and limits an expression and an editor work with.</item>
/// </list>
/// Both are checked in under <see cref="Folder"/>. The web app generates its rules types and constants from them, and a
/// module project file or offline tool can point at the schema by its <see cref="SchemaId"/>. CI rebuilds both and fails
/// when a checked-in copy differs, so a change to the records, the engine's limits or the function list shows up as a
/// diff to commit rather than as a silent difference between server and editor.
/// </summary>
public static class RulesContract
{
    /// <summary>Where the contract files live, relative to the repository root.</summary>
    public const string Folder = "modules/authoring/schemas";
    public const string SchemaFile = "rules-definition.v1.schema.json";
    public const string LanguageFile = "rules-language.v1.json";
    public const string SchemaId = "urn:wellsiteautopilot:rules-definition:v1";
    public const string RegenerateCommand =
        "dotnet run --project tools/WellSiteAutoPilot.Cli -- rules contract write, then npm run generate-rules-contract in src/web";

    private const string Generated = "Generated from the C# rules records and engine by RulesContract. Do not edit; run: " + RegenerateCommand + ".";

    // The records a definition is built from, each published once under $defs and referenced wherever it appears.
    private static readonly Type[] Records =
    [
        typeof(RulesParameter), typeof(RulesCalculation), typeof(RulesRecommendation), typeof(RulesRule),
        typeof(RulesInvariant), typeof(RulesActionGroup), typeof(RulesAlarm), typeof(RulesStateItem),
        typeof(RulesAuditFailure), typeof(RulesAudit), typeof(RulesDecision), typeof(RulesTable), typeof(RulesTableColumn),
        typeof(RulesTableRow)
    ];

    private static readonly JsonSerializerOptions Output = new()
    {
        WriteIndented = true,
        NewLine = "\n",
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    /// <summary>
    /// Every contract file, by name, as it should be on disk: the definition schema, the language, and the schema of a
    /// module project's wsa-project.json (<see cref="Projects.ModuleProjectFormat"/>), which points offline tools at the same folder.
    /// </summary>
    public static IReadOnlyDictionary<string, string> Files() => new SortedDictionary<string, string>(StringComparer.Ordinal)
    {
        [SchemaFile] = Write(DefinitionSchema()),
        [LanguageFile] = Write(Language()),
        [Projects.ModuleProjectFormat.SchemaFile] = Write(Projects.ModuleProjectFormat.Schema())
    };

    public static JsonObject DefinitionSchema()
    {
        var defs = new SortedDictionary<string, JsonNode>(StringComparer.Ordinal);
        var exporter = new JsonSchemaExporterOptions
        {
            TreatNullObliviousAsNonNullable = true,
            TransformSchemaNode = (context, node) => Transform(context, node, defs)
        };
        // A copy of the options the server reads and writes with, so the schema describes exactly that wire shape.
        var options = new JsonSerializerOptions(RulesDefinition.SerializerOptions) { TypeInfoResolver = new DefaultJsonTypeInfoResolver() };
        var root = (JsonObject)options.GetJsonSchemaAsNode(typeof(RulesDefinition), exporter);
        var schema = new JsonObject
        {
            ["$schema"] = "https://json-schema.org/draft/2020-12/schema",
            ["$id"] = SchemaId,
            ["$comment"] = Generated,
            ["title"] = "Rules definition",
            ["description"] = "The settings, calculations, rules, audits and run state of a rules logic module (entry point " +
                              RulesDefinition.EntryPoint + ", or " + RulesDefinition.DecisionsEntryPoint +
                              " when it declares decisions). The engine checks expressions, names and references beyond what this schema can say.",
            ["x-maximumBytes"] = RulesDefinition.MaximumDefinitionBytes,
            ["x-maximumDecisionsBytes"] = RulesDefinition.MaximumDecisionsDefinitionBytes
        };
        foreach (var (key, value) in root) schema[key] = value?.DeepClone();
        schema["$defs"] = new JsonObject(defs.Select(item => KeyValuePair.Create(item.Key, (JsonNode?)item.Value)));
        return schema;
    }

    public static JsonObject Language() => new()
    {
        ["$comment"] = Generated,
        ["entryPoint"] = RulesDefinition.EntryPoint,
        ["decisionsEntryPoint"] = RulesDefinition.DecisionsEntryPoint,
        ["keywords"] = Strings(RulesSyntax.Keywords),
        ["functions"] = new JsonArray(RuleEvaluator.Functions.Select(function => (JsonNode)new JsonObject
        {
            ["name"] = function.Name,
            ["parameters"] = Strings(function.Parameters),
            ["minimumArguments"] = function.MinimumArguments,
            ["maximumArguments"] = function.MaximumArguments,
            ["signature"] = function.Signature,
            ["summary"] = function.Summary
        }).ToArray()),
        ["operators"] = new JsonArray(RuleExpressionParser.Operators.Select(item => (JsonNode)new JsonObject
        {
            ["symbol"] = item.Symbol,
            ["summary"] = item.Summary
        }).ToArray()),
        ["patterns"] = new JsonObject
        {
            ["identifier"] = RulesSyntax.IdentifierPattern,
            ["code"] = RulesSyntax.CodePattern,
            ["alarmId"] = RulesSyntax.AlarmIdPattern
        },
        ["reservedOutcomeCodes"] = Strings(RulesSyntax.ReservedOutcomeCodes),
        ["kinds"] = new JsonObject
        {
            ["parameter"] = Strings(RulesSyntax.ParameterKinds),
            ["calculation"] = Strings(RulesSyntax.CalculationKinds),
            ["state"] = Strings(RulesSyntax.StateKinds),
            ["alarmAction"] = Strings(RulesSyntax.AlarmActions),
            ["auditMode"] = Strings(RulesSyntax.AuditModes),
            ["auditElementMode"] = Strings(RulesSyntax.AuditElementModes),
            ["oncePer"] = Strings(RulesSyntax.OncePerGuards),
            ["tableMatch"] = Strings(RulesSyntax.TableMatches),
            ["tableKey"] = Strings(RulesSyntax.TableKeyKinds)
        },
        ["limits"] = new JsonObject
        {
            ["maximumDefinitionBytes"] = RulesDefinition.MaximumDefinitionBytes,
            ["maximumDecisionsDefinitionBytes"] = RulesDefinition.MaximumDecisionsDefinitionBytes,
            ["maximumItems"] = RulesDefinition.MaximumItems,
            ["maximumDecisions"] = RulesDefinition.MaximumDecisions,
            ["maximumDecisionRules"] = RulesDefinition.MaximumDecisionRules,
            ["maximumTables"] = RulesDefinition.MaximumTables,
            ["maximumTableColumns"] = RulesTable.MaximumColumns,
            ["maximumTableRows"] = RulesTable.MaximumRows,
            ["maximumIdentifierLength"] = RulesSyntax.MaximumIdentifierLength,
            ["maximumCodeLength"] = RulesSyntax.MaximumCodeLength,
            ["maximumAlarmIdLength"] = RulesSyntax.MaximumAlarmIdLength,
            ["maximumTitleLength"] = RulesSyntax.MaximumTitleLength,
            ["maximumNoteLength"] = RulesSyntax.MaximumNoteLength,
            ["maximumSetpointLength"] = RulesSyntax.MaximumSetpointLength,
            ["maximumReasonLength"] = RulesEngine.MaximumReasonLength,
            ["maximumStateValueLength"] = RulesEngine.MaximumStateValueLength,
            ["maximumEnumValues"] = RulesSyntax.MaximumEnumValues,
            ["maximumEnumValueLength"] = RulesSyntax.MaximumEnumValueLength,
            ["minimumGroupMembers"] = RulesActionGroup.MinimumMembers,
            ["maximumGroupMembers"] = RulesActionGroup.MaximumMembers,
            ["maximumExpressionLength"] = RuleExpressionParser.MaximumLength,
            ["maximumExpressionNodes"] = RuleExpressionParser.MaximumNodes,
            ["maximumExpressionDepth"] = RuleExpressionParser.MaximumDepth
        },
        // A History input's window, fixed or chosen by a setting: its bounds in minutes, and the units a window setting
        // may be in with the minutes in one of each, which a run converts with.
        ["historyWindow"] = new JsonObject
        {
            ["minimumMinutes"] = HistoryAggregation.MinimumWindowMinutes,
            ["maximumMinutes"] = HistoryAggregation.MaximumWindowMinutes,
            ["settingUnits"] = new JsonObject(HistoryAggregation.WindowSettingUnits
                .Select(unit => KeyValuePair.Create(unit.Key, (JsonNode?)unit.Value)))
        }
    };

    private static string Write(JsonNode node) => node.ToJsonString(Output) + "\n";

    private static JsonArray Strings(IEnumerable<string> values) => new(values.Select(value => (JsonNode)value).ToArray());

    private static JsonNode Transform(JsonSchemaExporterContext context, JsonNode node, SortedDictionary<string, JsonNode> defs)
    {
        if (context.PropertyInfo is { } property && node is JsonObject constrained)
            Constrain(property.DeclaringType, property.Name, constrained);

        var type = context.TypeInfo.Type;
        if (!Records.Contains(type) || node is not JsonObject record) return node;

        var nullable = AllowsNull(record);
        var definition = (JsonObject)record.DeepClone();
        definition.Remove("default");
        if (nullable) definition["type"] = "object";
        defs[type.Name] = definition;

        JsonObject reference = new() { ["$ref"] = "#/$defs/" + type.Name };
        JsonObject result = nullable
            ? new JsonObject { ["anyOf"] = new JsonArray(reference, new JsonObject { ["type"] = "null" }) }
            : reference;
        if (record["default"] is { } fallback) result["default"] = fallback.DeepClone();
        return result;
    }

    // What the engine checks of each property that a schema can say, from the same constants the engine uses.
    private static void Constrain(Type owner, string name, JsonObject node)
    {
        switch (owner.Name, name)
        {
            case (nameof(RulesDefinition), "parameters" or "calculations" or "audits" or "state"):
                node["maxItems"] = RulesDefinition.MaximumItems;
                break;
            // A module with decisions may have up to 32 rules in each; the engine checks the count per decision.
            case (nameof(RulesDefinition), "rules"):
                node["maxItems"] = RulesDefinition.MaximumDecisionRules;
                break;
            case (nameof(RulesDefinition), "decisions"):
                node["minItems"] = 1;
                node["maxItems"] = RulesDefinition.MaximumDecisions;
                break;
            case (nameof(RulesDefinition), "constraints"):
                node["maxItems"] = RulesDefinition.MaximumItems;
                Items(node)["maxLength"] = RuleExpressionParser.MaximumLength;
                break;
            case (nameof(RulesDefinition), "clearAlarms"):
                node["maxItems"] = RulesDefinition.MaximumItems;
                node["uniqueItems"] = true;
                Items(node)["pattern"] = RulesSyntax.AlarmIdPattern;
                break;
            case (nameof(RulesDefinition), "tables"):
                node["maxItems"] = RulesDefinition.MaximumTables;
                break;
            case (nameof(RulesTable), "columns"):
                node["minItems"] = 1;
                node["maxItems"] = RulesTable.MaximumColumns;
                break;
            case (nameof(RulesTable), "rows"):
                node["minItems"] = 1;
                node["maxItems"] = RulesTable.MaximumRows;
                break;
            case (nameof(RulesTable), "match"):
                OneOf(node, RulesSyntax.TableMatches);
                break;
            case (nameof(RulesTableColumn), "kind"):
                OneOf(node, RulesSyntax.TableKeyKinds);
                break;
            case (nameof(RulesTableRow), "keyText"):
                node["minLength"] = 1;
                node["maxLength"] = RulesSyntax.MaximumEnumValueLength;
                break;
            case (nameof(RulesTableRow), "values"):
                node["minItems"] = 1;
                node["maxItems"] = RulesTable.MaximumColumns;
                break;
            case (nameof(RulesDefinition), "auditMode"):
                OneOf(node, RulesSyntax.AuditModes);
                break;
            case (nameof(RulesParameter) or nameof(RulesCalculation) or nameof(RulesRule) or nameof(RulesInvariant) or nameof(RulesAudit), "id"):
            case (nameof(RulesDecision) or nameof(RulesTable) or nameof(RulesTableColumn), "id"):
            case (nameof(RulesRule), "decision"):
            case (nameof(RulesStateItem), "name"):
                node["pattern"] = RulesSyntax.IdentifierPattern;
                break;
            case (nameof(RulesParameter), "kind"):
                OneOf(node, RulesSyntax.ParameterKinds);
                break;
            case (nameof(RulesCalculation), "kind"):
                OneOf(node, RulesSyntax.CalculationKinds);
                break;
            case (nameof(RulesParameter), "values"):
                node["maxItems"] = RulesSyntax.MaximumEnumValues;
                node["uniqueItems"] = true;
                Items(node)["maxLength"] = RulesSyntax.MaximumEnumValueLength;
                break;
            case (nameof(RulesCalculation), "expression"):
            case (nameof(RulesRule), "when"):
            case (nameof(RulesInvariant), "expression"):
            case (nameof(RulesRecommendation), "valueExpression"):
            case (nameof(RulesAudit), "check"):
                node["maxLength"] = RuleExpressionParser.MaximumLength;
                break;
            case (nameof(RulesRule) or nameof(RulesInvariant), "reason"):
                node["minLength"] = 1;
                node["maxLength"] = RulesEngine.MaximumReasonLength;
                break;
            case (nameof(RulesAuditFailure), "reason"):
                node["minLength"] = 1;
                node["maxLength"] = RulesEngine.MaximumReasonLength;
                break;
            case (nameof(RulesRule) or nameof(RulesInvariant) or nameof(RulesAuditFailure), "outcomeCode" or "reasonCode"):
                node["pattern"] = RulesSyntax.CodePattern;
                node["not"] = new JsonObject { ["enum"] = Strings(RulesSyntax.ReservedOutcomeCodes) };
                break;
            case (nameof(RulesRule) or nameof(RulesDecision), "title"):
                node["maxLength"] = RulesSyntax.MaximumTitleLength;
                break;
            case (nameof(RulesParameter) or nameof(RulesCalculation) or nameof(RulesRule) or nameof(RulesAudit), "note"):
            case (nameof(RulesStateItem) or nameof(RulesDecision) or nameof(RulesTable), "note"):
                node["minLength"] = 1;
                node["maxLength"] = RulesSyntax.MaximumNoteLength;
                break;
            case (nameof(RulesDefinition), "inputNotes"):
                var note = (JsonObject)node["additionalProperties"]!;
                note["minLength"] = 1;
                note["maxLength"] = RulesSyntax.MaximumNoteLength;
                break;
            case (nameof(RulesRule), "oncePer"):
                OneOf(node, RulesSyntax.OncePerGuards);
                break;
            case (nameof(RulesRule), "set"):
                node["maxProperties"] = RulesDefinition.MaximumItems;
                break;
            case (nameof(RulesRecommendation), "setpoint"):
                node["minLength"] = 1;
                node["maxLength"] = RulesSyntax.MaximumSetpointLength;
                break;
            case (nameof(RulesActionGroup), "members"):
                node["minItems"] = RulesActionGroup.MinimumMembers;
                node["maxItems"] = RulesActionGroup.MaximumMembers;
                break;
            case (nameof(RulesActionGroup), "invariants"):
                node["maxItems"] = RulesDefinition.MaximumItems;
                break;
            case (nameof(RulesAlarm), "id"):
                node["pattern"] = RulesSyntax.AlarmIdPattern;
                break;
            case (nameof(RulesAlarm), "action"):
                OneOf(node, RulesSyntax.AlarmActions);
                break;
            case (nameof(RulesStateItem), "kind"):
                OneOf(node, RulesSyntax.StateKinds);
                break;
            case (nameof(RulesAudit), "elements"):
                node["minItems"] = 1;
                node["maxItems"] = RulesDefinition.MaximumItems;
                node["uniqueItems"] = true;
                break;
            case (nameof(RulesAudit), "mode"):
                OneOf(node, RulesSyntax.AuditElementModes);
                break;
        }
    }

    private static JsonObject Items(JsonObject array) => (JsonObject)array["items"]!;

    // A null kind means "the default", so a nullable enum also lists null.
    private static void OneOf(JsonObject node, IReadOnlyList<string> values)
    {
        var allowed = Strings(values);
        if (AllowsNull(node)) allowed.Add((JsonNode?)null);
        node["enum"] = allowed;
    }

    private static bool AllowsNull(JsonObject node) =>
        node["type"] is JsonArray types && types.Any(item => item?.GetValue<string>() == "null");
}
