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

    /// <summary>Null when the input can be checked on this connection; otherwise the reason code.</summary>
    public static string? UnsupportedReason(string? requiredAdapterKey, string adapterKey, AdapterReadRule? rule, string resourceKind,
        LogicDataRequirement input)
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
            return rule.AllowsHistoryRead(input.Quantity) && HistoryAggregation.IsValidDeclaration(input.WindowMinutes,
                input.Aggregation, input.MinimumSamples, input.MinimumCoveragePercent, input.WindowMinutesFrom, input.Where)
                ? null : QuantityUnregistered;
        }
        if (input.ValueSchema is null)
            return rule.AllowsCurrentRead(input.Quantity, input.RequiredCapability, null) ? null : QuantityUnregistered;
        if (rule.AllowsScalarCurrentDeclaration(input.Quantity, input.RequiredCapability, RootType(input.ValueSchema))) return null;
        // A structured declaration is supported when the provider registers that quantity with this exact capability and schema id.
        if (input.RequiredCapability == AdapterReadRules.StructuredCurrentCapability)
            return rule.AllowsCurrentRead(input.Quantity, input.RequiredCapability, input.ValueSchema.SchemaId) ? null : QuantityUnregistered;
        if (!AdapterReadRules.IsScalarCapability(input.RequiredCapability)) return CapabilityUnsupported;
        if (RootType(input.ValueSchema) != "number") return ValueTypeUnsupported;
        return QuantityUnregistered;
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
}
