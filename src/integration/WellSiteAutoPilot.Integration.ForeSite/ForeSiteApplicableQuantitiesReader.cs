using WellSiteAutoPilot.Integration.Contracts.Providers;

namespace WellSiteAutoPilot.Integration.ForeSite;

/// <summary>
/// Registered Gateway wrapper around <see cref="ForeSiteApplicableQuantities"/> exposing ForeSite's
/// live per-well `Surveillance/AvailableQuantities/{wellId}` discovery as a bounded, read-only adapter operation.
/// </summary>
public static class ForeSiteApplicableQuantitiesReader
{
    public static readonly AdapterOperationDescriptor Operation = new(
        ForeSiteApplicableQuantitiesContract.OperationKey, "Applicable surveillance quantities",
        "Discover which native WellQuantity enum IDs ForeSite reports as applicable to one well right now.",
        ProviderCapabilityKind.ExtensionRead, "foresite.applicable-quantities", ForeSiteApplicableQuantitiesContract.Version,
        new("foresite.applicable-quantities-request/v1", [new("assetExternalId", "string", true, "Imported numeric ForeSite well ID.")]),
        new("foresite.applicable-quantities-result/v1", [
            new("assetExternalId", "string", true, "Exact requested well ID."),
            new("quantityIds", "integer[]", true, "Native WellQuantity enum IDs ForeSite currently reports as applicable."),
            new("retrievedAtUtc", "date-time", true, "Separate retrieval instant."),
            new("source", "string", true, "ForeSite applicable-quantities provenance.")]),
        "Retrieval time only; ForeSite publishes no per-quantity timestamp for this check.",
        "Membership in the returned set is the only fact this read establishes. A populated ID list does not " +
        "attribute names: the provider WellQuantity enum map is unverified, so no quantity name may be inferred " +
        "from an ID here. An empty set is a legitimate, structural 'nothing applicable' answer.",
        new(1, 4096, MeasurementPayloadLimits.MaximumReplyBytes, TimeoutSeconds: 6,
            MaximumSamples: ForeSiteApplicableQuantities.MaximumQuantityIds,
            MaximumSourceBytes: ForeSiteApplicableQuantities.MaximumSourceBytes),
        ResourceKind: ForeSiteAdapter.WellResourceKind,
        Documentation: new("surveillance.applicable-quantities", "Server-authorized read through the Integration Gateway.",
            """{"assetExternalId":"101"}""",
            """{"assetExternalId":"101","quantityIds":[2,15,5],"retrievedAtUtc":"2026-11-15T12:00:00Z","source":"foresite:applicable-quantities"}""",
            "GET Surveillance/AvailableQuantities/{wellId}."));

    public static bool IsValidRequest(ForeSiteApplicableQuantitiesRequest request) =>
        request.AssetExternalId is { Length: > 0 and <= 20 };

    public static async Task<ForeSiteApplicableQuantitiesResult> ReadAsync(ForeSiteSession session,
        ForeSiteApplicableQuantitiesRequest request, CancellationToken cancellationToken)
    {
        var applicable = await ForeSiteApplicableQuantities.ReadAsync(session, request.AssetExternalId, cancellationToken);
        return new(applicable.AssetExternalId, applicable.EnumIds.Order().ToArray(), DateTimeOffset.UtcNow,
            "foresite:applicable-quantities");
    }
}
