using System.Text;
using WellSiteAutoPilot.Application.Logic;
using WellSiteAutoPilot.Application.Logic.Rules;
using WellSiteAutoPilot.Domain.Logic;

namespace WellSiteAutoPilot.ExecutionContractV2Tests;

/// <summary>
/// Gap 44: a history window chosen by a setting may be in minutes or hours. The setting's own unit says which (min or h,
/// none meaning minutes, as before); validation checks its range in minutes; and the executable manifest states the
/// setting's unit and its default as the window, so a run and a preview resolve the same window without the rules.
/// </summary>
internal static class HistoryWindowSettingChecks
{
    private static RulesDefinition Definition(string unit, string initial, string minimum, string maximum) => RulesDefinition.Parse($$"""
        {
          "parameters": [
            { "id": "Window", "unit": {{unit}}, "default": {{initial}}, "minimum": {{minimum}}, "maximum": {{maximum}}, "assignable": true },
            { "id": "Mode", "kind": "enum", "values": ["Off", "On"], "defaultValue": "On", "unit": null, "default": 0, "minimum": null, "maximum": null, "assignable": false }
          ],
          "calculations": [],
          "rules": [
            { "id": "Low", "when": "Fill < 10", "reason": "Low fill.", "outcomeCode": "LOW", "title": null, "recommend": null }
          ]
        }
        """);

    private static readonly LogicDataRequirement Input = new("fill", "well", "PumpFillage", "History", "%", 3600, true,
        Alias: "Fill", Aggregation: "average", WindowMinutesFrom: "Window");

    public static async Task RunAsync()
    {
        Units();
        Validation();
        await ExecutableManifestAsync();
    }

    private static void Units()
    {
        Expect(HistoryAggregation.WindowSettingUnit(null) == "min" && HistoryAggregation.WindowSettingUnit(" ") == "min" &&
               HistoryAggregation.WindowSettingUnit("h") == "h" && HistoryAggregation.WindowSettingUnit("min") == "min" &&
               HistoryAggregation.WindowSettingUnit("hours") is null && HistoryAggregation.WindowSettingUnit("H") is null,
            "A window setting is in min or h, and one with no unit is in minutes.");
        Expect(Minutes(6m, "h") == 360 && Minutes(1.5m, "h") == 90 && Minutes(168m, "h") == 10080 && Minutes(90m, null) == 90 &&
               Minutes(5m, "min") == 5, "A window converts from its unit to whole minutes.");
        foreach (var (value, unit) in new (decimal, string?)[] { (169m, "h"), (4m, "min"), (0.05m, "h"), (90.5m, "min"), (1m, "s"), (decimal.MaxValue, "h") })
            Expect(Minutes(value, unit) is null, $"{value} {unit} is not a window the server reads.");
    }

    private static int? Minutes(decimal value, string? unit) =>
        HistoryAggregation.TryWindowMinutes(value, unit, out var minutes) ? minutes : null;

    private static void Validation()
    {
        var hours = Definition("\"h\"", "6", "1", "24");
        Expect(RulesEngine.ValidateRequirements(hours, [Input]).Count == 0, "A window setting in hours is accepted.");
        Expect(RulesEngine.ValidateRequirements(Definition("null", "90", "5", "1440"), [Input]).Count == 0,
            "A window setting with no unit is still accepted, in minutes.");
        Refused(Definition("\"hours\"", "6", "1", "24"), Input, "RULES_WINDOW_SETTING_UNIT");
        Refused(Definition("\"spm\"", "6", "1", "24"), Input, "RULES_WINDOW_SETTING_UNIT");
        Refused(Definition("\"h\"", "6", "1", "200"), Input, "RULES_WINDOW_SETTING_RANGE");
        Refused(Definition("\"h\"", "6", "0.05", "24"), Input, "RULES_WINDOW_SETTING_RANGE");
        Refused(Definition("\"h\"", "6.01", "1", "24"), Input, "RULES_WINDOW_SETTING_RANGE");
        Refused(Definition("\"min\"", "6", "1", "24"), Input, "RULES_WINDOW_SETTING_RANGE");
        Refused(hours, Input with { WindowMinutesFrom = "Mode" }, "RULES_WINDOW_SETTING_INVALID");
        Refused(hours, Input with { WindowMinutesFrom = "Ghost" }, "RULES_WINDOW_SETTING_INVALID");

        // An input that states the window beside its setting must state what the setting gives, so nothing drifts.
        Expect(RulesEngine.ValidateRequirements(hours, [Input with { WindowMinutes = 360, WindowSettingUnit = "h" }]).Count == 0,
            "An input that states the setting's own unit and default is accepted.");
        Refused(hours, Input with { WindowMinutes = 60 }, "RULES_WINDOW_SETTING_MISMATCH");
        Refused(hours, Input with { WindowSettingUnit = "min" }, "RULES_WINDOW_SETTING_MISMATCH");

        var stamped = RulesEngine.WithWindowSetting(hours, Input);
        Expect(stamped == Input with { WindowMinutes = 360, WindowSettingUnit = "h" },
            "The executable form of the input carries the setting's unit and its default in minutes.");
        Expect(RulesEngine.WithWindowSetting(Definition("null", "90", "5", "1440"), Input) == Input with { WindowMinutes = 90, WindowSettingUnit = "min" },
            "A setting with no unit is stated in minutes.");
        var fixedWindow = Input with { WindowMinutesFrom = null, WindowMinutes = 60 };
        Expect(RulesEngine.WithWindowSetting(hours, fixedWindow) == fixedWindow &&
               RulesEngine.WithWindowSetting(Definition("\"spm\"", "6", "1", "24"), Input) == Input &&
               RulesEngine.WithWindowSetting(hours, Input with { WindowMinutesFrom = "Mode" }) == Input with { WindowMinutesFrom = "Mode" },
            "A fixed window, and a setting validation refuses, are left as they are.");

        Expect(HistoryAggregation.IsValidDeclaration(360, "average", windowMinutesFrom: "Window", windowSettingUnit: "h") &&
               HistoryAggregation.IsValidDeclaration(null, "average", windowMinutesFrom: "Window", windowSettingUnit: "min") &&
               !HistoryAggregation.IsValidDeclaration(360, "average", windowMinutesFrom: "Window", windowSettingUnit: "d") &&
               !HistoryAggregation.IsValidDeclaration(60, "average", windowSettingUnit: "h") &&
               !HistoryAggregation.IsValidDeclaration(4, "average", windowMinutesFrom: "Window"),
            "A declaration states a window setting's unit only with the setting, and only as min or h.");
    }

    private static async Task ExecutableManifestAsync()
    {
        // The shipped sample keeps its window setting in minutes; the same sample in hours gives the same window.
        var sample = GuidedModuleSamples.Find("vsd-target-fillage");
        await using var source = new MemoryStream(Encoding.UTF8.GetBytes(sample.ManifestJson));
        var manifest = await LogicModuleManifestReader.ReadDraftAsync(source);
        var inMinutes = await RulesPackageBuilder.ExecutableManifestAsync(manifest, RulesDefinition.Parse(sample.RulesJson));
        var hoursJson = sample.RulesJson.Replace(
            "{ \"id\": \"AvgWindowMinutes\", \"unit\": \"min\", \"default\": 360, \"minimum\": 60, \"maximum\": 1440,",
            "{ \"id\": \"AvgWindowMinutes\", \"unit\": \"h\", \"default\": 6, \"minimum\": 1, \"maximum\": 24,", StringComparison.Ordinal);
        Expect(hoursJson != sample.RulesJson, "The sample's window setting was found to restate in hours.");
        var inHours = await RulesPackageBuilder.ExecutableManifestAsync(manifest, RulesDefinition.Parse(hoursJson));
        foreach (var (executable, unit) in new[] { (inMinutes, "min"), (inHours, "h") })
        {
            var windowed = executable.DataRequirements.Where(input => input.WindowMinutesFrom is not null).ToArray();
            Expect(windowed.Length == 2 && windowed.All(input => input.WindowMinutes == 360 && input.WindowSettingUnit == unit),
                $"The executable manifest states the {unit} window setting's unit and its default as 360 minutes.");
            Expect(executable.DataRequirements.Where(input => input.WindowMinutesFrom is null)
                    .All(input => input.WindowSettingUnit is null),
                "Inputs without a window setting are not given a window unit.");
            LogicModuleManifestValidator.Validate(executable);
        }
        Expect(manifest.DataRequirements.All(input => input.WindowSettingUnit is null),
            "The authored manifest is left as written; only the executable one is stated in full.");
    }

    private static void Refused(RulesDefinition definition, LogicDataRequirement input, string code) =>
        Expect(RulesEngine.ValidateRequirements(definition, [input]).Any(issue => issue.Code == code), "Expected " + code);

    private static void Expect(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
