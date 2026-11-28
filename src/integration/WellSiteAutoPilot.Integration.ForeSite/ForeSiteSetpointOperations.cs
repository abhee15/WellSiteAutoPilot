using WellSiteAutoPilot.Integration.Contracts.Providers;

namespace WellSiteAutoPilot.Integration.ForeSite;

/// <summary>One configured-setpoint operation per standard setpoint element, so authors pick from the provider's list. The unit is the one the controller states.</summary>
internal static class ForeSiteSetpointOperations
{
    public static IReadOnlyList<AdapterOperationDescriptor> All { get; } =
        [.. ForeSiteSetpointContract.Quantities.Select(Describe)];

    public static IReadOnlyList<string> Keys { get; } = [.. All.Select(operation => operation.Key)];

    private static AdapterOperationDescriptor Describe(string element) =>
        new AdapterOperationDescriptor("setpoint." + ForeSiteSurveillanceOperations.Kebab(element), ForeSiteSurveillanceOperations.Label(element) + " (configured setpoint)",
            "The value ForeSite holds as this controller setpoint's current configuration, read without a controller scan.",
            ProviderCapabilityKind.CurrentData, AdapterReadRules.EngineeringSetpointCapability, "1.0",
            EngineeringOperationSchemas.CurrentRequest, EngineeringOperationSchemas.CurrentResponse,
            "Read time: the provider gives the setpoint no timestamp. A setpoint can change any time, so set a short maximum age.",
            "The setpoint carries no verified quality; values are Uncertain. A non-numeric or unit-less setpoint fails the read.",
            new(1, MeasurementPayloadLimits.MaximumValueBytes, MeasurementPayloadLimits.MaximumReplyBytes, MeasurementReadBudgets.GatewayMaximumSeconds),
            element, ForeSiteAdapter.WellResourceKind) with { Documentation = ForeSiteReference.Setpoint(element) };
}
