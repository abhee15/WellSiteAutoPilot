using WellSiteAutoPilot.Integration.Contracts.Providers;

namespace WellSiteAutoPilot.Application.Logic;

/// <summary>One ForeSite surveillance quantity and the well types ForeSite ever reports it for.</summary>
public sealed record GuidedReadingGuidance(string Quantity, IReadOnlyList<string> WellTypes);

/// <summary>
/// Exposes ForeSite's provider-owned, asset-independent reading catalogue (<see cref="ForeSiteSurveillanceCatalogue"/>)
/// as advisory guidance for the reading picker while a module is authored and no asset exists yet (P222/P226). This is
/// never a hard check: whether a specific well actually reports a quantity is decided by well type and the provider's
/// live data, not by this static list.
/// There is no equivalent setpoint catalogue: a typed <see cref="SetpointQuantity"/> declaration (P223/P225/P229) names a
/// controller data group and element directly, and whether that group/element exists, is writable, and its range are
/// found only when a real asset's data groups are read (at the configuration-time compatibility check or live preview),
/// never from a fixed list here.
/// </summary>
public static class GuidedAuthoringGuidance
{
    public static IReadOnlyList<GuidedReadingGuidance> Readings { get; } =
        ForeSiteSurveillanceCatalogue.All.Select(item => new GuidedReadingGuidance(item.Quantity, item.WellTypes)).ToArray();
}
