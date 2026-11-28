using WellSiteAutoPilot.Integration.Contracts.Providers;

namespace WellSiteAutoPilot.Integration.ForeSite;

/// <summary>One latest-well-test operation per numeric test field, so authors pick from the provider's list. The unit is the one the test states.</summary>
internal static class ForeSiteWellTestOperations
{
    public static IReadOnlyList<AdapterOperationDescriptor> All { get; } =
        [.. ForeSiteLatestWellTestContract.QuantityFields.Select(Describe)];

    public static IReadOnlyList<string> Keys { get; } = [.. All.Select(operation => operation.Key)];

    private static AdapterOperationDescriptor Describe(string field) =>
        new AdapterOperationDescriptor("well-test." + ForeSiteSurveillanceOperations.Kebab(field), ForeSiteSurveillanceOperations.Label(field) + " (latest well test)",
            "ForeSite value of the latest reported well test. A rejected test is refused.",
            ProviderCapabilityKind.CurrentData, AdapterReadRules.EngineeringWellTestCapability, "1.0",
            EngineeringOperationSchemas.CurrentRequest, EngineeringOperationSchemas.CurrentResponse,
            "Test sample date, never the retrieval time. Well tests are old, so a maximum age is normally left unset.",
            "Tests carry no verified quality; values are Uncertain. A rejected or missing test fails the read.",
            new(1, MeasurementPayloadLimits.MaximumValueBytes, MeasurementPayloadLimits.MaximumReplyBytes, 10),
            field, ForeSiteAdapter.WellResourceKind) with { Documentation = ForeSiteReference.WellTest(field) };
}
