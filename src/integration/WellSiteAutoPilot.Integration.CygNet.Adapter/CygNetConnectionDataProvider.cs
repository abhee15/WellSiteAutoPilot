using WellSiteAutoPilot.Integration.Contracts.Providers;

namespace WellSiteAutoPilot.Integration.CygNet.Adapter;

/// <summary>Typed current-data boundary that retains the existing explicit Connection, scope and result checks.</summary>
public sealed class CygNetConnectionDataProvider(ICygNetClient client, CygNetConnection connection) : ICurrentDataProvider
{
    public async ValueTask<EngineeringValue> GetCurrentAsync(string assetExternalId, string quantity,
        CancellationToken cancellationToken = default) =>
        await GetCurrentAsync(assetExternalId, quantity, null, null, cancellationToken);

    /// <summary>Reads the value in the unit a module asked for, converting when the point reports another unit of the same kind.</summary>
    public async ValueTask<EngineeringValue> GetCurrentAsync(string assetExternalId, string quantity, string? unit,
        CancellationToken cancellationToken = default) =>
        await GetCurrentAsync(assetExternalId, quantity, unit, null, cancellationToken);

    /// <summary>A setpoint declaration reads a DDS data group directly; any other capability keeps the point-named read above.</summary>
    public async ValueTask<EngineeringValue> GetCurrentAsync(string assetExternalId, string quantity, string? unit, string? capability,
        CancellationToken cancellationToken = default) => capability switch
        {
            AdapterReadRules.EngineeringSetpointCapability =>
                await CygNetAdapter.ReadSetpointAsync(client, connection, assetExternalId, quantity, cancellationToken),
            _ => await CygNetAdapter.ReadCurrentAsync(client, connection, assetExternalId, quantity, unit, cancellationToken)
        };
}
