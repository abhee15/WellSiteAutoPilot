using System.Text.Json;
using WellSiteAutoPilot.Application.Logic;
using WellSiteAutoPilot.Domain.Logic;
using WellSiteAutoPilot.Failures;
using WellSiteAutoPilot.Integration.Contracts.Providers;
using WellSiteAutoPilot.Tests.Shared;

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
            input with { Access = "Current" }, input with { Access = "Current", WindowMinutes = null },
            input with { MinimumSamples = 0 }, input with { MinimumCoveragePercent = 101 },
            input with { Access = "Current", WindowMinutes = null, Aggregation = null, MinimumSamples = 3 }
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
            DataRequirements = [input with { Access = "Current", WindowMinutes = null, Aggregation = null, Quantity = "SetPoints:PumpFillage", RequiredCapability = "engineering.setpoint", MaximumAgeSeconds = null }]
        });

        var foreSite = ShippedReadRules.Find("foresite")!;
        if (!foreSite.AllowsHistoryRead("PumpFillage") || !foreSite.AllowsHistoryRead("CurrentSPM") || foreSite.AllowsHistoryRead("Nope") ||
            ShippedReadRules.Find("simulator")!.AllowsHistoryRead("PumpFillage"))
            throw new InvalidOperationException("Adapter history quantities are not the provider's own list.");
        if (GuidedInputSupport.UnsupportedReason(null, "foresite", foreSite, foreSite.ResourceKind, input with { RequiredCapability = "engineering.history" }) is not null ||
            GuidedInputSupport.UnsupportedReason(null, "simulator", ShippedReadRules.Find("simulator"), "simulator.well", input) is null)
            throw new InvalidOperationException("Guided support did not follow the adapter's history rule.");
        if (!ShippedReadRules.Find("cygnet")!.AllowsHistoryRead("PumpFillage") || ShippedReadRules.Find("cygnet")!.AllowsHistoryRead("Nope-1") ||
                    GuidedInputSupport.UnsupportedReason(null, "cygnet", ShippedReadRules.Find("cygnet"), AdapterReadRules.CygNetResourceKind, input) is not null)
            throw new InvalidOperationException("CygNet history, now served by its history reader, was not accepted for the shared vocabulary.");

        // PumpFillage is only ever reported for a rod-lift (RRL) well; a history read declared for an ESP asset must
        // be flagged before run time instead of failing on every read with FORESITE_MEASUREMENT_MISSING (gap P222).
        if (GuidedInputSupport.UnsupportedReason(null, "foresite", foreSite, foreSite.ResourceKind, input, "RRL") is not null)
            throw new InvalidOperationException("A history reading valid for the asset's well type was rejected.");
        if (GuidedInputSupport.UnsupportedReason(null, "foresite", foreSite, foreSite.ResourceKind, input, "ESP") != GuidedInputSupport.AssetClassUnsupported)
            throw new InvalidOperationException("A history reading ForeSite never reports for the asset's well type was not flagged before run time.");

        // Well type alone is not enough (gap P224): device type can also rule a well out. ForeSite's live per-well
        // applicability read answers that with no quantity names attached, so only a genuinely empty set may gate.
        if (!GuidedInputSupport.NoApplicableQuantitiesReported(Array.Empty<int>()) ||
            GuidedInputSupport.NoApplicableQuantitiesReported([2, 15]) || GuidedInputSupport.NoApplicableQuantitiesReported(null))
            throw new InvalidOperationException("Only a successfully retrieved, empty applicability set may be treated as structurally unsupported.");

        var (start, end) = HistoryAggregation.Window(Now.AddMilliseconds(750), 60);
        if (end != Now || start != Now.AddHours(-1)) throw new InvalidOperationException("The history window is not whole-second and ends now.");

        var samples = new[] { Sample(20, 10, "Unknown"), Sample(10, 50, "Unknown"), Sample(30, 40, "Unknown") };
        Expect(samples, "last", 20m, "%");
        Expect(samples, "min", 10m, "%");
        Expect(samples, "max", 30m, "%");
        Expect(samples, "average", 24m, "%");
        Expect(samples, "sum", 60m, "%");
        Expect(samples, "count", 3m, "count");
        var reduced = HistoryAggregation.Reduce(Window(samples), "PumpFillage", "last", Now);
        if (reduced.TimestampUtc != Now.AddMinutes(-10) || reduced.Quality != "Uncertain")
            throw new InvalidOperationException("The reduced value must carry the newest sample time and the weakest quality.");
        if (reduced.History != new HistoryProvenance(Now.AddHours(-1), Now, 3, 0, 3000, Now.AddMinutes(-50), Now.AddMinutes(-10)))
            throw new InvalidOperationException("The reduced value must report its window, sample count and coverage.");
        if (HistoryAggregation.Reduce(Window(samples.Select(sample => sample with { Quality = "Good" }).ToArray()),
                "PumpFillage", "last", Now).Quality != "Good")
            throw new InvalidOperationException("A window of good samples must stay Good.");
        Reject(Window([]), "EXECUTION_INPUT_HISTORY_EMPTY");
        var wide = new[] { Sample(0, 50, "Good"), Sample(2, 45, "Good"), Sample(4, 40, "Good"), Sample(-1, 30, "Good"), Sample(6, 10, "Good") };
        ExpectWhere(wide, "average", "value > 0", 4m);
        ExpectWhere(wide, "min", "value > 0", 2m);
        ExpectWhere(wide, "max", "value < 6", 4m);
        try { HistoryAggregation.Reduce(Window(wide), "PumpFillage", "average", Now, where: "value > 100"); throw new InvalidOperationException("A filter that keeps nothing was accepted."); }
        catch (WellSiteAutoPilotException failure) when (failure.Code == "EXECUTION_INPUT_HISTORY_EMPTY") { }
        if (!HistoryAggregation.IsValidDeclaration(null, "average", windowMinutesFrom: "lookback", where: "value > 0") ||
            !HistoryAggregation.IsValidDeclaration(60, "average", windowMinutesFrom: "lookback", windowSettingUnit: "h") ||
            HistoryAggregation.IsValidDeclaration(4, "average", windowMinutesFrom: "lookback") || HistoryAggregation.IsValidDeclaration(null, "average") ||
            HistoryAggregation.IsValidDeclaration(60, "average", windowSettingUnit: "min") ||
            HistoryAggregation.IsValidDeclaration(60, "last", where: "value > 0") || HistoryAggregation.IsValidDeclaration(60, "average", where: "value + 1") ||
            HistoryAggregation.IsValidDeclaration(60, "average", where: "other > 0"))
            throw new InvalidOperationException("History declarations must accept a window setting, its unit and a filter only where defined.");
        LogicModuleManifestValidator.Validate(manifest with
        {
            DataRequirements = [input with { WindowMinutes = null, WindowMinutesFrom = "lookback", Where = "value > 0" }]
        });
        // An executable manifest states a window setting's unit and its default as the window (gap 44).
        LogicModuleManifestValidator.Validate(manifest with
        {
            DataRequirements = [input with { WindowMinutes = 360, WindowMinutesFrom = "lookback", WindowSettingUnit = "h" }]
        });
        foreach (var invalid in new[]
        {
            input with { WindowMinutesFrom = "lookback", WindowSettingUnit = "d" },
            input with { WindowSettingUnit = "h" },
            input with { Access = "Current", WindowMinutes = null, Aggregation = null, WindowSettingUnit = "h" }
        })
        {
            try { LogicModuleManifestValidator.Validate(manifest with { DataRequirements = [invalid] }); }
            catch (WellSiteAutoPilotException failure) when (failure.Code == "MODULE_DATA_HISTORY_INVALID") { continue; }
            throw new InvalidOperationException("A window setting unit was accepted where it does not apply.");
        }
        LogicModuleManifestValidator.Validate(manifest with
        {
            DataRequirements = [input with { Access = "Current", WindowMinutes = null, Aggregation = null, Quantity = "UNICO:UMINSPM", RequiredCapability = "engineering.setpoint", MaximumAgeSeconds = null, Required = false }]
        });
        LogicModuleManifestValidator.Validate(manifest with
        {
            DataRequirements = [input with { Access = "Current", WindowMinutes = null, Aggregation = null, CanonicalUnit = null, Values = ["0-Upstroke", "1-Downstroke"] }]
        });
        try
        {
            LogicModuleManifestValidator.Validate(manifest with
            {
                DataRequirements = [input with { Access = "Current", WindowMinutes = null, Aggregation = null, Quantity = "SetPoints:PumpFillage", RequiredCapability = "engineering.setpoint", MaximumAgeSeconds = 900 }]
            });
            throw new InvalidOperationException("A setpoint input declared a maximum age it cannot honour.");
        }
        catch (WellSiteAutoPilotException failure) when (failure.Code == "MODULE_DATA_MAX_AGE_UNVERIFIABLE") { }
        foreach (var bad in new[] { "UNICO:", ":UMINSPM", "A:B:C" })
            try { LogicModuleManifestValidator.Validate(manifest with { DataRequirements = [input with { Access = "Current", WindowMinutes = null, Aggregation = null, Quantity = bad }] }); throw new InvalidOperationException("A malformed quantity was accepted: " + bad); }
            catch (WellSiteAutoPilotException) { }

        // A setpoint declaration has no fixed catalogue: its quantity must be "Group:Element" or "Group#Ordinal:Element",
        // and it must state the unit it expects, since there is no catalogue unit to fall back on.
        LogicModuleManifestValidator.Validate(manifest with
        {
            DataRequirements = [input with { Access = "Current", WindowMinutes = null, Aggregation = null, Quantity = "VSD_SPEED_CFG_2#2:Sec4ScaSpd", RequiredCapability = "engineering.setpoint", MaximumAgeSeconds = null }]
        });
        foreach (var bad in new[] { "PumpFillage", "SetPoints:", ":Element", "SetPoints#01:Element", "1Group:Element" })
            try
            {
                LogicModuleManifestValidator.Validate(manifest with
                {
                    DataRequirements = [input with { Access = "Current", WindowMinutes = null, Aggregation = null, Quantity = bad, RequiredCapability = "engineering.setpoint", MaximumAgeSeconds = null }]
                });
                throw new InvalidOperationException("A malformed setpoint quantity was accepted: " + bad);
            }
            catch (WellSiteAutoPilotException failure) when (failure.Code == "MODULE_DATA_SETPOINT_QUANTITY_INVALID") { }
        try
        {
            LogicModuleManifestValidator.Validate(manifest with
            {
                DataRequirements = [input with { Access = "Current", WindowMinutes = null, Aggregation = null, Quantity = "SetPoints:PumpFillage", CanonicalUnit = null, RequiredCapability = "engineering.setpoint", MaximumAgeSeconds = null }]
            });
            throw new InvalidOperationException("A setpoint input without a declared unit was accepted.");
        }
        catch (WellSiteAutoPilotException failure) when (failure.Code == "MODULE_DATA_SETPOINT_UNIT_REQUIRED") { }

        Reject(Window(samples) with { Truncated = true }, "EXECUTION_INPUT_HISTORY_TRUNCATED");
        Reject(Window([.. samples, Sample(1, 4, "Good") with { Unit = "psi" }]), "EXECUTION_INPUT_UNIT_MISMATCH");

        Reject(Window([samples[0], samples[1]]), "EXECUTION_INPUT_HISTORY_SPARSE");
        Reject(Window([Sample(1, 5, "Good"), Sample(2, 4, "Good"), Sample(3, 3, "Good")]), "EXECUTION_INPUT_HISTORY_COVERAGE_LOW");
        Reject(Window(samples), "EXECUTION_INPUT_HISTORY_SPARSE", minimumSamples: 4);
        Reject(Window(samples), "EXECUTION_INPUT_HISTORY_COVERAGE_LOW", minimumCoveragePercent: 90);
        if (HistoryAggregation.Reduce(Window([samples[0], samples[1]]), "PumpFillage", "max", Now, minimumSamples: 2).Value != 20m)
            throw new InvalidOperationException("A declared lower sample minimum was not honoured.");

        var withBad = new[] { Sample(10, 50, "Good"), Sample(999, 45, "Bad"), Sample(30, 40, "Good"), Sample(20, 10, "Good") };
        var filtered = HistoryAggregation.Reduce(Window(withBad), "PumpFillage", "max", Now);
        if (filtered.Value != 30m || filtered.Quality != "Good" || filtered.History!.SampleCount != 3 || filtered.History.ExcludedSampleCount != 1)
            throw new InvalidOperationException("A bad sample must be left out of the value and counted.");
        Reject(Window([Sample(10, 50, "Good"), Sample(20, 40, "Bad"), Sample(30, 30, "Bad")]), "EXECUTION_INPUT_HISTORY_SPARSE");

        // A value is not carried across bad data: the stretch after a bad sample is neither covered nor averaged.
        var gapped = Window([Sample(50, 55, "Good"), Sample(99, 40, "Bad"), Sample(40, 20, "Good"), Sample(30, 10, "Good")]);
        var carried = HistoryAggregation.Reduce(gapped, "PumpFillage", "average", Now);
        if (carried.History!.CoveredSeconds != 2100 || Math.Round(carried.Value!.Value, 4) != 41.4286m)
            throw new InvalidOperationException("Bad data must not count as covered or be averaged as a steady value.");
        var irregular = new[] { Sample(100, 50, "Good"), Sample(0, 10, "Good"), Sample(0, 9, "Good") };
        if (HistoryAggregation.Reduce(Window(irregular), "PumpFillage", "average", Now).Value is not { } weighted || Math.Round(weighted, 4) != 80m)
            throw new InvalidOperationException("The average must weight each value by how long it held, not count samples.");
        var shuffled = HistoryAggregation.Reduce(Window([irregular[2], irregular[0], irregular[1]]), "PumpFillage", "average", Now);
        if (shuffled.Value != HistoryAggregation.Reduce(Window(irregular), "PumpFillage", "average", Now).Value)
            throw new InvalidOperationException("Reducing the same window twice must give the same value regardless of sample order.");

        PagingChecks();
        if (HistoryAggregation.IsValidDeclaration(60, "average", 0) || HistoryAggregation.IsValidDeclaration(60, "average", null, 101) ||
            HistoryAggregation.IsValidDeclaration(60, "average", HistoryPaging.MaximumSamples + 1) ||
            !HistoryAggregation.IsValidDeclaration(60, "average", 5, 80))
            throw new InvalidOperationException("The history minimums are not validated as declared.");
        Console.WriteLine("History input contract and aggregation checks passed.");
    }

    private static void PagingChecks()
    {
        var request = new HistoricalReadRequest("1", "PumpFillage", Now.AddHours(-1), Now);
        var starts = new List<DateTimeOffset>();
        var all = Enumerable.Range(0, 6).Select(index => Sample(index, 55 - index * 5, "Good")).ToArray();
        var merged = HistoryPaging.ReadAsync(request, page =>
        {
            starts.Add(page.StartUtc);
            var take = all.Where(sample => sample.TimestampUtc >= page.StartUtc).Take(2).ToArray();
            var more = all.Count(sample => sample.TimestampUtc >= page.StartUtc) > 2;
            return Task.FromResult(Window(take) with
            {
                StartUtc = page.StartUtc, Truncated = more, NextStartUtc = more ? take[^1].TimestampUtc.AddSeconds(1) : null
            });
        }).GetAwaiter().GetResult();
        if (merged.Samples.Count != 6 || merged.Truncated || merged.StartUtc != request.StartUtc || starts.Count != 3 ||
            merged.Samples.Select(sample => sample.TimestampUtc).Distinct().Count() != 6)
            throw new InvalidOperationException("Pages were not followed to a complete, duplicate-free window.");

        var endless = HistoryPaging.ReadAsync(request, page => Task.FromResult(Window([Sample(1, 55, "Good")]) with
            { StartUtc = page.StartUtc, Truncated = true, NextStartUtc = page.StartUtc.AddSeconds(1) })).GetAwaiter().GetResult();
        if (!endless.Truncated || endless.Samples.Count != HistoryPaging.MaximumPages)
            throw new InvalidOperationException("The page cap must stop paging and report the window as truncated.");

        var stuck = HistoryPaging.ReadAsync(request, page => Task.FromResult(Window([Sample(1, 55, "Good")]) with
            { StartUtc = page.StartUtc, Truncated = true, NextStartUtc = page.StartUtc })).GetAwaiter().GetResult();
        var noCursor = HistoryPaging.ReadAsync(request, page => Task.FromResult(Window([Sample(1, 55, "Good")]) with
            { StartUtc = page.StartUtc, Truncated = true })).GetAwaiter().GetResult();
        if (!stuck.Truncated || stuck.Samples.Count != 1 || !noCursor.Truncated || noCursor.Samples.Count != 1)
            throw new InvalidOperationException("A truncated page without a forward cursor must end paging as truncated.");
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

    private static void ExpectWhere(EngineeringValue[] samples, string aggregation, string where, decimal value)
    {
        var result = HistoryAggregation.Reduce(Window(samples), "PumpFillage", aggregation, Now, where: where);
        if (result.Value != value) throw new InvalidOperationException("A filter must apply before " + aggregation + ": " + result.Value);
    }

    private static void Reject(HistoricalReadResult window, string code, int? minimumSamples = null, int? minimumCoveragePercent = null)
    {
        try { HistoryAggregation.Reduce(window, "PumpFillage", "last", Now, minimumSamples, minimumCoveragePercent); }
        catch (WellSiteAutoPilotException failure) when (failure.Code == code) { return; }
        throw new InvalidOperationException("The window was not refused with " + code);
    }
}
