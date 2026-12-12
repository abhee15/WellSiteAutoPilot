using WellSiteAutoPilot.Integration.Contracts.Providers;

namespace WellSiteAutoPilot.Integration.CygNet.Adapter;

/// <summary>
/// Optional typed DDS data-group capability: a controller setpoint's configured value, read from the device's data
/// group transactions (not a point, not a controller poll). Absence means unsupported, never a current-value fallback.
/// </summary>
public interface ICygNetDataGroupClient
{
    Task<EngineeringValue> ReadSetpointAsync(CygNetConnection connection, CygNetFacilityTag facility,
        SetpointQuantity target, CancellationToken cancellationToken);
}
