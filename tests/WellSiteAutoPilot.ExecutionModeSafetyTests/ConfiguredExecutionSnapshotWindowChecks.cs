using WellSiteAutoPilot.Application.Executions;
using WellSiteAutoPilot.Domain.ConfiguredLogic;
using WellSiteAutoPilot.Domain.Executions;
using WellSiteAutoPilot.Failures;

/// <summary>
/// Pure, DB-free checks of how <see cref="ConfiguredExecutionSnapshot"/> fixes a history window chosen by a setting
/// (gap 44): the run's asset's own value, else the revision's, read in the setting's unit (min or h, none meaning
/// minutes), else the setting's default that the executable manifest states as the window.
/// </summary>
internal static class ConfiguredExecutionSnapshotWindowChecks
{
    private static string Manifest(string windowFields) => $$"""
        {
          "manifestVersion": 1, "moduleId": "weatherford.window", "version": "1.0.0",
          "displayName": "Window", "publisher": "Weatherford", "runtime": "DotNet",
          "executionProfile": "ScheduledOneShot", "entryPoint": "Weatherford.Window.EntryPoint",
          "minimumSdkVersion": "1.0.0",
          "assetRequirements": [{ "role": "well", "minimumCount": 1, "maximumCount": 2,
            "requiredAssetTypeKey": "well", "requiredTraits": [] }],
          "dataRequirements": [{ "id": "avg", "assetRole": "well", "quantity": "PumpFillage", "access": "History",
            "canonicalUnit": "%", "maximumAgeSeconds": 3600, "allowUncertainQuality": true, "aggregation": "average",
            "windowMinutesFrom": "AvgWindow"{{windowFields}} }],
          "commandRequirements": []
        }
        """;

    private static readonly Guid First = Guid.NewGuid();
    private static readonly Guid Second = Guid.NewGuid();

    public static void Run()
    {
        var hours = Manifest(""", "windowSettingUnit": "h", "windowMinutes": 360""");
        Expect(Windows(hours, "{}", "{}", "{}") == "360,360", "With no value set, the run uses the setting's default the manifest states.");
        Expect(Windows(hours, """{"AvgWindow": 12}""", "{}", "{}") == "720,720", "The revision's value is read in hours.");
        Expect(Windows(hours, """{"AvgWindow": 1.5}""", "{}", "{}") == "90,90", "A part of an hour that is whole minutes is accepted.");
        Expect(Windows(hours, """{"AvgWindow": 12}""", """{"AvgWindow": 2}""", "{}") == "120,720",
            "Each run uses its own asset's override over the revision's value, as the run's settings do.");
        Rejected(hours, """{"AvgWindow": 200}""");
        Rejected(hours, """{"AvgWindow": 0.01}""");

        // A manifest from before hours were allowed states neither: its value is in minutes, and a value must be set.
        var minutes = Manifest("");
        Expect(Windows(minutes, """{"AvgWindow": 90}""", "{}", "{}") == "90,90", "A window setting with no stated unit is in minutes.");
        Rejected(minutes, "{}");
        Rejected(minutes, """{"AvgWindow": 4}""");
    }

    private static string Windows(string manifest, string settings, string firstOverride, string secondOverride)
    {
        var configuredLogicId = Guid.NewGuid();
        var revisionId = Guid.NewGuid();
        var revision = new ConfiguredLogicRevision(revisionId, configuredLogicId, 1, "weatherford.window", "1.0.0", manifest,
            ExecutionMode.Shadow, settings, ConfiguredLogicRevisionStatus.Active, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow,
            DateTimeOffset.UtcNow, null,
            [new ConfiguredLogicAssetBinding("well", First, firstOverride), new ConfiguredLogicAssetBinding("well", Second, secondOverride)],
            [new ConfiguredLogicDataBinding("avg", First, "foresite", "w1", "{}"), new ConfiguredLogicDataBinding("avg", Second, "foresite", "w2", "{}")]);
        var commands = ConfiguredExecutionSnapshot.Create(
            new ConfiguredLogicDefinition(configuredLogicId, "Window", revisionId, DateTimeOffset.UtcNow, []),
            revision, ExecutionTriggerKind.Manual, null);
        return string.Join(",", new[] { First, Second }.Select(id =>
            commands.Single(command => command.Assets.Single().AssetId == id).Inputs.Single().WindowMinutes));
    }

    private static void Rejected(string manifest, string settings)
    {
        try
        {
            Windows(manifest, settings, "{}", "{}");
        }
        catch (WellSiteAutoPilotException failure) when (failure.Code == "EXECUTION_INPUT_WINDOW_SETTING_INVALID")
        {
            return;
        }
        throw new InvalidOperationException("A window setting value the server cannot read was accepted: " + settings);
    }

    private static void Expect(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
