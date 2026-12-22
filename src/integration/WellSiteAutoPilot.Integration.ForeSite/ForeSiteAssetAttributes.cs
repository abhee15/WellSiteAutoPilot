using System.Globalization;
using System.Text.Json;
using WellSiteAutoPilot.Integration.Contracts.Providers;

namespace WellSiteAutoPilot.Integration.ForeSite;

/// <summary>
/// Facts ForeSite records about a well that a module may read as text (<see cref="AdapterReadRules.AssetAttributeCapability"/>):
/// the device type of its controller, resolved as discovery resolves it, and its well type as the abbreviation its classification
/// uses. A value ForeSite does not know fails with <see cref="Missing"/>, which the descriptor declares as no value.
/// </summary>
public static class ForeSiteAssetAttributes
{
    public const string DeviceType = "DeviceType";
    public const string WellType = "WellType";
    public const string Source = "foresite:well-details";
    public const string TimestampKind = "RetrievalTime";
    public const string Missing = "FORESITE_ATTRIBUTE_MISSING";

    public static async Task<EngineeringValue> ReadAsync(ForeSiteSession session, string externalId, string quantity,
        TimeProvider clock, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(clock);
        if (quantity is not (DeviceType or WellType)) throw new ForeSiteMeasurementException("FORESITE_QUANTITY_UNSUPPORTED");
        var well = await ForeSiteConfigurationDataProvider.ReadWellAsync(session, externalId, cancellationToken);
        var text = quantity == WellType ? WellTypeOf(well) : await DeviceTypeOfAsync(session, well, cancellationToken);
        if (text is null) throw new ForeSiteMeasurementException(Missing);
        if (text.Length > MeasurementPayloadLimits.MaximumTextLength || text.Any(char.IsControl))
            throw new ForeSiteMeasurementException("FORESITE_CONFIGURATION_INVALID");
        var now = clock.GetUtcNow();
        // The record has a change date but no observation time, so the value is stamped at the read and stays Uncertain.
        return new(quantity, null, string.Empty, now, "Uncertain", Source, now, TimestampKind) { Text = text };
    }

    private static string? WellTypeOf(ForeSiteWellDetails well) =>
        long.TryParse(well.WellType, NumberStyles.Integer, CultureInfo.InvariantCulture, out var id) &&
        ForeSiteWellTypes.ById.TryGetValue(id, out var abbreviation) ? abbreviation : null;

    private static async Task<string?> DeviceTypeOfAsync(ForeSiteSession session, ForeSiteWellDetails well,
        CancellationToken cancellationToken)
    {
        // The same call and filter shape discovery uses, scoped to the well's own asset.
        using var response = await session.PostAsync(ForeSiteAdapter.DeviceTypesPath, new { AssetIds = new[] { well.AssetId } }, cancellationToken);
        if (!response.IsSuccessStatusCode) throw new ForeSiteMeasurementException("FORESITE_DEVICE_TYPE_READ_FAILED");
        Dictionary<string, string> deviceTypes;
        try { deviceTypes = await ForeSiteDeviceTypes.ParseAsync(response, cancellationToken); }
        catch (JsonException) { throw new ForeSiteMeasurementException("FORESITE_DEVICE_TYPE_INVALID"); }
        return ForeSiteDeviceTypes.Resolve(deviceTypes.GetValueOrDefault(well.Id.ToString(CultureInfo.InvariantCulture)),
            well.PrincipalDeviceType);
    }
}

/// <summary>The asset attribute reads, so authors can pick them from the provider's list.</summary>
internal static class ForeSiteAssetAttributeOperations
{
    // Device types seen on a ForeSite test server (docs/architecture/foresite-discovery-contracts.md); suggestions, not a limit.
    private static readonly string[] DeviceTypeExamples =
        ["AEBEAM", "EmersonFB107", "EProd8800", "LufkinSam", "SAMIWC", "WellPilotRPOC", "WFordKS", "WFTA1K"];

    public static AdapterOperationDescriptor DeviceTypeRead { get; } = new AdapterOperationDescriptor(
        "attribute.device-type", "Controller device type",
        "The device type of the well's controller, for example WellPilotRPOC: from ForeSite's autonomous-control data for the well's asset, else the well's principal device type, as discovery records it. A module lists the device types it handles.",
        ProviderCapabilityKind.ConfigurationData, AdapterReadRules.AssetAttributeCapability, "1.0",
        EngineeringOperationSchemas.CurrentRequest, EngineeringOperationSchemas.CurrentResponse,
        "Read time: the well record has a change date but no observation time.",
        "Configuration has no quality code; values are Uncertain. A well whose device type ForeSite does not know has no value.",
        new(1, MeasurementPayloadLimits.MaximumValueBytes, MeasurementPayloadLimits.MaximumReplyBytes, MeasurementReadBudgets.GatewayMaximumSeconds),
        ForeSiteAssetAttributes.DeviceType, ForeSiteAdapter.WellResourceKind, ValueExamples: DeviceTypeExamples) with
    {
        Documentation = Example(ForeSiteAssetAttributes.DeviceType, "WellPilotRPOC",
            "GET Wells/Well/{wellId}; then POST WellConfig/GetWellAutonomousControlGroupData with the well's asset, falling back to PrincipalDeviceType.")
    };

    public static AdapterOperationDescriptor WellTypeRead { get; } = DeviceTypeRead with
    {
        Key = "attribute.well-type", DisplayName = "Well type",
        Description = "The well's ForeSite well type as its abbreviation, for example RRL: the same value the well's classification uses.",
        QualitySemantics = "Configuration has no quality code; values are Uncertain. A well type ForeSite reports with an unknown id has no value.",
        Limits = new(1, MeasurementPayloadLimits.MaximumValueBytes, MeasurementPayloadLimits.MaximumReplyBytes, ForeSiteAdapter.DefaultReadTimeoutSeconds),
        Quantity = ForeSiteAssetAttributes.WellType,
        Documentation = Example(ForeSiteAssetAttributes.WellType, "RRL", "GET Wells/Well/{wellId}; WellType shown as its abbreviation."),
        ValueExamples = [.. ForeSiteWellTypes.Classification.Classes.Select(item => item.Key)]
    };

    public static IReadOnlyList<AdapterOperationDescriptor> All { get; } = [DeviceTypeRead, WellTypeRead];

    private static AdapterOperationDocumentation Example(string quantity, string text, string providerReference) =>
        AdapterReferenceExamples.Attribute("101", quantity, text, ForeSiteAssetAttributes.Source, "Uncertain",
            ForeSiteAssetAttributes.TimestampKind) with { ProviderReference = providerReference };
}
