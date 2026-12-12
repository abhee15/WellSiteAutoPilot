namespace WellSiteAutoPilot.Integration.Contracts.Providers;

public sealed record ForeSiteApplicableQuantitiesRequest(string AssetExternalId);

/// <summary>
/// Native WellQuantity enum IDs ForeSite reports as applicable to one well, with no name attached. The IDs are
/// not module-facing quantity keys, and a quantity's exact numeric ID is unverified pending a confirmed provider
/// enum map (see docs/implementation/foresite-native-applicability.md). Callers may use only the member count
/// (for example, an empty set) as a structural, name-independent signal; an ID must not be matched to a quantity
/// name anywhere until that map is verified.
/// </summary>
public sealed record ForeSiteApplicableQuantitiesResult(string AssetExternalId, IReadOnlyList<int> QuantityIds,
    DateTimeOffset RetrievedAtUtc, string Source);

public static class ForeSiteApplicableQuantitiesContract
{
    public const string OperationKey = "surveillance.applicable-quantities";
    public const string Version = "1.0";
}

