using WellSiteAutoPilot.Integration.Contracts.Providers;

namespace WellSiteAutoPilot.Integration.ForeSite;

/// <summary>
/// One generic configured-setpoint read. There is no fixed element catalogue: the module author declares the group, an
/// optional ordinal and the element directly, in the shape "Group:Element" or "Group#Ordinal:Element". Whether that group
/// and element exist on a given well, and whether the group is writable, is found by the asset-compatibility check and
/// live preview, which read the group on the real asset; this read itself fails EXECUTION_INPUT_SETPOINT_MISSING when
/// the declared group or element is not there.
/// </summary>
internal static class ForeSiteSetpointOperations
{
    public const string Key = "setpoint.read";

    /// <summary>A representative, not exhaustive, example: what satisfies <see cref="SetpointQuantity.IsValid"/> is what this read serves.</summary>
    public const string ExampleQuantity = "SetPoints:Example";

    public static IReadOnlyList<AdapterOperationDescriptor> All { get; } = [Describe()];

    public static IReadOnlyList<string> Keys { get; } = [Key];

    private static AdapterOperationDescriptor Describe() => new AdapterOperationDescriptor(Key,
        "Configured setpoint",
        "The value ForeSite holds as a controller setpoint's current configuration, read without a controller scan. The author " +
            "declares the data group, an optional ordinal (for a controller with repeated groups of the same type) and the element " +
            "id, in the form \"Group:Element\" or \"Group#Ordinal:Element\"; the unit is the one the controller states.",
        ProviderCapabilityKind.CurrentData, AdapterReadRules.EngineeringSetpointCapability, "1.0",
        EngineeringOperationSchemas.CurrentRequest, EngineeringOperationSchemas.CurrentResponse,
        "Read time: the provider gives the setpoint no timestamp. A setpoint can change any time, so set a short maximum age.",
        "The setpoint carries no verified quality; values are Uncertain. A non-numeric setpoint fails the read, as does a " +
            "declared group or element the controller does not have.",
        new(1, MeasurementPayloadLimits.MaximumValueBytes, MeasurementPayloadLimits.MaximumReplyBytes, MeasurementReadBudgets.GatewayMaximumSeconds),
        ExampleQuantity, ForeSiteAdapter.WellResourceKind) with { Documentation = ForeSiteReference.Setpoint() };
}
