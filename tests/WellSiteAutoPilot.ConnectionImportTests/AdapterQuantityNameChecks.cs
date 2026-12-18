using System.Diagnostics;
using WellSiteAutoPilot.Integration.Contracts.Providers;

/// <summary>
/// Reading families: an adapter that serves readings by name (any point a facility names, any field of a daily record, the count
/// of one alarm type) declares a whole-name pattern on one read, instead of shared code knowing each provider's naming rules.
/// These checks use a made-up provider, so nothing here depends on how CygNet or ForeSite happen to name things.
/// </summary>
internal static class AdapterQuantityNameChecks
{
    private const string Kind = "fakeplant.unit";

    public static void Run()
    {
        Matching();
        PlatformPatternsAgreeWithTheirGrammars();
        DescriptionProblems();
        RulesFromFamilies();
    }

    // A pattern matches the whole name, as Python's fullmatch would, and a bad or slow pattern serves nothing.
    private static void Matching()
    {
        Check(AdapterQuantityNames.Matches("[A-Z]+", "ABC") && !AdapterQuantityNames.Matches("[A-Z]+", "ABC1") &&
              !AdapterQuantityNames.Matches("[A-Z]+", "1ABC") && !AdapterQuantityNames.Matches("[A-Z]+", "ABC\n"),
            "A pattern must match the whole name, not a part of it.");
        Check(AdapterQuantityNames.Matches("a|ab", "ab"), "An alternation must match the whole name when any branch does.");
        Check(!AdapterQuantityNames.Matches("[A-Z", "A") && !AdapterQuantityNames.IsValidPattern("[A-Z") &&
              !AdapterQuantityNames.IsValidPattern("") && !AdapterQuantityNames.IsValidPattern(null) &&
              !AdapterQuantityNames.IsValidPattern(new string('a', AdapterQuantityNames.MaximumPatternLength + 1)) &&
              !AdapterQuantityNames.IsValidPattern("a)|(b"),
            "An empty, too long or broken pattern must be refused, including one that only compiles once anchored.");
        Check(!AdapterQuantityNames.Matches("[a-z]+", null) && !AdapterQuantityNames.Matches("[a-z]+", "") &&
              !AdapterQuantityNames.Matches("[a-z]+", new string('a', AdapterQuantityNames.MaximumQuantityLength + 1)),
            "An empty or too long name is never served.");
        var clock = Stopwatch.StartNew();
        Check(!AdapterQuantityNames.Matches("(a+)+b", new string('a', AdapterQuantityNames.MaximumQuantityLength)),
            "A name a pattern cannot settle in time is not served.");
        Check(clock.Elapsed < TimeSpan.FromSeconds(5), "A slow pattern must give up within its time limit.");
        Check(AdapterQuantityNames.Serves([new("engineering.current", "[A-Z]+")], "engineering.current", "ABC") &&
              !AdapterQuantityNames.Serves([new("engineering.history", "[A-Z]+")], "engineering.current", "ABC") &&
              !AdapterQuantityNames.Serves(null, "engineering.current", "ABC"),
            "A family serves names for its own capability only.");
    }

    // The adapters declare these patterns; their own read-time checks use the grammars. Both must give the same answer.
    private static void PlatformPatternsAgreeWithTheirGrammars()
    {
        string[] probes =
        [
            "", "A", "a", "_A", "1A", "A1", "A_1", "Id", "id", "IdX", "WellId", "WellIdX", "XWellId", "Well-Id", "A B", "Ä",
            new string('A', 31), new string('A', 32), new string('A', 33), new string('A', 64), new string('A', 65),
            "ActiveAlarmCount", "ActiveAlarmCount:", "ActiveAlarmCount:0", "ActiveAlarmCount:01", "ActiveAlarmCount:1",
            "ActiveAlarmCount:123456789", "ActiveAlarmCount:1234567890", "ActiveAlarmCount:-1", "ActiveAlarmCount:1x",
            "activealarmcount", "ActiveAlarmCount:999999999", "PRCASXIN", "RRLPFILAVG", "cygnet.udc.PRCASXIN"
        ];
        foreach (var probe in probes)
        {
            Check(AdapterQuantityNames.Matches(ForeSiteDailyAverageContract.QuantityPattern, probe) ==
                  ForeSiteDailyAverageContract.IsObservableQuantityName(probe),
                $"The daily field pattern and the daily field grammar disagree on '{probe}'.");
            Check((probe == ForeSiteAlarmContract.CountQuantity || AdapterQuantityNames.Matches(ForeSiteAlarmContract.TypeCountPattern, probe)) ==
                  ForeSiteAlarmContract.TryParseCount(probe, out _),
                $"The alarm count pattern and the alarm count grammar disagree on '{probe}'.");
            Check(AdapterQuantityNames.Matches(AdapterReadRules.PointNamePattern, probe) == AdapterReadRules.IsPointName(probe),
                $"The point name pattern and the point name grammar disagree on '{probe}'.");
        }
    }

    private static void DescriptionProblems()
    {
        Check(AdapterDescriptionCheck.Problems(Plant).Count == 0,
            "A well-formed description with reading families was refused: " + string.Join(" ", AdapterDescriptionCheck.Problems(Plant)));
        Refused(Family("current.bad", "Tag1", "engineering.current", "[A-Z"), "not a valid pattern");
        Refused(Family("current.example", "tag1", "engineering.current", "[A-Z][A-Za-z0-9]*"), "example the pattern matches");
        Refused(Family("setpoint.any", "SetPoints:Speed", AdapterReadRules.EngineeringSetpointCapability, "SetPoints:[A-Za-z]+"),
            "only a scalar");
        Refused(Family("current.rod", "Tag1", "engineering.current", "[A-Z][A-Za-z0-9]*") with { AppliesTo = ["rod"] },
            "classes apply to one named reading only");
        // A family's example may be one of the named readings, even one limited to some classes, without disagreeing with it.
        var limited = Plant with
        {
            Operations = [.. Plant.Operations!, Read("current.level-rod", "Level", "engineering.current") with { AppliesTo = ["rod"] }],
            AssetTypes = [new AdapterAssetType(Kind, AdapterAssetNoun.Well, new AdapterAssetClassification("lift", "Lift type", [new AdapterAssetClass("rod", "Rod pump")]))],
            GroupingFields = [new DiscoveryField("lift", "Lift type")]
        };
        var sharedExample = limited with
        {
            Operations = [.. limited.Operations!.Where(operation => operation.Key is not ("current.tag" or "current.level")),
                Family("current.tag", "Level", "engineering.current", "[A-Z][A-Za-z0-9]*")]
        };
        Check(AdapterDescriptionCheck.Problems(sharedExample).Count == 0,
            "A family whose example is a named reading was refused: " + string.Join(" ", AdapterDescriptionCheck.Problems(sharedExample)));
    }

    // The rule a descriptor implies keeps families apart from named readings: a family's example is not offered as a reading.
    private static void RulesFromFamilies()
    {
        var rule = AdapterReadRule.FromDescriptor(Plant, Kind)!;
        Check(rule.CurrentQuantities.SetEquals(["Level"]) && rule.HistoryQuantities!.Count == 0 &&
              rule.DailyQuantities!.SetEquals(["Yesterday"]) && rule.AlarmQuantities!.SetEquals(["Alarms"]),
            "A family's example must not be listed as a named reading.");
        Check(rule.ServesNamedPoints && rule.ServesNamedPoint("Pump7", null) && rule.ServesNamedPoint("Pump7", "engineering.current") &&
              !rule.ServesNamedPoint("pump7", null) && !rule.ServesNamedPoint("Pump7", AdapterReadRules.EngineeringDailyCapability) &&
              rule.AllowsCurrentRead("Pump7", null, null) && rule.AllowsCurrentRead("Level", null, null),
            "A current family must serve any name it matches, and named readings stay served.");
        Check(rule.AllowsHistoryRead("Pump7") && !rule.AllowsHistoryRead("pump7") && !rule.CurrentValuesOnly,
            "A history family must serve any name it matches.");
        Check(rule.ServesDaily("Yesterday", AdapterReadRules.EngineeringDailyCapability) &&
              rule.ServesDaily("RunHours", AdapterReadRules.EngineeringDailyCapability) &&
              !rule.ServesDaily("run_hours", AdapterReadRules.EngineeringDailyCapability) && rule.ServesDailyQuantities,
            "A daily family must serve any field it matches, beside the named daily readings.");
        Check(rule.ServesAlarmCount("Alarms", AdapterReadRules.EngineeringAlarmCapability) &&
              rule.ServesAlarmCount("Alarms.High", AdapterReadRules.EngineeringAlarmCapability) &&
              !rule.ServesAlarmCount("Alarms.", AdapterReadRules.EngineeringAlarmCapability) &&
              !rule.ServesAlarmCount("Alarms", AdapterReadRules.EngineeringCurrentCapability),
            "An alarm family must serve the counts it matches and the named count, with the alarm capability only.");
        // A family is part of what the adapter says it reads, so changing one changes the description's fingerprint.
        Check(AdapterDescriptionFingerprint.Of(Plant) != AdapterDescriptionFingerprint.Of(Plant with
              {
                  Operations = [.. Plant.Operations!.Select(item => item.QuantityPattern is null ? item : item with { QuantityPattern = item.QuantityPattern + "?" })]
              }) &&
              AdapterDescriptionFingerprint.Of(Plant) != AdapterDescriptionFingerprint.Of(Plant with
              {
                  Operations = [.. Plant.Operations!.Select(item => item with { QuantityPattern = null })]
              }),
            "Changing or dropping a reading family must change the description's fingerprint.");
        var plain = AdapterReadRule.FromDescriptor(Plant with { Operations = [Read("current.level", "Level", "engineering.current")] }, Kind)!;
        Check(!plain.ServesNamedPoints && !plain.ServesNamedPoint("Pump7", null) && !plain.AllowsCurrentRead("Pump7", null, null) &&
              plain.CurrentValuesOnly && !plain.ServesDaily("Yesterday", AdapterReadRules.EngineeringDailyCapability) &&
              !plain.ServesAlarmCount("Alarms", AdapterReadRules.EngineeringAlarmCapability),
            "An adapter that declares no families serves only its named readings.");
    }

    private static readonly AdapterDescriptor Plant = new(
        "fakeplant", "Fake plant", "A test-only adapter that serves readings by name.", 1, [],
        [new ProviderCapability(ProviderCapabilityKind.CurrentData, "Current values"),
            new ProviderCapability(ProviderCapabilityKind.HistoricalData, "History")],
        Operations:
        [
            Read("current.level", "Level", "engineering.current"),
            Family("current.tag", "Tag1", "engineering.current", "[A-Z][A-Za-z0-9]*"),
            HistoricalReadLimits.Operation("history.tag", "Tag1", Kind, 6, "UTC", "Source quality") with { QuantityPattern = "[A-Z][A-Za-z0-9]*" },
            Read("daily.yesterday", "Yesterday", AdapterReadRules.EngineeringDailyCapability),
            Family("daily.field", "RunHours", AdapterReadRules.EngineeringDailyCapability, "[A-Z][A-Za-z]*"),
            Read("alarm.count", "Alarms", AdapterReadRules.EngineeringAlarmCapability),
            Family("alarm.count-of-level", "Alarms.High", AdapterReadRules.EngineeringAlarmCapability, "Alarms[.][A-Z][a-z]+")
        ],
        AssetTypes: [new AdapterAssetType(Kind, AdapterAssetNoun.Well)]);

    private static AdapterOperationDescriptor Read(string key, string quantity, string capability) =>
        EngineeringOperationSchemas.Current(key, quantity, "Test read.", quantity, Kind, null, "UTC", "Source quality", 6) with { CapabilityId = capability };

    private static AdapterOperationDescriptor Family(string key, string example, string capability, string pattern) =>
        Read(key, example, capability) with { QuantityPattern = pattern };

    private static void Refused(AdapterOperationDescriptor extra, string reason)
    {
        var problems = AdapterDescriptionCheck.Problems(Plant with { Operations = [.. Plant.Operations!, extra] });
        Check(problems.Any(problem => problem.Contains(reason, StringComparison.Ordinal)),
            $"Expected a description problem mentioning \"{reason}\"; got: " + (problems.Count == 0 ? "none" : string.Join(" | ", problems)));
    }

    private static void Check(bool valid, string message) { if (!valid) throw new InvalidOperationException(message); }
}
