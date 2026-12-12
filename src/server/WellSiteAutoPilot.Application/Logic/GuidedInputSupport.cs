using System.Text.Json;
using WellSiteAutoPilot.Domain.Logic;
using WellSiteAutoPilot.Integration.Contracts.Providers;

namespace WellSiteAutoPilot.Application.Logic;

/// <summary>
/// Decides whether a declared draft input can be checked against a connection, and if not, says why. Authors need the
/// reason: an unregistered quantity, an unsupported access mode and a wrong value type are fixed in different places.
/// </summary>
public static class GuidedInputSupport
{
    public const string Generic = "GUIDED_LIVE_INPUT_UNSUPPORTED";
    public const string AccessUnsupported = "GUIDED_LIVE_ACCESS_UNSUPPORTED";
    public const string AdapterMismatch = "GUIDED_LIVE_ADAPTER_MISMATCH";
    public const string CapabilityUnsupported = "GUIDED_LIVE_CAPABILITY_UNSUPPORTED";
    public const string ValueTypeUnsupported = "GUIDED_LIVE_VALUE_TYPE_UNSUPPORTED";
    public const string QuantityUnregistered = "GUIDED_LIVE_QUANTITY_UNREGISTERED";

    /// <summary>
    /// The quantity is registered on this adapter, but ForeSite never reports it for the asset's well type: the module
    /// would otherwise fail at run time with FORESITE_MEASUREMENT_MISSING on every read.
    /// </summary>
    public const string WellTypeUnsupported = "GUIDED_LIVE_WELL_TYPE_UNSUPPORTED";

    /// <summary>
    /// ForeSite's live per-well applicability check (Surveillance/AvailableQuantities) reported no applicable
    /// quantities at all for this well. The provider WellQuantity enum map is unverified, so this well-type
    /// filter alone cannot say which named quantity is affected; an empty set means none of them are.
    /// </summary>
    public const string NoApplicableQuantities = "GUIDED_LIVE_NO_APPLICABLE_QUANTITIES";

    /// <summary>
    /// True when ForeSite's live per-well applicability read came back with zero native quantity IDs, which
    /// structurally rules out every current-surveillance quantity for that well regardless of its name (the
    /// provider WellQuantity enum ID-to-name map is unverified, so only this name-independent, "nothing at all"
    /// case may gate an individual input; see docs/implementation/foresite-native-applicability.md).
    /// </summary>
    public static bool NoApplicableQuantitiesReported(IReadOnlyCollection<int>? applicableQuantityIds) =>
        applicableQuantityIds is { Count: 0 };

    /// <summary>Null when the input can be checked on this connection; otherwise the reason code.</summary>
    public static string? UnsupportedReason(string? requiredAdapterKey, string adapterKey, AdapterReadRule? rule, string resourceKind,
        LogicDataRequirement input, string? wellType = null)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (input.Access is not ("Current" or "History")) return AccessUnsupported;
        if (requiredAdapterKey is not null && !string.Equals(requiredAdapterKey, adapterKey, StringComparison.OrdinalIgnoreCase))
            return AdapterMismatch;
        if (rule is null || resourceKind != rule.ResourceKind) return Generic;
        if (input.Access == "History")
        {
            if (input.RequiredCapability is not (null or AdapterReadRules.EngineeringHistoryCapability)) return CapabilityUnsupported;
            if (!IsScalarSeries(input)) return ValueTypeUnsupported;
            if (!rule.AllowsHistoryRead(input.Quantity) || !HistoryAggregation.IsValidDeclaration(input.WindowMinutes,
                input.Aggregation, input.MinimumSamples, input.MinimumCoveragePercent, input.WindowMinutesFrom, input.Where))
                return QuantityUnregistered;
            return UnsupportedForWellType(adapterKey, wellType, input.Quantity);
        }
        if (input.ValueSchema is null)
            return rule.AllowsCurrentRead(input.Quantity, input.RequiredCapability, null)
                ? UnsupportedForWellType(adapterKey, wellType, input.Quantity) : QuantityUnregistered;
        if (rule.AllowsScalarCurrentDeclaration(input.Quantity, input.RequiredCapability, RootType(input.ValueSchema)))
            return UnsupportedForWellType(adapterKey, wellType, input.Quantity);
        // A structured declaration is supported when the provider registers that quantity with this exact capability and schema id.
        if (input.RequiredCapability == AdapterReadRules.StructuredCurrentCapability)
            return rule.AllowsCurrentRead(input.Quantity, input.RequiredCapability, input.ValueSchema.SchemaId)
                ? UnsupportedForWellType(adapterKey, wellType, input.Quantity) : QuantityUnregistered;
        if (!AdapterReadRules.IsScalarCapability(input.RequiredCapability)) return CapabilityUnsupported;
        if (RootType(input.ValueSchema) != "number") return ValueTypeUnsupported;
        return QuantityUnregistered;
    }

    /// <summary>
    /// ForeSite publishes, per quantity, the well types that ever report it (see <see cref="ForeSiteSurveillanceCatalogue"/>).
    /// When the asset's own well type is known and is not in that list, the quantity is flagged before run time rather
    /// than failing on every read with FORESITE_MEASUREMENT_MISSING. Other adapters and an unknown well type are not judged here.
    /// </summary>
    private static string? UnsupportedForWellType(string adapterKey, string? wellType, string? quantity)
    {
        if (!string.Equals(adapterKey, AdapterReadRules.ForeSiteKey, StringComparison.OrdinalIgnoreCase)) return null;
        if (string.IsNullOrWhiteSpace(wellType)) return null;
        var catalogued = ForeSiteSurveillanceCatalogue.Find(quantity);
        return catalogued is not null && !catalogued.WellTypes.Contains(wellType) ? WellTypeUnsupported : null;
    }

    /// <summary>True unless the input is a V2 scalar current reading whose schema is not a plain number.</summary>
    public static bool ScalarDeclarationIsNumeric(LogicDataRequirement input)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (!AdapterReadRules.IsScalarCapability(input.RequiredCapability)) return true;
        // A rules module declares a daily, well-test or setpoint value by capability alone, so only those capabilities may omit the schema.
        if (input.ValueSchema is null) return AdapterReadRules.IsSchemalessScalarCapability(input.RequiredCapability);
        return RootType(input.ValueSchema) == "number";
    }

    /// <summary>A history preview reads a numeric series, so the input is either schema-less or declared as a plain number.</summary>
    public static bool IsScalarSeries(LogicDataRequirement input)
    {
        ArgumentNullException.ThrowIfNull(input);
        return input.ValueSchema is not { } schema || RootType(schema) == "number";
    }

    /// <summary>The root JSON Schema type of a declared value, or null when it does not name one.</summary>
    public static string? RootType(LogicValueSchema schema) =>
        schema.Schema.ValueKind == JsonValueKind.Object &&
        schema.Schema.TryGetProperty("type", out var type) && type.ValueKind == JsonValueKind.String
            ? type.GetString() : null;

    /// <summary>
    /// The "wellType" attribute ForeSite import records on an asset (its own well-type abbreviation, e.g. "RRL" or
    /// "ESP"), or null when the asset has no such attribute, it is blank, or the attributes are not well-formed JSON.
    /// Shared by live preview and configured-logic input resolution so both judge well-type support the same way.
    /// </summary>
    public static string? WellTypeAttribute(string? attributeValuesJson)
    {
        if (string.IsNullOrWhiteSpace(attributeValuesJson)) return null;
        try
        {
            using var document = JsonDocument.Parse(attributeValuesJson);
            return document.RootElement.ValueKind == JsonValueKind.Object &&
                document.RootElement.TryGetProperty("wellType", out var value) && value.ValueKind == JsonValueKind.String
                ? value.GetString() is { Length: > 0 } text ? text : null
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
