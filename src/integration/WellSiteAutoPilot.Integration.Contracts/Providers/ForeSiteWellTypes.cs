namespace WellSiteAutoPilot.Integration.Contracts.Providers;

/// <summary>
/// ForeSite's WellTypeId enum and what it means for authoring: stable numeric ids on the wire, abbreviations for people. Discovery
/// records the abbreviation as the "wellType" attribute, and the ForeSite descriptor declares it as the classification of a
/// ForeSite well, with each surveillance reading applying to the well types <see cref="ForeSiteSurveillanceCatalogue"/> lists.
/// This is the one place the list lives.
/// </summary>
public static class ForeSiteWellTypes
{
    public const string AttributeKey = "wellType";

    public static IReadOnlyDictionary<long, string> ById { get; } = new Dictionary<long, string>
    {
        [1] = "RRL", [2] = "ESP", [3] = "GInj", [4] = "GLift", [5] = "NF",
        [6] = "WInj", [7] = "WGInj", [8] = "PLift", [9] = "OT", [10] = "PCP",
        [12] = "SInj", [13] = "CInj"
    };

    /// <summary>The classification of a ForeSite well, in id order. ForeSite's abbreviation is both the key and the name people see.</summary>
    public static AdapterAssetClassification Classification { get; } = new(AttributeKey, "Well type",
        [.. ById.OrderBy(item => item.Key).Select(item => new AdapterAssetClass(item.Value, item.Value))]);

    /// <summary>Each surveillance reading, current and over a window, applies to the well types the catalogue lists for it.</summary>
    public static IReadOnlyList<AdapterReadApplicability> SurveillanceApplicability { get; } =
    [
        .. ForeSiteSurveillanceCatalogue.All.SelectMany(item => new[]
        {
            new AdapterReadApplicability(AdapterReadRules.EngineeringCurrentCapability, item.Quantity, item.WellTypes.ToHashSet(StringComparer.Ordinal)),
            new AdapterReadApplicability(AdapterReadRules.EngineeringHistoryCapability, item.Quantity, item.WellTypes.ToHashSet(StringComparer.Ordinal))
        })
    ];
}
