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

    /// <summary>An asset attribute is text, so the input must be an enum that lists the values the module handles.</summary>
    public const string AttributeValuesRequired = "GUIDED_LIVE_ATTRIBUTE_VALUES_REQUIRED";

    /// <summary>
    /// The adapter serves the reading, but declares that it exists only for other classes of the asset's type than the class the
    /// asset was imported with (a ForeSite well type): the module would otherwise fail at run time on every read. The code value
    /// predates provider-neutral classifications and is kept so saved checks and the web keep their meaning.
    /// </summary>
    public const string AssetClassUnsupported = "GUIDED_LIVE_WELL_TYPE_UNSUPPORTED";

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

    /// <summary>
    /// Null when the input can be checked on this connection; otherwise the reason code. <paramref name="rule"/> is the adapter's
    /// rule for the asset type of <paramref name="resourceKind"/>, and <paramref name="assetClass"/> the asset's class in that
    /// rule's classification (see <see cref="AssetClass"/>), when known.
    /// </summary>
    public static string? UnsupportedReason(string? requiredAdapterKey, string adapterKey, AdapterReadRule? rule, string resourceKind,
        LogicDataRequirement input, string? assetClass = null)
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
                input.Aggregation, input.MinimumSamples, input.MinimumCoveragePercent, input.WindowMinutesFrom, input.Where, input.WindowSettingUnit))
                return QuantityUnregistered;
            return Applies(rule, AdapterReadRules.EngineeringHistoryCapability, input, assetClass);
        }
        if (input.RequiredCapability == AdapterReadRules.AssetAttributeCapability)
        {
            if (!input.IsEnum || input.ValueSchema is { } declared && RootType(declared) != "string") return AttributeValuesRequired;
            return rule.ServesAttribute(input.Quantity, input.RequiredCapability)
                ? Applies(rule, input.RequiredCapability, input, assetClass) : QuantityUnregistered;
        }
        if (input.ValueSchema is null)
            return rule.AllowsCurrentRead(input.Quantity, input.RequiredCapability, null)
                ? Applies(rule, input.RequiredCapability, input, assetClass) : QuantityUnregistered;
        if (rule.AllowsScalarCurrentDeclaration(input.Quantity, input.RequiredCapability, RootType(input.ValueSchema)))
            return Applies(rule, input.RequiredCapability, input, assetClass);
        // A structured declaration is supported when the provider registers that quantity with this exact capability and schema id.
        if (input.RequiredCapability == AdapterReadRules.StructuredCurrentCapability)
            return rule.AllowsCurrentRead(input.Quantity, input.RequiredCapability, input.ValueSchema.SchemaId)
                ? Applies(rule, input.RequiredCapability, input, assetClass) : QuantityUnregistered;
        if (!AdapterReadRules.IsScalarCapability(input.RequiredCapability)) return CapabilityUnsupported;
        if (RootType(input.ValueSchema) != "number") return ValueTypeUnsupported;
        return QuantityUnregistered;
    }

    /// <summary>
    /// The adapter's own applicability for the reading (a ForeSite surveillance value exists only for the well types ForeSite
    /// lists), judged against the asset's class when it is known. A current read with no capability is the adapter's
    /// <c>engineering.current</c> reading.
    /// </summary>
    private static string? Applies(AdapterReadRule rule, string? capability, LogicDataRequirement input, string? assetClass) =>
        rule.AppliesToClass(capability ?? AdapterReadRules.EngineeringCurrentCapability, input.Quantity, assetClass)
            ? null : AssetClassUnsupported;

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
    /// The asset's class in the rule's classification: the text of the attribute discovery recorded for it (for ForeSite, the
    /// "wellType" abbreviation such as "RRL"), or null when the asset type has no classification or the asset has no such
    /// attribute. Shared by live preview and configured-logic input resolution so both judge applicability the same way.
    /// </summary>
    public static string? AssetClass(AdapterReadRule? rule, string? attributeValuesJson) =>
        rule?.Classification is { } classification ? AttributeText(attributeValuesJson, classification.AttributeKey) : null;

    /// <summary>
    /// A text attribute of an asset, or null when the asset has no such attribute, it is blank or not text, or the attributes are
    /// not well-formed JSON.
    /// </summary>
    public static string? AttributeText(string? attributeValuesJson, string key)
    {
        if (string.IsNullOrWhiteSpace(attributeValuesJson)) return null;
        try
        {
            using var document = JsonDocument.Parse(attributeValuesJson);
            return document.RootElement.ValueKind == JsonValueKind.Object &&
                document.RootElement.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String
                ? value.GetString() is { Length: > 0 } text ? text : null
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
