using System.Globalization;
using System.Text.Json;
using WellSiteAutoPilot.Application.Logic.Rules;
using WellSiteAutoPilot.Domain.Logic;
using WellSiteAutoPilot.Failures;
using WellSiteAutoPilot.ModuleSdk;
using WellSiteAutoPilot.ModuleSdk.Rules;

/// <summary>
/// The SDK's rules host runs a module the way the app's rules module does: the same inputs read, left out or refused, the
/// same settings and the same result. A module written from rules calls the host with no checks of its own, because the host
/// that loads it has checked its inputs and settings already; the app adds those checks.
/// </summary>
internal static class RulesModuleHostChecks
{
    private static readonly DateTimeOffset Now = DateTimeOffset.Parse("2026-12-18T12:00:00Z", CultureInfo.InvariantCulture);

    private const string Definition = """
        {
          "parameters": [ { "id": "Low", "unit": "%", "default": 70, "minimum": 0, "maximum": 100, "assignable": true } ],
          "calculations": [
            { "id": "Shortfall", "expression": "Low - Fillage", "unit": "%" },
            { "id": "Drift", "expression": "Fillage - AvgFill", "unit": null }
          ],
          "rules": [
            { "id": "Upstroke", "when": "StrokeLocation == \"0-Upstroke\"", "reason": "Upstroke, drift {Drift}.", "outcomeCode": "UPSTROKE",
              "title": null, "recommend": null },
            { "id": "WithAmps", "when": "Fillage < Low and hasValue(Amps)", "reason": "Short by {Shortfall} at {Amps} A.",
              "outcomeCode": "LOW_WITH_AMPS", "title": null, "recommend": null },
            { "id": "WithoutAmps", "when": "Fillage < Low and not hasValue(Amps)", "reason": "Short by {Shortfall}, no amps.",
              "outcomeCode": "LOW_WITHOUT_AMPS", "title": null, "recommend": null }
          ]
        }
        """;

    public static async Task RunAsync()
    {
        var manifest = new LogicModuleManifest(1, "sdk.rules-host", "1.0.0", "Rules host", "Test", LogicRuntimeKind.DotNet,
            ExecutionProfile.ScheduledOneShot, "contract.unset", "1.1.0", [new("well", 1, 1, null, [])],
            [
                new("fill", "well", "PumpFillage", "Current", "%", 3600, false, Alias: "Fillage"),
                new("amps", "well", "MotorAmps", "Current", "A", 3600, false, Alias: "Amps", Required: false),
                new("stroke", "well", "StrokeLocation", "Current", null, 3600, false, Values: ["0-Upstroke", "1-Downstroke"]),
                new("average", "well", "PumpFillage", "History", "%", null, false, Alias: "AvgFill", WindowMinutes: 60, Aggregation: "average")
            ], []);
        var artifact = await RulesPackageBuilder.BuildAsync(manifest, RulesDefinition.Parse(Definition));
        var module = artifact.Package.RulesModule ?? throw new InvalidOperationException("The rules package did not read back as a rules module.");
        var shape = module.Shape;
        var asset = Guid.NewGuid();

        LogicInputValue Input(string id, string quantity, decimal value, string unit, string? text = null, int ageSeconds = 0) =>
            new(id, asset, quantity, value, unit, Now.AddSeconds(-ageSeconds), "Good", "fixture", text);
        LogicInputValue[] All(params string[] leaveOut) =>
        [
            .. new[]
            {
                Input("fill", "PumpFillage", 55m, "%"), Input("amps", "MotorAmps", 41.5m, "A"),
                Input("stroke", "StrokeLocation", 0m, "", "1-Downstroke"), Input("average", "PumpFillage", 60m, "%")
            }.Where(input => !leaveOut.Contains(input.RequirementId))
        ];
        LogicModuleExecutionContext Context(IReadOnlyCollection<LogicInputValue> inputs, string settings = "{}", string overrides = "{}",
            string role = "well", LogicModuleIdentity? identity = null) =>
            new(Guid.NewGuid(), identity ?? module.Identity, "rules-host", Now, settings, [new LogicAssetContext(role, asset, overrides)], inputs);

        // The same run through the app's module and through the host alone reaches the same result.
        async Task<LogicModuleExecutionResult> Same(LogicModuleExecutionContext context, string outcome)
        {
            var app = await module.ExecuteAsync(context);
            var code = await RulesModuleHost.ExecuteAsync(shape, context);
            Assert(JsonSerializer.Serialize(app) == JsonSerializer.Serialize(code), "The host and the app's rules module disagree on " + outcome + ".");
            Assert(app.OutcomeCode == outcome && app.FailureCode is null, "Expected " + outcome + ", got " + app.OutcomeCode + ".");
            return code;
        }

        var present = await Same(Context(All()), "LOW_WITH_AMPS");
        Assert(present.Recommendations.Count == 0 && present.EngineeringResults.Single() is { Id: "Shortfall", Value: 15m, Unit: "%" },
            "Only a calculation with a unit is reported, with its unit.");
        await Same(Context(All("amps")), "LOW_WITHOUT_AMPS");
        await Same(Context([.. All("stroke"), Input("stroke", "StrokeLocation", 0m, "", "0-Upstroke")]), "UPSTROKE");
        await Same(Context(All("average")), RulesRuntime.HistoryWindowEmpty);
        await Same(Context(All(), """{"Low":50}"""), RulesRuntime.NoMatchOutcome);
        var overridden = await Same(Context(All(), """{"Low":50}""", """{"Low":60}"""), "LOW_WITH_AMPS");
        Assert(overridden.EngineeringResults.Single().Value == 5m, "The asset's own setting did not win over the configured one.");

        // A run that cannot be made fails the same way through either; the host returns the code, the app throws it.
        async Task Refused(LogicModuleExecutionContext context, string code)
        {
            var result = await RulesModuleHost.ExecuteAsync(shape, context);
            Assert(result.FailureCode == code && result.OutcomeCode == code, "The host did not refuse with " + code + ".");
            try { await module.ExecuteAsync(context); }
            catch (WellSiteAutoPilotException failure) when (failure.Code == code) { return; }
            throw new InvalidOperationException("The app's rules module did not refuse with " + code + ".");
        }

        await Refused(Context(All("fill")), RulesModuleHost.InputUnavailable);
        await Refused(Context([.. All(), Input("fill", "PumpFillage", 56m, "%")]), RulesModuleHost.InputUnavailable);
        await Refused(Context([.. All("stroke"), Input("stroke", "StrokeLocation", 0m, "", "2-Other")]), RulesModuleHost.InputEnumValueUnknown);
        await Refused(Context([.. All("stroke"), Input("stroke", "StrokeLocation", 1m, "")]), RulesModuleHost.InputEnumValueUnknown);
        await Refused(Context([.. All("fill"), Input("fill", "PumpFillage", 0m, "%", "full")]), RulesModuleHost.InputShapeUnsupported);
        await Refused(Context(All(), role: "pump"), RulesModuleHost.ContextInvalid);
        await Refused(Context(All(), identity: new("sdk.other", "1.0.0")), RulesModuleHost.ContextInvalid);

        // Settings the host alone reads: a module written from rules runs where the platform checked them, so the host
        // still refuses what it cannot read, under the code the app gives a refused setting.
        foreach (var settings in new[] { "[]", "not json", """{"Low":"high"}""", """{"Low":150}""", """{"Low":50,"Low":60}""" })
        {
            var result = await RulesModuleHost.ExecuteAsync(shape, Context(All(), settings));
            Assert(result.FailureCode == RulesModuleHost.SettingsInvalid, "The host read the settings " + settings + ".");
        }

        // The app checks each input against its declared requirement; a module written from rules leaves that to its host.
        var stale = Context([.. All("fill"), Input("fill", "PumpFillage", 55m, "%", ageSeconds: 7200)]);
        Assert((await RulesModuleHost.ExecuteAsync(shape, stale)).OutcomeCode == "LOW_WITH_AMPS", "The host alone checked an input's age.");
        try
        {
            await module.ExecuteAsync(stale);
            throw new InvalidOperationException("The app's rules module ran on a stale input.");
        }
        catch (WellSiteAutoPilotException failure) when (failure.Code == "EXECUTION_INPUT_STALE") { }

        Console.WriteLine("The SDK's rules host runs a module the way the app's rules module does.");
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
