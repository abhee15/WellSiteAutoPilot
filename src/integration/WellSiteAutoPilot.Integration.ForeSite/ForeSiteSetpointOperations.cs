using WellSiteAutoPilot.Integration.Contracts.Providers;

namespace WellSiteAutoPilot.Integration.ForeSite;

/// <summary>One configured-setpoint operation per standard setpoint element, so authors pick from the provider's list. The unit is the one the controller states.</summary>
internal static class ForeSiteSetpointOperations
{
    public static IReadOnlyList<AdapterOperationDescriptor> All { get; } =
        [.. ForeSiteSetpointContract.Quantities.Select(Describe)];

    public static IReadOnlyList<string> Keys { get; } = [.. All.Select(operation => operation.Key)];

    private static AdapterOperationDescriptor Describe(string quantity)
    {
        var entry = ForeSiteSetpointContract.Find(quantity)!;
        var group = entry.Group?.ToLowerInvariant().Replace('_', '-');
        var element = entry.ElementId;
        var provisional = entry.Provisional
            ? " Provisional: the group, unit and meaning are not yet confirmed against a controller."
            : "";
        return new AdapterOperationDescriptor("setpoint." + (group is null ? "" : group + ".") + ForeSiteSurveillanceOperations.Kebab(element),
            ForeSiteSurveillanceOperations.Label(element) + (group is null ? " (configured setpoint)" : " (configured setpoint, group " + entry.Group + ")"),
            "The value ForeSite holds as this controller setpoint's current configuration, read without a controller scan." +
                (entry.Unit is null ? "" : " The unit is " + entry.Unit + " when the controller states none."),
            ProviderCapabilityKind.CurrentData, AdapterReadRules.EngineeringSetpointCapability, "1.0",
            EngineeringOperationSchemas.CurrentRequest, EngineeringOperationSchemas.CurrentResponse,
            "Read time: the provider gives the setpoint no timestamp. A setpoint can change any time, so set a short maximum age.",
            "The setpoint carries no verified quality; values are Uncertain. A non-numeric setpoint fails the read, as does a unit-less one the catalogue gives no unit for." + provisional,
            new(1, MeasurementPayloadLimits.MaximumValueBytes, MeasurementPayloadLimits.MaximumReplyBytes, MeasurementReadBudgets.GatewayMaximumSeconds),
            quantity, ForeSiteAdapter.WellResourceKind) with { Documentation = ForeSiteReference.Setpoint(quantity) };
    }
}
