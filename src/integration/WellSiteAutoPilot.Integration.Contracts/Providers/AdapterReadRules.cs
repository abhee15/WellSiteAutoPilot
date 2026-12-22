namespace WellSiteAutoPilot.Integration.Contracts.Providers;

/// <summary>
/// What an adapter lets the Server read directly from one imported source object of one asset type: the resource kind its
/// discovery reports, the scalar current quantities it can serve, any structured current reads and the quantities its history
/// reader serves. The Server asks here instead of knowing each adapter. <paramref name="Classification"/> and
/// <paramref name="Applicability"/> say which classes of the asset type a reading exists for (ForeSite's well types).
/// <paramref name="QuantityNames"/> are the reading families the adapter serves by name (CygNet's points, ForeSite's daily fields
/// and alarm types); <paramref name="DailyQuantities"/> and <paramref name="AlarmQuantities"/> its fixed daily and alarm readings.
/// <paramref name="AttributeQuantities"/> are the facts it records about the asset that a module may read as text (a controller's
/// device type, see <see cref="AdapterReadRules.AssetAttributeCapability"/>).
/// </summary>
public sealed record AdapterReadRule(
    string AdapterKey,
    string ResourceKind,
    IReadOnlySet<string> CurrentQuantities,
    IReadOnlyList<StructuredCurrentRead>? StructuredCurrentReads = null,
    bool ServesDailyQuantities = false,
    IReadOnlySet<string>? HistoryQuantities = null,
    IReadOnlySet<string>? WellTestQuantities = null,
    bool ServesSetpoints = false,
    bool ServesAlarmCounts = false,
    AdapterAssetClassification? Classification = null,
    IReadOnlyList<AdapterReadApplicability>? Applicability = null,
    IReadOnlyList<AdapterQuantityName>? QuantityNames = null,
    IReadOnlySet<string>? DailyQuantities = null,
    IReadOnlySet<string>? AlarmQuantities = null,
    IReadOnlySet<string>? AttributeQuantities = null)
{
    /// <summary>
    /// False only when the asset's class is known and the adapter declares that this reading (by capability and quantity) exists
    /// for other classes only: the module would otherwise fail on every read. An unknown class, a reading with no declared
    /// applicability and an asset type with no classification are not judged here.
    /// </summary>
    public bool AppliesToClass(string? capabilityId, string? quantity, string? assetClass)
    {
        if (Classification is null || string.IsNullOrWhiteSpace(assetClass) || quantity is null) return true;
        var entry = Applicability?.FirstOrDefault(item => item.CapabilityId == capabilityId && item.Quantity == quantity);
        return entry is null || entry.Classes.Contains(assetClass);
    }

    /// <summary>
    /// True when this adapter reads any point the provider names, as the current value of that point. The name is the provider's
    /// own (for CygNet, a UDC); whether the point exists on an asset, its unit and its freshness are found when it is read.
    /// </summary>
    public bool ServesNamedPoint(string? quantity, string? requiredCapability) =>
        requiredCapability is null or AdapterReadRules.EngineeringCurrentCapability &&
        AdapterQuantityNames.Serves(QuantityNames, AdapterReadRules.EngineeringCurrentCapability, quantity);

    /// <summary>True when the adapter reads current values of points by their provider names (see <see cref="ServesNamedPoint"/>).</summary>
    public bool ServesNamedPoints => QuantityNames?.Any(name => name.CapabilityId == AdapterReadRules.EngineeringCurrentCapability) == true;

    /// <summary>True when this adapter serves this count of active alarms (for ForeSite, the whole well or one alarm type).</summary>
    public bool ServesAlarmCount(string? quantity, string? requiredCapability) =>
        requiredCapability == AdapterReadRules.EngineeringAlarmCapability && quantity is not null &&
        (AlarmQuantities?.Contains(quantity) == true || AdapterQuantityNames.Serves(QuantityNames, requiredCapability, quantity));
    /// <summary>
    /// True when this adapter serves this fact about the asset (an attribute such as the controller's device type) as text. An
    /// attribute is a fixed, named reading of the asset type: it is never a family of names.
    /// </summary>
    public bool ServesAttribute(string? quantity, string? requiredCapability) =>
        requiredCapability == AdapterReadRules.AssetAttributeCapability && quantity is not null &&
        AttributeQuantities?.Contains(quantity) == true;

    /// <summary>
    /// The rule an adapter's own descriptor implies for one of its asset types: what it declares it reads from objects of that
    /// resource kind, and no more. Null when the resource kind is not one of its asset types or nothing can be read from it.
    /// </summary>
    public static AdapterReadRule? FromDescriptor(AdapterDescriptor? descriptor, string? resourceKind)
    {
        if (descriptor is null || resourceKind is null) return null;
        var type = descriptor.AuthoringAssetTypes().FirstOrDefault(item => item.ResourceKind == resourceKind);
        var reads = descriptor.ReadOperations().Where(operation => operation.ResourceKind == resourceKind && operation.Quantity is not null).ToArray();
        if (type is null || reads.Length == 0) return null;
        // A family's quantity is only its example, so the fixed lists hold named readings and the families are kept apart.
        HashSet<string> Quantities(string capability) => reads
            .Where(operation => operation.CapabilityId == capability && operation.QuantityPattern is null)
            .Select(operation => operation.Quantity!).ToHashSet(StringComparer.Ordinal);
        var applicability = type.Classification is null ? null : reads.Where(operation => operation.AppliesTo is not null)
            .GroupBy(operation => (operation.CapabilityId, Quantity: operation.Quantity!))
            .Select(group => new AdapterReadApplicability(group.Key.CapabilityId, group.Key.Quantity,
                group.First().AppliesTo!.ToHashSet(StringComparer.Ordinal)))
            .ToArray();
        return new(descriptor.Key, resourceKind, Quantities(AdapterReadRules.EngineeringCurrentCapability),
            [.. reads.Where(operation => operation.CapabilityId == AdapterReadRules.StructuredCurrentCapability && operation.StructuredSchemaId is not null)
                .Select(operation => new StructuredCurrentRead(operation.Quantity!, operation.CapabilityId, operation.StructuredSchemaId!))],
            ServesDailyQuantities: reads.Any(operation => operation.CapabilityId == AdapterReadRules.EngineeringDailyCapability),
            HistoryQuantities: Quantities(AdapterReadRules.EngineeringHistoryCapability),
            WellTestQuantities: Quantities(AdapterReadRules.EngineeringWellTestCapability),
            ServesSetpoints: reads.Any(operation => operation.CapabilityId == AdapterReadRules.EngineeringSetpointCapability),
            ServesAlarmCounts: reads.Any(operation => operation.CapabilityId == AdapterReadRules.EngineeringAlarmCapability),
            Classification: type.Classification,
            Applicability: applicability,
            QuantityNames: [.. reads.Where(operation => operation.QuantityPattern is not null)
                .Select(operation => new AdapterQuantityName(operation.CapabilityId, operation.QuantityPattern!)).Distinct()],
            DailyQuantities: Quantities(AdapterReadRules.EngineeringDailyCapability),
            AlarmQuantities: Quantities(AdapterReadRules.EngineeringAlarmCapability),
            AttributeQuantities: Quantities(AdapterReadRules.AssetAttributeCapability));
    }

    /// <summary>
    /// Every asset type of the adapter that something can be read from, with its rule, in the descriptor's order. Authoring offers
    /// an adapter only when at least one of them has a current read (<see cref="HasCurrentReads"/>).
    /// </summary>
    public static IReadOnlyList<AdapterAssetReads> ForAssetTypes(AdapterDescriptor? descriptor) => descriptor is null ? [] :
        [.. descriptor.AuthoringAssetTypes()
            .Select(type => FromDescriptor(descriptor, type.ResourceKind) is { } rule ? new AdapterAssetReads(type, rule) : null)
            .OfType<AdapterAssetReads>()];

    /// <summary>True when the adapter declares a current read of a named quantity on at least one resource kind.</summary>
    public static bool HasCurrentReads(AdapterDescriptor? descriptor) => descriptor?.ReadOperations()
        .Any(operation => operation.Capability == ProviderCapabilityKind.CurrentData && operation.ResourceKind is not null && operation.Quantity is not null) == true;

    /// <summary>True when this adapter's history reader serves this quantity as a window a module may reduce to one number.</summary>
    public bool AllowsHistoryRead(string? quantity) =>
        quantity is not null && (HistoryQuantities?.Contains(quantity) == true ||
            AdapterQuantityNames.Serves(QuantityNames, AdapterReadRules.EngineeringHistoryCapability, quantity));

    /// <summary>True when the adapter serves neither history nor daily quantities, so a module can only read its current values.</summary>
    public bool CurrentValuesOnly => HistoryQuantities is not { Count: > 0 } && !ServesDailyQuantities &&
        QuantityNames?.Any(name => name.CapabilityId == AdapterReadRules.EngineeringHistoryCapability) != true;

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
    /// True when this adapter serves this field of the provider's daily record as "the latest completed production day": one of its
    /// fixed daily readings, or a name its daily family matches (ForeSite serves any field its daily record has, found per well).
    /// </summary>
    public bool ServesDaily(string? quantity, string? requiredCapability) =>
        requiredCapability == AdapterReadRules.EngineeringDailyCapability && quantity is not null &&
        (DailyQuantities?.Contains(quantity) == true || AdapterQuantityNames.Serves(QuantityNames, requiredCapability, quantity));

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
        ServesSetpoints && requiredCapability == AdapterReadRules.EngineeringSetpointCapability && SetpointQuantity.IsValid(quantity);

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
            // An attribute is text served by its capability alone, like a daily value; it is never a number.
            ServesAttribute(quantity, requiredCapability) ||
            StructuredCurrentReads?.Any(read => read.Quantity == quantity && read.RequiredCapability == requiredCapability &&
                                                read.SchemaId == schemaId) == true);
}

/// <summary>A structured (non-scalar) current read an adapter serves: the quantity, the capability it needs and its schema.</summary>
public sealed record StructuredCurrentRead(string Quantity, string RequiredCapability, string SchemaId);

/// <summary>The classes of an asset type for which a reading, named by its capability and quantity, exists.</summary>
public sealed record AdapterReadApplicability(string CapabilityId, string Quantity, IReadOnlySet<string> Classes);

/// <summary>
/// The reading vocabulary every adapter shares: the registry capabilities, the shipped adapters' keys and resource kinds, and the
/// quantity names they publish. Which reads an adapter serves is not listed here: each adapter's own descriptor implies its rules
/// (<see cref="AdapterReadRule.ForAssetTypes"/>), and the Server reads them from the Gateway (<see cref="AdapterReadRuleSet"/>), so
/// an installed adapter is read from without a change to the Server or the worker.
/// </summary>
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

    /// <summary>
    /// A fact the provider records about the asset, read as text: for example the device type of the controller on a well, which
    /// decides which setpoints exist and how a module must treat them. A module declares it as an enum input that lists the values
    /// it handles, so a value it does not list fails the run instead of taking a branch meant for another controller. It has no
    /// unit and no source time of its own (it is stamped when read), so it takes neither a unit nor a maximum age.
    /// </summary>
    public const string AssetAttributeCapability = "asset.attribute";

    /// <summary>
    /// True for the capabilities a rules module declares by capability alone, with no schema: the schemaless scalar numbers and
    /// the asset attribute text.
    /// </summary>
    public static bool IsDeclaredByCapability(string? capability) =>
        IsSchemalessScalarCapability(capability) || capability == AssetAttributeCapability;

    /// <summary>True for the capabilities that read one scalar number.</summary>
    public static bool IsScalarCapability(string? capability) =>
        capability is EngineeringCurrentCapability or EngineeringDailyCapability or EngineeringWellTestCapability or
            EngineeringWellTestValidCapability or EngineeringSetpointCapability or EngineeringAlarmCapability;

    /// <summary>True for the scalar capabilities a rules module declares by capability alone, with no schema.</summary>
    public static bool IsSchemalessScalarCapability(string? capability) =>
        capability is EngineeringDailyCapability or EngineeringWellTestCapability or EngineeringWellTestValidCapability or
            EngineeringSetpointCapability or EngineeringAlarmCapability;

    /// <summary><see cref="IsPointName"/> as a whole-name pattern, for an adapter that reads any point by its provider name.</summary>
    public const string PointNamePattern = "[A-Za-z][A-Za-z0-9_]{0,31}";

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
}
