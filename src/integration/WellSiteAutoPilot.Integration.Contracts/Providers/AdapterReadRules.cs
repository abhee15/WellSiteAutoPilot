namespace WellSiteAutoPilot.Integration.Contracts.Providers;

/// <summary>
/// What an adapter lets the Server read directly from one imported source object: the resource kind its discovery
/// reports, the scalar current quantities it can serve, any structured current reads and the quantities its history reader serves. The Server asks here instead
/// of knowing each adapter.
/// </summary>
public sealed record AdapterReadRule(
    string AdapterKey,
    string ResourceKind,
    IReadOnlySet<string> CurrentQuantities,
    IReadOnlyList<StructuredCurrentRead>? StructuredCurrentReads = null,
    bool ServesDailyQuantities = false,
    IReadOnlySet<string>? HistoryQuantities = null,
    IReadOnlySet<string>? WellTestQuantities = null,
    IReadOnlySet<string>? SetpointQuantities = null,
    bool ServesAlarmCounts = false,
    bool ServesNamedPoints = false)
{
    /// <summary>
    /// True when this adapter reads any point the provider names, as the current value of that point. The name is the provider's
    /// own (for CygNet, a UDC); whether the point exists on an asset, its unit and its freshness are found when it is read.
    /// </summary>
    public bool ServesNamedPoint(string? quantity, string? requiredCapability) =>
        ServesNamedPoints && requiredCapability is null or AdapterReadRules.EngineeringCurrentCapability && AdapterReadRules.IsPointName(quantity);

    /// <summary>True when this adapter serves the count of its active alarms, for the whole well or one alarm type.</summary>
    public bool ServesAlarmCount(string? quantity, string? requiredCapability) =>
        ServesAlarmCounts && requiredCapability == AdapterReadRules.EngineeringAlarmCapability &&
        ForeSiteAlarmContract.TryParseCount(quantity, out _);
    /// <summary>True when this adapter's history reader serves this quantity as a window a module may reduce to one number.</summary>
    /// The rule an adapter's own descriptor implies: what it declares it reads, and no more. Null when it declares no
    /// current reads on exactly one resource kind, so such an adapter can never be authored against.
    /// </summary>
    public static AdapterReadRule? FromDescriptor(AdapterDescriptor? descriptor)
    {
        var reads = descriptor?.ReadOperations().Where(operation => operation.ResourceKind is not null && operation.Quantity is not null).ToArray() ?? [];
        var kinds = reads.Where(operation => operation.Capability == ProviderCapabilityKind.CurrentData)
            .Select(operation => operation.ResourceKind!).Distinct(StringComparer.Ordinal).ToArray();
        if (kinds.Length != 1) return null;
        reads = [.. reads.Where(operation => operation.ResourceKind == kinds[0])];
        HashSet<string> Quantities(string capability) => reads
            .Where(operation => operation.CapabilityId == capability).Select(operation => operation.Quantity!).ToHashSet(StringComparer.Ordinal);
        return new(descriptor!.Key, kinds[0], Quantities(AdapterReadRules.EngineeringCurrentCapability),
            [.. reads.Where(operation => operation.CapabilityId == AdapterReadRules.StructuredCurrentCapability && operation.StructuredSchemaId is not null)
                .Select(operation => new StructuredCurrentRead(operation.Quantity!, operation.CapabilityId, operation.StructuredSchemaId!))],
            ServesDailyQuantities: reads.Any(operation => operation.CapabilityId == AdapterReadRules.EngineeringDailyCapability),
            HistoryQuantities: Quantities(AdapterReadRules.EngineeringHistoryCapability),
            WellTestQuantities: Quantities(AdapterReadRules.EngineeringWellTestCapability),
            SetpointQuantities: Quantities(AdapterReadRules.EngineeringSetpointCapability),
            ServesAlarmCounts: reads.Any(operation => operation.CapabilityId == AdapterReadRules.EngineeringAlarmCapability));
    }

    /// <summary>True when this adapter's history reader serves this quantity as a window a module may reduce to one number.</summary>
    public bool AllowsHistoryRead(string? quantity) =>
        quantity is not null && (HistoryQuantities?.Contains(quantity) == true || ServesNamedPoints && AdapterReadRules.IsPointName(quantity));

    /// <summary>True when the adapter serves neither history nor daily quantities, so a module can only read its current values.</summary>
    public bool CurrentValuesOnly => HistoryQuantities is not { Count: > 0 } && !ServesDailyQuantities && !ServesNamedPoints;

    /// <summary>
    /// A V2 contract declares a scalar current reading as the registry's own <c>engineering.current</c> capability with a
    /// number schema. Authoring uses this type-aware check; <see cref="AllowsCurrentRead"/> (which has only the schema
    /// identity) accepts the same declaration, so the caller that holds the schema must also require a numeric root.
    /// </summary>
    public bool AllowsScalarCurrentDeclaration(string? quantity, string? requiredCapability, string? schemaType) =>
        quantity is not null && schemaType == "number" && (
            requiredCapability == AdapterReadRules.EngineeringCurrentCapability && CurrentQuantities.Contains(quantity) ||
            ServesNamedPoint(quantity, requiredCapability) || ServesDaily(quantity, requiredCapability) || ServesWellTest(quantity, requiredCapability) ||
            ServesWellTestValid(quantity, requiredCapability) ||
            ServesSetpoint(quantity, requiredCapability) || ServesAlarmCount(quantity, requiredCapability));

    /// <summary>
    /// True when this adapter serves the provider's own daily field (any identifier-shaped name from its daily record)
    /// as "the latest completed production day". The field list is the provider's, discovered per well, not registered here.
    /// </summary>
    public bool ServesDaily(string? quantity, string? requiredCapability) =>
        ServesDailyQuantities && requiredCapability == AdapterReadRules.EngineeringDailyCapability &&
        ForeSiteDailyAverageContract.IsObservableQuantityName(quantity);

    /// <summary>True when this adapter serves this numeric field of the provider's latest reported well test.</summary>
    public bool ServesWellTest(string? quantity, string? requiredCapability) =>
        requiredCapability == AdapterReadRules.EngineeringWellTestCapability && quantity is not null &&
        WellTestQuantities?.Contains(quantity) == true;

    /// <summary>True when this adapter serves this numeric field of the provider's latest *valid* reported well test (see <see cref="AdapterReadRules.EngineeringWellTestValidCapability"/>).</summary>
    public bool ServesWellTestValid(string? quantity, string? requiredCapability) =>
        requiredCapability == AdapterReadRules.EngineeringWellTestValidCapability && quantity is not null &&
        WellTestQuantities?.Contains(quantity) == true;

    /// <summary>True when this adapter serves this controller setpoint's configured value; a controller may serve more elements than listed.</summary>
    public bool ServesSetpoint(string? quantity, string? requiredCapability) =>
        requiredCapability == AdapterReadRules.EngineeringSetpointCapability && quantity is not null &&
        SetpointQuantities?.Contains(quantity) == true;

    /// <summary>True when a current read of this quantity, with this capability and schema, is one the adapter serves.</summary>
    public bool AllowsCurrentRead(string? quantity, string? requiredCapability, string? schemaId) =>
        quantity is not null && (
            requiredCapability is null && schemaId is null && CurrentQuantities.Contains(quantity) ||
            ServesNamedPoint(quantity, requiredCapability) && (requiredCapability is null) == (schemaId is null) ||
            // A V2 scalar: the registry's own capability with the module's own schema identity. Callers that know the
            // declared schema must also require a numeric root type (see AllowsScalarCurrentDeclaration).
            requiredCapability == AdapterReadRules.EngineeringCurrentCapability && schemaId is not null &&
                CurrentQuantities.Contains(quantity) ||
            // A daily, well-test or setpoint value is served by its capability alone: a V2 module adds a schema, a rules module declares none.
            ServesDaily(quantity, requiredCapability) || ServesWellTest(quantity, requiredCapability) ||
            ServesWellTestValid(quantity, requiredCapability) ||
            ServesSetpoint(quantity, requiredCapability) || ServesAlarmCount(quantity, requiredCapability) ||
            StructuredCurrentReads?.Any(read => read.Quantity == quantity && read.RequiredCapability == requiredCapability &&
                                                read.SchemaId == schemaId) == true);
}

/// <summary>A structured (non-scalar) current read an adapter serves: the quantity, the capability it needs and its schema.</summary>
public sealed record StructuredCurrentRead(string Quantity, string RequiredCapability, string SchemaId);

/// <summary>The adapters that can serve direct current reads for saved connections.</summary>
public static class AdapterReadRules
{
    public const string StructuredCurrentCapability = "structured.current";
    public const string EngineeringCurrentCapability = "engineering.current";

    /// <summary>A number from the provider's latest completed production-day record (for example yesterday's total).</summary>
    public const string EngineeringDailyCapability = "engineering.daily";

    /// <summary>A number from the provider's latest reported well test; a rejected or invalid test is refused when it is read.</summary>
    public const string EngineeringWellTestCapability = "engineering.welltest";

    /// <summary>
    /// A number from the provider's latest *valid* reported well test. "Valid" is ForeSite's own base rule for
    /// <c>WellTests/LatestValidWellTest</c> without its optional tuning-status overlay: SPTCode is AllocatableTest or
    /// RepresentativeTest, the sample date is on or after the well's current production-start date, and the record is a
    /// WellTest (not a FluidLevelTest). ForeSite applies an additional "tuning succeeded" requirement for well types
    /// that can tune (RRL, ESP) when a caller opts in with a checkStatus flag; this adapter does not opt in, so a test
    /// can be "valid" here even if the well's tuning has not (yet) succeeded. When no test satisfies the rule, the read
    /// behaves like no reported test (<c>EXECUTION_INPUT_WELL_TEST_MISSING</c>), not an error.
    /// </summary>
    public const string EngineeringWellTestValidCapability = "engineering.welltest-valid";

    /// <summary>A controller setpoint's configured value (what the controller is set to, not a measurement), stamped at the read.</summary>
    public const string EngineeringSetpointCapability = "engineering.setpoint";

    /// <summary>A draft input that reduces a window of one provider quantity to a number; an executable rules module declares none.</summary>
    public const string EngineeringHistoryCapability = "engineering.history";

    /// <summary>How many alarms the provider reports active on the well, or of one alarm type (see <see cref="ForeSiteAlarmContract"/>); stamped at the read.</summary>
    public const string EngineeringAlarmCapability = "engineering.alarm";

    /// <summary>True for the capabilities that read one scalar number.</summary>
    public static bool IsScalarCapability(string? capability) =>
        capability is EngineeringCurrentCapability or EngineeringDailyCapability or EngineeringWellTestCapability or
            EngineeringWellTestValidCapability or EngineeringSetpointCapability or EngineeringAlarmCapability;

    /// <summary>True for the scalar capabilities a rules module declares by capability alone, with no schema.</summary>
    public static bool IsSchemalessScalarCapability(string? capability) =>
        capability is EngineeringDailyCapability or EngineeringWellTestCapability or EngineeringWellTestValidCapability or
            EngineeringSetpointCapability or EngineeringAlarmCapability;

    /// <summary>True for a name a provider can give a point: letters, digits and underscores, starting with a letter (a CygNet UDC such as RRLPFILAVG).</summary>
    public static bool IsPointName(string? name) =>
        name is { Length: > 0 and <= 32 } && char.IsAsciiLetter(name[0]) &&
        name.All(character => char.IsAsciiLetterOrDigit(character) || character == '_');

    public const string ForeSiteKey = "foresite";
    public const string CygNetKey = "cygnet";
    public const string CygNetResourceKind = "cygnet.facility";
    public const string SimulatorKey = "simulator";
    public const string SimulatorResourceKind = "simulator.well";

    /// <summary>Quantities the provider simulator can hold for a simulated well.</summary>
    public static readonly IReadOnlySet<string> SimulatorQuantities = new HashSet<string>(StringComparer.Ordinal)
    {
        "PumpFillage", "TargetPumpFillage", "CurrentSPM", "CasingPressure", "TubingPressure"
    };

    /// <summary>
    /// The portable names a CygNet connection's point map can alias to a point (UDC), so a module written against these
    /// readings runs on any facility the map covers. It is a suggestion and alias vocabulary, not a gate: any point name
    /// can be read directly (<see cref="AdapterReadRule.ServesNamedPoint"/>), and CygNet grows its own names per deployment.
    /// </summary>
    public static readonly IReadOnlySet<string> CygNetQuantities = new HashSet<string>(StringComparer.Ordinal)
    {
        "CasingPressure", "TubingPressure", "TubingHeadTemperature", "FlowLinePressure", "PumpFillage", "AveragePumpFillage",
        "CurrentSPM", "MotorAmps", "MotorVolts", "RodLoad", "DailyMaximumLoad", "DailyMinimumLoad"
    };

    private static readonly AdapterReadRule[] Rules =
    [
        new(ForeSiteKey, "foresite.well", ForeSiteSurveillanceCatalogue.Quantities,
            [new StructuredCurrentRead(ForeSiteSurfaceCard.Quantity, StructuredCurrentCapability, ForeSiteSurfaceCard.SchemaId)],
            ServesDailyQuantities: true, HistoryQuantities: ForeSiteSurveillanceCatalogue.Quantities,
            WellTestQuantities: new HashSet<string>(ForeSiteLatestWellTestContract.QuantityFields, StringComparer.Ordinal),
            SetpointQuantities: new HashSet<string>(ForeSiteSetpointContract.Quantities, StringComparer.Ordinal),
            ServesAlarmCounts: true),
        new(CygNetKey, CygNetResourceKind, CygNetQuantities, HistoryQuantities: CygNetQuantities, ServesNamedPoints: true),
        new(SimulatorKey, SimulatorResourceKind, SimulatorQuantities)
    ];

    public static AdapterReadRule? Find(string? adapterKey) =>
        Rules.FirstOrDefault(rule => string.Equals(rule.AdapterKey, adapterKey, StringComparison.OrdinalIgnoreCase));
}
