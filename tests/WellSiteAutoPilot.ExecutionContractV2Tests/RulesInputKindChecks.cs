using WellSiteAutoPilot.Application.Logic;
using WellSiteAutoPilot.Application.Logic.Rules;
using WellSiteAutoPilot.Domain.Logic;
using WellSiteAutoPilot.ModuleSdk.Rules;

namespace WellSiteAutoPilot.ExecutionContractV2Tests;

internal static class RulesInputKindChecks
{
    // The shape of the Unico port: an enum gate input, an optional input and typed settings.
    private const string Json = """
        {
          "parameters": [
            { "id": "Gate", "kind": "enum", "values": ["Off", "On"], "defaultValue": "On", "unit": null, "default": 0, "minimum": null, "maximum": null, "assignable": false },
            { "id": "Wide", "kind": "bool", "default": 1, "unit": null, "minimum": null, "maximum": null, "assignable": false },
            { "id": "Lookback", "unit": "min", "default": 60, "minimum": 5, "maximum": 1440, "assignable": false },
            { "id": "MaxDown", "unit": "spm", "default": 2, "minimum": 0, "maximum": 10, "assignable": false },
            { "id": "MaxUp", "unit": "spm", "default": 3, "minimum": 0, "maximum": 10, "assignable": false }
          ],
          "constraints": ["MaxUp >= MaxDown"],
          "calculations": [
            { "id": "Spread", "expression": "ceil(Fillage / 7) - floor(Fillage / 50)", "unit": null }
          ],
          "rules": [
            {
              "id": "Downstroke",
              "when": "StrokeLocation == \"1-Downstroke\" and Wide and Gate == \"On\" and hasValue(Optional)",
              "reason": "Spread {Spread} with {Fillage} fill and {Optional} optional.",
              "reasonCode": "DOWNSTROKE_FILL",
              "outcomeCode": "DOWN",
              "title": null,
              "recommend": null
            },
            {
              "id": "Plain",
              "when": "not hasValue(Optional) and Spread >= 1",
              "reason": "No optional value.",
              "outcomeCode": "PLAIN",
              "title": null,
              "recommend": null
            }
          ]
        }
        """;

    private static readonly RulesInput[] Inputs =
    [
        new("Fillage", "%"),
        new("StrokeLocation", null, RulesInput.EnumKind, true, ["0-Upstroke", "1-Downstroke"]),
        new("Optional", "spm", Required: false)
    ];

    public static void Run()
    {
        var definition = RulesDefinition.Parse(Json);
        var issues = RulesEngine.Validate(definition, Inputs);
        if (issues.Count != 0)
            throw new InvalidOperationException("The typed definition was rejected: " + issues[0].Code + " " + issues[0].Path);

        var present = Dictionary(("Fillage", RuleValue.OfNumber(30m)), ("StrokeLocation", RuleValue.OfText("1-Downstroke")),
            ("Optional", RuleValue.OfNumber(1.25m)));
        var result = RulesEngine.Run(definition, present, Dictionary());
        if (result.OutcomeCode != "DOWN" || result.Calculations["Spread"] != 5m ||
            result.Reason != "Spread 5 with 30 fill and 1.25 optional." || result.ReasonCode != "DOWNSTROKE_FILL")
            throw new InvalidOperationException("Ceil, floor, enum inputs, bool settings and templated reasons must evaluate: " +
                result.OutcomeCode + " " + result.Reason);

        var absent = Dictionary(("Fillage", RuleValue.OfNumber(30m)), ("StrokeLocation", RuleValue.OfText("1-Downstroke")));
        if (RulesEngine.Run(definition, absent, Dictionary()).OutcomeCode != "PLAIN")
            throw new InvalidOperationException("A rule that tests hasValue must behave when an optional input is missing.");

        var upstroke = Dictionary(("Fillage", RuleValue.OfNumber(30m)), ("StrokeLocation", RuleValue.OfText("0-Upstroke")),
            ("Optional", RuleValue.OfNumber(1m)));
        if (RulesEngine.Run(definition, upstroke, Dictionary()).OutcomeCode != RulesDefinition.NoMatchOutcome)
            throw new InvalidOperationException("An enum comparison must not match another value.");

        var off = RulesEngine.Run(definition, present, Dictionary(("Gate", RuleValue.OfText("Off"))));
        if (off.OutcomeCode == "DOWN")
            throw new InvalidOperationException("An enum setting must replace its default.");
        Throws("RULES_SETTING_OUT_OF_RANGE", () => RulesEngine.Run(definition, present, Dictionary(("Gate", RuleValue.OfText("Maybe")))));
        Throws("RULES_SETTING_OUT_OF_RANGE", () => RulesEngine.Run(definition, present, Dictionary(("Wide", RuleValue.OfNumber(2m)))));
        Throws("RULES_CONSTRAINT_VIOLATED", () => RulesEngine.Run(definition, present, Dictionary(("MaxDown", RuleValue.OfNumber(5m)))));
        Throws("RULES_VALUE_MISSING", () => RulesEngine.Run(RulesDefinition.Parse(Json.Replace("hasValue(Optional)", "true", StringComparison.Ordinal)),
            absent, Dictionary()));
        Throws("RULE_EXPRESSION_MISSING_VALUE", () => RulesEngine.Run(RulesDefinition.Parse(Json.Replace("Spread >= 1", "Optional > 1", StringComparison.Ordinal)),
            absent, Dictionary()));

        Rejects(Json.Replace("1-Downstroke\\\" and Wide", "3-Other\\\" and Wide", StringComparison.Ordinal), "RULE_EXPRESSION_ENUM_VALUE");
        Rejects(Json.Replace("hasValue(Optional)", "hasValue(Fillage)", StringComparison.Ordinal), "RULE_EXPRESSION_NOT_OPTIONAL");
        Rejects(Json.Replace("{Optional} optional", "{Ghost} optional", StringComparison.Ordinal), "RULES_REASON_UNKNOWN_NAME");
        Rejects(Json.Replace("\"MaxUp >= MaxDown\"", "\"MaxDown >= MaxUp\"", StringComparison.Ordinal), "RULES_CONSTRAINT_VIOLATED");
        Rejects(Json.Replace("\"MaxUp >= MaxDown\"", "\"Ghost >= MaxUp\"", StringComparison.Ordinal), "RULE_EXPRESSION_UNKNOWN_NAME");
        Rejects(Json.Replace("\"values\": [\"Off\", \"On\"], ", "", StringComparison.Ordinal), "RULES_ENUM_VALUES_INVALID");
        Rejects(Json.Replace("DOWNSTROKE_FILL", "down fill", StringComparison.Ordinal), "RULES_REASON_CODE_INVALID");
        Rejects(Json.Replace("Spread {Spread}", new string('x', 501), StringComparison.Ordinal), "RULES_REASON_REQUIRED");

        var long500 = RulesDefinition.Parse(Json.Replace("with {Fillage} fill", new string('y', 480) + "{Fillage}", StringComparison.Ordinal));
        if (RulesEngine.Run(long500, present, Dictionary()).Reason!.Length > RulesEngine.MaximumReasonLength)
            throw new InvalidOperationException("A rendered reason must stay within the cap.");

        Windows(definition);
    }

    private static void Windows(RulesDefinition definition)
    {
        LogicDataRequirement History(string? from, string? where = null) => new("Fillage", "well", "PumpFillage", "History", "%", 3600, true,
            WindowMinutes: from is null ? 60 : null, Aggregation: "average", WindowMinutesFrom: from, Where: where);
        if (RulesEngine.ValidateRequirements(definition, [History("Lookback")]).Count != 0)
            throw new InvalidOperationException("A number setting within the window bounds may name a history window.");
        foreach (var bad in new[] { "Gate", "Ghost", "MaxDown" })
            if (RulesEngine.ValidateRequirements(definition, [History(bad)]).Count == 0)
                throw new InvalidOperationException("A window setting that is not a bounded number setting must be refused: " + bad);
        if (RulesEngine.ValidateRequirements(definition, [History(null, "value > 0")]).Count != 0)
            throw new InvalidOperationException("A boolean filter over the sample value must be accepted.");
        if (RulesEngine.ValidateRequirements(definition, [History(null, "value + 1")]).Count == 0)
            throw new InvalidOperationException("A filter that is not true or false must be refused.");
    }

    private static Dictionary<string, RuleValue> Dictionary(params (string Name, RuleValue Value)[] items) =>
        items.ToDictionary(item => item.Name, item => item.Value, StringComparer.Ordinal);

    private static void Throws(string code, Action run)
    {
        try { run(); }
        catch (RuleExpressionException ex) when (ex.Code == code) { return; }
        throw new InvalidOperationException("Expected " + code);
    }

    private static void Rejects(string json, string code)
    {
        if (!RulesEngine.Validate(RulesDefinition.Parse(json), Inputs).Any(issue => issue.Code == code))
            throw new InvalidOperationException("Expected the diagnostic " + code);
    }
}

