using WellSiteAutoPilot.Integration.Contracts.Providers;

namespace WellSiteAutoPilot.Integration.CygNet.Adapter;

/// <summary>
/// One generic configured-setpoint read over DDS data groups. There is no fixed element catalogue: the module author
/// declares the data group, an optional ordinal (for a device with repeated groups of the same type) and the element
/// id directly, in the shape "Group:Element" or "Group#Ordinal:Element" — the same shape ForeSite's setpoint read uses.
/// Whether the group and element exist on a given facility, and whether the group is writable, is found by the
/// asset-compatibility check and live preview, which read the group on the real device; this read itself fails
/// EXECUTION_INPUT_SETPOINT_MISSING when the declared group, ordinal or element is not there.
/// </summary>
internal static class CygNetSetpointOperations
{
    public const string Key = CygNetAdapter.SetpointOperationKey;

    /// <summary>A representative, not exhaustive, example: what satisfies <see cref="SetpointQuantity.IsValid"/> is what this read serves.</summary>
    public const string ExampleQuantity = "SetPoints:POLoadSP";

    public static AdapterOperationDescriptor Operation { get; } = Describe();

    internal static AdapterDescriptor Describe(AdapterDescriptor descriptor) => descriptor with
    {
        Capabilities = [.. descriptor.Capabilities, new(ProviderCapabilityKind.CurrentData, "Configured setpoints")],
        Operations = [.. descriptor.Operations ?? [], Operation],
        OperationGroups = [.. descriptor.OperationGroups ?? [],
            new("setpoints", "Configured setpoints", "Read the value a device data group is currently configured to, without polling the controller.", "1.0", [Key])]
    };

    private static AdapterOperationDescriptor Describe() => new AdapterOperationDescriptor(Key,
        "Configured setpoint",
        "The value CygNet holds as a device data-group element's current configuration, read from its stored transactions " +
            "without polling the controller. The author declares the data-group type, an optional ordinal (for a device with " +
            "repeated groups of the same type) and the element id, in the form \"Group:Element\" or \"Group#Ordinal:Element\"; " +
            "the unit comes from the device's own template.",
        ProviderCapabilityKind.CurrentData, AdapterReadRules.EngineeringSetpointCapability, "1.0",
        EngineeringOperationSchemas.CurrentRequest, EngineeringOperationSchemas.CurrentResponse,
        "Read time: the newest stored transaction's timestamp for the declared data group, not the current time.",
        "The setpoint carries no verified quality; values are Uncertain. A non-numeric element fails the read, as does a " +
            "declared group, ordinal or element the device does not have, or a device whose template states no unit for it.",
        new(1, MeasurementPayloadLimits.MaximumValueBytes, MeasurementPayloadLimits.MaximumReplyBytes, CygNetAdapter.ReadTimeoutSeconds),
        ExampleQuantity, CygNetAdapter.ResourceKind) with
        {
            Documentation = AdapterReferenceExamples.Current("SITE.UIS::EXAMPLE_WELL", ExampleQuantity, "unit-stated-by-device-template",
                CygNetDataGroupSetpoint.Source, "Uncertain", CygNetDataGroupSetpoint.TimestampKind) with
            {
                ProviderReference = "CygNet.API.Devices.ConfigClient.GetDataGroupTransactions for the declared (group, ordinal) on the facility's device; " +
                    "value of the declared element in the newest transaction, with its unit from ExtractDeviceTemplateToXml. Timestamp: transaction time."
            }
        };
}
