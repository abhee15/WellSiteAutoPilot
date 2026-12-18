using WellSiteAutoPilot.Integration.Contracts.Providers;

namespace WellSiteAutoPilot.Integration.ForeSite;

/// <summary>
/// One latest-production-day operation per catalogued daily quantity, so authors pick from the provider's list.
/// A field outside the list can still be declared by name and unit; the read verifies the unit.
/// </summary>
internal static class ForeSiteDailyOperations
{
    /// <summary>
    /// Any other field of the daily record, by the provider's own name: a family of readings, since a well's record says which
    /// fields it has. The read checks the field exists and reports its unit.
    /// </summary>
    public static AdapterOperationDescriptor Field { get; } = Describe(ForeSiteDailyCatalogue.All[0]) with
    {
        Key = "daily.field", DisplayName = "Any daily field (latest production day)",
        Description = "ForeSite value of the latest finished production day for any numeric field of the daily record, named as ForeSite names it.",
        Unit = null, QuantityPattern = ForeSiteDailyAverageContract.QuantityPattern
    };

    public static IReadOnlyList<AdapterOperationDescriptor> All { get; } =
        [.. ForeSiteDailyCatalogue.All.Select(Describe), Field];

    public static IReadOnlyList<string> Keys { get; } = [.. All.Select(operation => operation.Key)];

    private static AdapterOperationDescriptor Describe(ForeSiteDailyQuantity item) =>
        new AdapterOperationDescriptor("daily." + ForeSiteSurveillanceOperations.Kebab(item.Quantity), ForeSiteSurveillanceOperations.Label(item.Quantity) + " (latest production day)",
            "ForeSite value of the latest finished production day.",
            ProviderCapabilityKind.CurrentData, AdapterReadRules.EngineeringDailyCapability, "1.0",
            EngineeringOperationSchemas.CurrentRequest, EngineeringOperationSchemas.CurrentResponse,
            "Production-day end: the finished day the value belongs to, never the retrieval time.",
            "Daily records carry no verified quality; values are Uncertain.",
            new(1, MeasurementPayloadLimits.MaximumValueBytes, MeasurementPayloadLimits.MaximumReplyBytes, 10),
            item.Quantity, ForeSiteAdapter.WellResourceKind, item.Unit) with { Documentation = ForeSiteReference.Daily(item.Quantity, item.Unit) };
}
