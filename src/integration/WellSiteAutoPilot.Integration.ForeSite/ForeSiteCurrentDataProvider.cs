using WellSiteAutoPilot.Integration.Contracts.Providers;

namespace WellSiteAutoPilot.Integration.ForeSite;

/// <summary>Existing typed current-read boundary over the same authenticated ForeSite session and parsers.</summary>
public sealed class ForeSiteCurrentDataProvider(ForeSiteSession session) : ICurrentDataProvider
{
    public async ValueTask<EngineeringValue> GetCurrentAsync(string assetExternalId, string quantity,
        CancellationToken cancellationToken = default) => quantity switch
        {
            ForeSiteCards.Quantity => await ForeSiteCards.ReadAsync(session, assetExternalId, cancellationToken),
            // A catalogued quantity is a controller-scan value; any other provider field is a production-day value.
            _ when ForeSiteSurveillanceCatalogue.Find(quantity) is not null =>
                await ForeSiteMeasurements.ReadAsync(session, assetExternalId, quantity, cancellationToken),
            _ => await ForeSiteLatestDailyValue.ReadAsync(session, assetExternalId, quantity, TimeProvider.System, cancellationToken)
        };

    /// <summary>
    /// A daily, well-test, setpoint, alarm or attribute declaration reads that record even when a controller field shares its name; any other
    /// declaration keeps the name-based routing above.
    /// </summary>
    public async ValueTask<EngineeringValue> GetCurrentAsync(string assetExternalId, string quantity, string? capability,
        CancellationToken cancellationToken = default) => capability switch
        {
            AdapterReadRules.EngineeringDailyCapability =>
                await ForeSiteLatestDailyValue.ReadAsync(session, assetExternalId, quantity, TimeProvider.System, cancellationToken),
            AdapterReadRules.EngineeringWellTestCapability =>
                await ForeSiteLatestWellTestValue.ReadAsync(session, assetExternalId, quantity, cancellationToken),
            AdapterReadRules.EngineeringWellTestValidCapability =>
                await ForeSiteLatestWellTestValue.ReadValidAsync(session, assetExternalId, quantity, cancellationToken),
            AdapterReadRules.EngineeringSetpointCapability =>
                await ForeSiteSetpointValue.ReadAsync(session, assetExternalId, quantity, TimeProvider.System, cancellationToken),
            AdapterReadRules.EngineeringAlarmCapability =>
                await ForeSiteAlarmCountValue.ReadAsync(session, assetExternalId, quantity, cancellationToken),
            AdapterReadRules.AssetAttributeCapability =>
                await ForeSiteAssetAttributes.ReadAsync(session, assetExternalId, quantity, TimeProvider.System, cancellationToken),
            _ => await GetCurrentAsync(assetExternalId, quantity, cancellationToken)
        };

    /// <summary>Read catalogued controller quantities from one native status document.</summary>
    public Task<IReadOnlyDictionary<string, EngineeringValue>> GetCurrentSnapshotAsync(
        string assetExternalId, IReadOnlyCollection<string> quantities,
        CancellationToken cancellationToken = default) =>
        ForeSiteSurveillanceSnapshot.ReadAsync(session, assetExternalId, quantities, cancellationToken);
}
