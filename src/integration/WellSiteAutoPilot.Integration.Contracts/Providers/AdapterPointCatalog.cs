namespace WellSiteAutoPilot.Integration.Contracts.Providers;

public sealed record AdapterPointCatalogRequest(string AssetExternalId);

/// <summary>An asset's provider-named points. Presence is not evidence of a value, quality or read authorization.</summary>
public sealed record AdapterPointCatalogResult(string AssetExternalId, IReadOnlyList<AdapterPointCatalogEntry> Points, bool Truncated);

public sealed record AdapterPointCatalogEntry(string Key, string Udc, string? Description, string? Unit);

public static class AdapterPointCatalogContract
{
    public const string OperationKey = "catalog.facility-points";
    public const string Version = "1.0";
}
