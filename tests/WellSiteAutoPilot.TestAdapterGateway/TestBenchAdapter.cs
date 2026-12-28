using WellSiteAutoPilot.Failures;
using WellSiteAutoPilot.Integration.Contracts.Providers;
using WellSiteAutoPilot.IntegrationGateway.Adapters;

namespace WellSiteAutoPilot.TestAdapterGateway;

/// <summary>
/// A made-up provider for CI: a test bench of compressors and tanks. It shares nothing with the shipped adapters on purpose:
/// its own key, settings, asset types and nouns, a classification (how a compressor is driven) with a reading that applies to
/// one class only, a family of readings named by tag, a history read, an attribute of its own (the compressor's control panel
/// model, read as text), and its own codes for a reading it has no value for or does not serve, declared with their meaning. Every answer is fixed, so a check can say exactly
/// what authoring, preview, packaging and execution must report. CI only; it is never installed.
/// </summary>
public static class TestBenchAdapter
{
    public const string Key = "testbench";
    public const string BenchSetting = "bench";
    public const string CompressorKind = "testbench.compressor";
    public const string TankKind = "testbench.tank";
    public const string DriveAttribute = "drive";
    public const string PanelAttribute = "PanelModel";
    public const string ActingAs = "testbench-reader";

    /// <summary>The bench a connection names when it should not answer, so CI sees an unreachable test too.</summary>
    public const string OfflineBench = "offline";

    private const int ReadTimeoutSeconds = 5;
    private const string TimestampSemantics = "Bench clock in UTC at the moment of the read.";
    private const string QualitySemantics = "Every bench reading is Good; a reading the bench has no value for is refused as empty.";

    /// <summary>The bench serves this reading for the object but has no value for it now. Declared as "no value".</summary>
    public const string EmptyCode = "TESTBENCH_READING_EMPTY";

    /// <summary>The bench does not serve this reading for the object at all. Declared as "not served".</summary>
    public const string UnknownCode = "TESTBENCH_READING_UNKNOWN";

    /// <summary>What the bench holds: id, name, asset type and the facts discovery reports.</summary>
    private static readonly (string Id, string Name, string Kind, Dictionary<string, string> Facts)[] Objects =
    [
        ("CMP-1", "Gas compressor 1", CompressorKind, new() { ["area"] = "North", [DriveAttribute] = "gas" }),
        ("CMP-2", "Electric compressor 2", CompressorKind, new() { ["area"] = "North", [DriveAttribute] = "electric" }),
        ("TNK-1", "Tank 1", TankKind, new() { ["area"] = "South" })
    ];

    /// <summary>Fixed current values by object and reading. A tag is any name the tag family matches.</summary>
    private static readonly Dictionary<(string Id, string Quantity), (decimal Value, string Unit)> Values = new()
    {
        [("CMP-1", "SuctionPressure")] = (85m, "psi"),
        [("CMP-1", "DischargePressure")] = (310m, "psi"),
        [("CMP-2", "SuctionPressure")] = (40m, "psi"),
        [("CMP-2", "MotorTemperature")] = (210m, "degF"),
        [("TNK-1", "TankLevel")] = (12.5m, "ft"),
        [("CMP-1", "RUN_HOURS")] = (1200m, "h"),
        [("CMP-2", "RUN_HOURS")] = (300m, "h")
    };

    /// <summary>The control panel model of each compressor, served as the bench's own asset attribute.</summary>
    private static readonly Dictionary<string, string> Panels = new() { ["CMP-1"] = "PLC-A", ["CMP-2"] = "PLC-B" };

    /// <summary>Readings the bench serves for an object but has no value for: the electric compressor's discharge gauge is out.</summary>
    private static readonly HashSet<(string Id, string Quantity)> Empty = [("CMP-2", "DischargePressure")];

    /// <summary>
    /// What the bench itself says when it has no value, so CI sees a provider's own words reach the author beside the code
    /// (ADR-014). The line break and the bidirectional override are there on purpose: the platform must clean them out.
    /// </summary>
    public const string EmptyMessage = "Discharge gauge on CMP-2 is out of service.\r\nReplace the transmitter.\u202E";

    /// <summary>The message as the author must see it: one line, nothing invisible.</summary>
    public const string EmptyMessageShown = "Discharge gauge on CMP-2 is out of service. Replace the transmitter.";

    public static AdapterDescriptor Descriptor { get; } = new(
        Key, "Test bench",
        "A made-up provider that CI uses to prove a new adapter works end to end. It holds two compressors and a tank.",
        1,
        [new AdapterSettingField(BenchSetting, "Bench", "Which bench to read, for example north.", AdapterSettingKind.Text, true, 32,
            HasSuggestions: true)],
        [
            new ProviderCapability(ProviderCapabilityKind.AssetDiscovery, "Bench equipment"),
            new ProviderCapability(ProviderCapabilityKind.CurrentData, "Current bench readings"),
            new ProviderCapability(ProviderCapabilityKind.HistoricalData, "Bench reading history"),
            new ProviderCapability(ProviderCapabilityKind.ConfigurationData, "Bench equipment details")
        ],
        [new DiscoveryField("area", "Area", "No area"), new DiscoveryField(DriveAttribute, "Drive", "No drive")],
        Operations:
        [
            Current("current.suctionpressure", "Suction pressure", "Pressure at the compressor inlet.", "SuctionPressure",
                CompressorKind, "psi"),
            Current("current.dischargepressure", "Discharge pressure", "Pressure at the compressor outlet.", "DischargePressure",
                CompressorKind, "psi"),
            Current("current.motortemperature", "Motor temperature", "Winding temperature of an electric compressor's motor.",
                "MotorTemperature", CompressorKind, "degF") with { AppliesTo = ["electric"] },
            Current("current.tanklevel", "Tank level", "Liquid level in the tank.", "TankLevel", TankKind, "ft"),
            Current("current.tag", "Any bench tag", "Current value of any tag the compressor names.", "RUN_HOURS", CompressorKind, null)
                with { QuantityPattern = AdapterReadRules.PointNamePattern },
            new AdapterOperationDescriptor("attribute.panelmodel", "Control panel model",
                "The model of the panel that controls the compressor; a module lists the models it handles.",
                ProviderCapabilityKind.ConfigurationData, AdapterReadRules.AssetAttributeCapability, "1.0",
                EngineeringOperationSchemas.CurrentRequest, EngineeringOperationSchemas.CurrentResponse, TimestampSemantics,
                QualitySemantics, new(1, MeasurementPayloadLimits.MaximumValueBytes, MeasurementPayloadLimits.MaximumReplyBytes,
                    ReadTimeoutSeconds), PanelAttribute, CompressorKind, ValueExamples: ["PLC-A", "PLC-B"])
            {
                Documentation = AdapterReferenceExamples.Attribute("CMP-1", PanelAttribute, "PLC-A", "testbench:CMP-1", "Good", null)
            },
            HistoricalReadLimits.Operation("history.suctionpressure", "SuctionPressure", CompressorKind, ReadTimeoutSeconds,
                TimestampSemantics, QualitySemantics) with
            { Documentation = AdapterReferenceExamples.History("CMP-1", "SuctionPressure", "psi", "testbench:CMP-1", "Good") }
        ],
        OperationGroups:
        [
            new("bench-readings", "Bench readings", "Current values the bench reports for its equipment.", "1.0",
                ["current.suctionpressure", "current.dischargepressure", "current.motortemperature", "current.tanklevel", "current.tag"]),
            new("bench-trends", "Bench trends", "Raw history of compressor suction pressure.", "1.0", ["history.suctionpressure"]),
            new("bench-details", "Bench equipment details", "Facts the bench records about its compressors.", "1.0", ["attribute.panelmodel"])
        ],
        AssetNoun: new AdapterAssetNoun("unit", "units"),
        AssetTypes:
        [
            new AdapterAssetType(CompressorKind, new AdapterAssetNoun("compressor", "compressors"),
                new AdapterAssetClassification(DriveAttribute, "Drive",
                    [new AdapterAssetClass("gas", "Gas engine"), new AdapterAssetClass("electric", "Electric motor")])),
            new AdapterAssetType(TankKind, new AdapterAssetNoun("tank", "tanks"))
        ],
        ReadFailures:
        [
            new AdapterReadFailure(EmptyCode, AdapterReadFailureMeaning.NoValue),
            new AdapterReadFailure(UnknownCode, AdapterReadFailureMeaning.NotServed)
        ]);

    /// <summary>The registration a host adds to the Gateway's services.</summary>
    public static AdapterRegistration Registration() =>
        RegisteredHistoryReads.Register(Descriptor, (request, _, _) => Task.FromResult(History(request))) with
        {
            Current = (request, _, _) => ValueTask.FromResult(Read(request)),
            Test = (settings, _, _) => Task.FromResult(Test(settings)),
            Discover = (settings, _, _) => Task.FromResult(Discover(settings)),
            SuggestSetting = field => field == BenchSetting
                ? [new AdapterSettingSuggestion("north", "North bench"), new AdapterSettingSuggestion("south", "South bench")]
                : null
        };

    private static AdapterOperationDescriptor Current(string key, string name, string description, string quantity, string kind,
        string? unit) =>
        EngineeringOperationSchemas.Current(key, name, description, quantity, kind, unit, TimestampSemantics, QualitySemantics,
            ReadTimeoutSeconds) with
        { Documentation = AdapterReferenceExamples.Current("CMP-1", quantity, unit ?? "h", "testbench:CMP-1", "Good", null) };

    private static AdapterTestResult Test(IReadOnlyDictionary<string, string?> settings) =>
        settings[BenchSetting] == OfflineBench
            ? new AdapterTestResult(AdapterTestOutcomes.Unreachable, "The offline bench does not answer.", null)
            : new AdapterTestResult(AdapterTestOutcomes.Healthy, $"Reached the {settings[BenchSetting]} bench.", ActingAs);

    private static DiscoveryResult Discover(IReadOnlyDictionary<string, string?> settings) =>
        settings[BenchSetting] == OfflineBench
            ? new DiscoveryResult(false, [], ["The offline bench does not answer."], null)
            : new DiscoveryResult(true, [.. Objects.Select(item => new DiscoveredAsset(item.Id, item.Name, item.Kind, null, item.Facts))], [], ActingAs);

    private static EngineeringValue Read(ConnectionMeasurementRequest request)
    {
        if (request.Capability == AdapterReadRules.AssetAttributeCapability)
        {
            if (request.Quantity != PanelAttribute || !Panels.TryGetValue(request.ExternalId, out var panel))
                throw new WellSiteAutoPilotException(UnknownCode, FailureKind.DependencyUnavailable,
                    $"The bench has no {request.Quantity} attribute for {request.ExternalId}.");
            var read = DateTimeOffset.UtcNow;
            return new(request.Quantity, null, string.Empty, read, "Good", "testbench:" + request.ExternalId, read) { Text = panel };
        }
        if (Empty.Contains((request.ExternalId, request.Quantity)))
            throw new WellSiteAutoPilotException(EmptyCode, FailureKind.DependencyUnavailable,
                $"The bench has no {request.Quantity} value for {request.ExternalId} right now.") { ProviderMessage = EmptyMessage };
        if (!Values.TryGetValue((request.ExternalId, request.Quantity), out var reading))
            throw new WellSiteAutoPilotException(UnknownCode, FailureKind.DependencyUnavailable,
                $"The bench has no {request.Quantity} reading for {request.ExternalId}.");
        var now = DateTimeOffset.UtcNow;
        return new(request.Quantity, reading.Value, reading.Unit, now, "Good", "testbench:" + request.ExternalId, now);
    }

    /// <summary>One sample a minute over the window, each the current value, oldest first, up to the request's limit.</summary>
    private static HistoricalReadResult History(ConnectionHistoryRequest request)
    {
        var read = request.Read;
        if (!Values.TryGetValue((read.AssetExternalId, read.Quantity), out var reading))
            throw new WellSiteAutoPilotException(UnknownCode, FailureKind.DependencyUnavailable,
                $"The bench has no {read.Quantity} history for {read.AssetExternalId}.");
        var startTicks = read.StartUtc.UtcTicks;
        var first = new DateTimeOffset(startTicks - startTicks % TimeSpan.TicksPerMinute, TimeSpan.Zero);
        if (first < read.StartUtc) first = first.AddMinutes(1);
        var samples = new List<EngineeringValue>();
        var retrieved = DateTimeOffset.UtcNow;
        for (var at = first; at < read.EndUtc && samples.Count < read.MaximumSamples; at = at.AddMinutes(1))
            samples.Add(new(read.Quantity, reading.Value, reading.Unit, at, "Good", "testbench:" + read.AssetExternalId, retrieved));
        var truncated = samples.Count == read.MaximumSamples && samples[^1].TimestampUtc.AddMinutes(1) < read.EndUtc;
        return new(read.Quantity, "testbench", read.AssetExternalId, "Raw", read.StartUtc, read.EndUtc, samples, truncated, [],
            truncated ? samples[^1].TimestampUtc.AddMinutes(1) : null);
    }
}
