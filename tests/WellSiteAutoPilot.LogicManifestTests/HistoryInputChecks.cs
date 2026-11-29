using System.Text.Json;
using WellSiteAutoPilot.Application.Logic;
using WellSiteAutoPilot.Domain.Logic;
using WellSiteAutoPilot.Failures;
using WellSiteAutoPilot.Integration.Contracts.Providers;

internal static class HistoryInputChecks
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static readonly DateTimeOffset Now = new(2026, 10, 27, 12, 0, 0, TimeSpan.Zero);

    public static void Run()
    {
        var manifest = new LogicModuleManifest(1, "acme.history", "1.0.0", "History", "Acme", LogicRuntimeKind.DotNet,
            ExecutionProfile.ScheduledOneShot, "main:run", "1.0.0",
            [new LogicAssetRequirement("well", 1, 1, "well", [])],
            [new LogicDataRequirement("fillage", "well", "PumpFillage", "History", "%", 3600, true, WindowMinutes: 60, Aggregation: "average")],
            []);
        LogicModuleManifestValidator.Validate(manifest);
        var round = JsonSerializer.Deserialize<LogicModuleManifest>(        JsonSerializer.Serialize(manifest, Json), Json)!;
        if (round.DataRequirements.Single().WindowMinutes != 60 || round.DataRequirements.Single().Aggregation != "average")
            throw new InvalidOperationException("History window and aggregation did not survive the manifest round trip.");

        var input = manifest.DataRequirements.Single();
        foreach (var invalid in new[]
        {
            input with { WindowMinutes = 4 }, input with { WindowMinutes = 10081 }, input with { WindowMinutes = null },
            input with { Aggregation = "median" }, input with { Aggregation = null },
            input with { Access = "Current" }, input with { Access = "Current", WindowMinutes = null }
        })
        {
            try { LogicModuleManifestValidator.Validate(manifest with { DataRequirements = [invalid] }); }
            catch (WellSiteAutoPilotException failure) when (failure.Code == "MODULE_DATA_HISTORY_INVALID") { continue; }
            throw new InvalidOperationException("An invalid history declaration was accepted.");
        }
        LogicModuleManifestValidator.Validate(manifest with { DataRequirements = [input with { Access = "Current", WindowMinutes = null, Aggregation = null }] });
        LogicModuleManifestValidator.Validate(manifest with
        {
            DataRequirements = [input with { Access = "Current", WindowMinutes = null, Aggregation = null, RequiredCapability = "engineering.welltest" }]
        });
        LogicModuleManifestValidator.Validate(manifest with
        {
            DataRequirements = [input with { Access = "Current", WindowMinutes = null, Aggregation = null, RequiredCapability = "engineering.setpoint" }]
        });

        var foreSite = AdapterReadRules.Find("foresite")!;
        if (!foreSite.AllowsHistoryRead("PumpFillage") || !foreSite.AllowsHistoryRead("CurrentSPM") || foreSite.AllowsHistoryRead("Nope") ||
            AdapterReadRules.Find("simulator")!.AllowsHistoryRead("PumpFillage"))
            throw new InvalidOperationException("Adapter history quantities are not the provider's own list.");
        if (GuidedInputSupport.UnsupportedReason(null, "foresite", foreSite.ResourceKind, input with { RequiredCapability = "engineering.history" }) is not null ||
            GuidedInputSupport.UnsupportedReason(null, "simulator", "simulator.well", input) is null)
            throw new InvalidOperationException("Guided support did not follow the adapter's history rule.");
        if (AdapterReadRules.Find("cygnet")!.AllowsHistoryRead("PumpFillage") ||
            GuidedInputSupport.UnsupportedReason(null, "cygnet", AdapterReadRules.CygNetResourceKind, input) is null)
            throw new InvalidOperationException("CygNet history must not be claimed until its history reader is real.");
        foreach (var provider in GuidedProviders.List())
        {
            var rule = AdapterReadRules.Find(provider.AdapterKey)!;
            if (provider.CurrentValuesOnly != (rule.HistoryQuantities is not { Count: > 0 } && !rule.ServesDailyQuantities))
                throw new InvalidOperationException($"Guided provider '{provider.AdapterKey}' disagrees with its read rule about current-only.");
        }

        var (start, end) = HistoryAggregation.Window(Now.AddMilliseconds(750), 60);
        if (end != Now || start != Now.AddHours(-1)) throw new InvalidOperationException("The history window is not whole-second and ends now.");

        var samples = new[] { Sample(10, 3, "Unknown"), Sample(30, 1, "Unknown"), Sample(20, 2, "Unknown") };
        Expect(samples, "last", 30m, "%");
        Expect(samples, "min", 10m, "%");
        Expect(samples, "max", 30m, "%");
        Expect(samples, "average", 20m, "%");
        Expect(samples, "sum", 60m, "%");
        Expect(samples, "count", 3m, "count");
        var reduced = HistoryAggregation.Reduce(Window(samples), "PumpFillage", "last", Now);
        if (reduced.TimestampUtc != Now.AddMinutes(-1) || reduced.Quality != "Uncertain")
            throw new InvalidOperationException("The reduced value must carry the newest sample time and the weakest quality.");
        Reject(Window([]), "EXECUTION_INPUT_HISTORY_EMPTY");
        Reject(Window(samples) with { Truncated = true }, "EXECUTION_INPUT_HISTORY_TRUNCATED");
        Reject(Window([.. samples, Sample(1, 4, "Good") with { Unit = "psi" }]), "EXECUTION_INPUT_UNIT_MISMATCH");
        if (HistoryAggregation.Reduce(Window([Sample(1, 1, "Good"), Sample(2, 2, "Bad")]), "PumpFillage", "last", Now).Quality != "Bad")
            throw new InvalidOperationException("A bad sample must not be averaged into a usable quality.");
        Console.WriteLine("History input contract and aggregation checks passed.");
    }

    private static EngineeringValue Sample(decimal value, int minutesAgo, string quality) =>
        new("PumpFillage", value, "%", Now.AddMinutes(-minutesAgo), quality, "test");

    private static HistoricalReadResult Window(IReadOnlyList<EngineeringValue> samples) =>
        new("PumpFillage", "test", null, "Raw", Now.AddHours(-1), Now, samples, false, []);

    private static void Expect(EngineeringValue[] samples, string aggregation, decimal value, string unit)
    {
        var result = HistoryAggregation.Reduce(Window(samples), "PumpFillage", aggregation, Now);
        if (result.Value != value || result.Unit != unit)
            throw new InvalidOperationException("History aggregation " + aggregation + " returned " + result.Value + " " + result.Unit);
    }

    private static void Reject(HistoricalReadResult window, string code)
    {
        try { HistoryAggregation.Reduce(window, "PumpFillage", "last", Now); }
        catch (WellSiteAutoPilotException failure) when (failure.Code == code) { return; }
        throw new InvalidOperationException("The window was not refused with " + code);
    }
}
