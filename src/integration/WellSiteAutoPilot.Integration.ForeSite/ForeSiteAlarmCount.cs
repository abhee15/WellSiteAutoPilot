using WellSiteAutoPilot.Integration.Contracts.Providers;

namespace WellSiteAutoPilot.Integration.ForeSite;

/// <summary>The number of active alarms on a well (or of one alarm type), read from ForeSite's current alarm records and stamped at the read.</summary>
public static class ForeSiteAlarmCountValue
{
    public const string Source = "foresite:current-alarms";
    public const string TimestampKind = "RetrievalTime";

    public static async Task<EngineeringValue> ReadAsync(ForeSiteSession session, string externalId, string quantity,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        if (!ForeSiteAlarmContract.TryParseCount(quantity, out var typeId))
            throw new ForeSiteMeasurementException("FORESITE_QUANTITY_UNSUPPORTED");
        var result = await new ForeSiteActiveAlarmReader(session).ReadAsync(new(externalId), cancellationToken);
        var count = typeId is { } type ? result.Alarms.Count(alarm => alarm.TypeId == type) : result.Alarms.Count;
        // The provider gives an alarm list no quality of its own, so the count stays Uncertain like a configured setpoint.
        return new(quantity, count, ForeSiteAlarmContract.CountUnit, result.RetrievedAtUtc, "Uncertain", Source,
            result.RetrievedAtUtc, TimestampKind);
    }
}

/// <summary>The active-alarm count operation, so authors can pick it from the provider's list.</summary>
internal static class ForeSiteAlarmCountOperations
{
    public static AdapterOperationDescriptor Count { get; } = new AdapterOperationDescriptor(
        "alarm.active-count", "Active alarm count",
        "How many alarm records ForeSite reports active on the well, suppressed ones included. A module may name ActiveAlarmCount:{typeId} to count one alarm type.",
        ProviderCapabilityKind.CurrentData, AdapterReadRules.EngineeringAlarmCapability, "1.0",
        EngineeringOperationSchemas.CurrentRequest, EngineeringOperationSchemas.CurrentResponse,
        "Read time: the alarm list is a current snapshot and an alarm's start time says nothing about the age of the read. Set a short maximum age.",
        "The count carries no verified quality; values are Uncertain. More alarms than the provider reply limit fail the read instead of under-counting.",
        new(1, MeasurementPayloadLimits.MaximumValueBytes, MeasurementPayloadLimits.MaximumReplyBytes, MeasurementReadBudgets.GatewayMaximumSeconds),
        ForeSiteAlarmContract.CountQuantity, ForeSiteAdapter.WellResourceKind) with { Documentation = ForeSiteReference.AlarmCount(ForeSiteAlarmContract.CountQuantity) };

    /// <summary>The count of one alarm type, ActiveAlarmCount:{typeId}: a family of readings, one per provider alarm type.</summary>
    public static AdapterOperationDescriptor CountOfType { get; } = Count with
    {
        Key = "alarm.active-count-of-type", DisplayName = "Active alarm count of one type",
        Description = "How many alarm records of one provider alarm type ForeSite reports active on the well, suppressed ones included. Name it ActiveAlarmCount:{typeId}.",
        Quantity = ForeSiteAlarmContract.CountOfType(12), QuantityPattern = ForeSiteAlarmContract.TypeCountPattern,
        Documentation = ForeSiteReference.AlarmCount(ForeSiteAlarmContract.CountOfType(12))
    };
}
