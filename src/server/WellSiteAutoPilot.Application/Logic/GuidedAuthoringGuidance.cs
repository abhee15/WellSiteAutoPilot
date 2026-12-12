using WellSiteAutoPilot.Integration.Contracts.Providers;

namespace WellSiteAutoPilot.Application.Logic;

/// <summary>One ForeSite surveillance quantity and the well types ForeSite ever reports it for.</summary>
public sealed record GuidedReadingGuidance(string Quantity, IReadOnlyList<string> WellTypes);

/// <summary>One ForeSite setpoint catalogue entry, for authoring-time guidance before any asset is chosen.</summary>
public sealed record GuidedSetpointGuidance(string Quantity, string ElementId, string? Group, bool Writable, bool Provisional);

/// <summary>
/// Exposes ForeSite's provider-owned, asset-independent catalogues (<see cref="ForeSiteSurveillanceCatalogue"/>,
/// <see cref="ForeSiteSetpointContract"/>) as advisory guidance for the reading and setpoint pickers while a module
/// is authored and no asset exists yet (P222/P226). This is never a hard check: whether a specific well actually
/// reports a quantity is decided by well type and the provider's live data, not by this static list.
/// </summary>
public static class GuidedAuthoringGuidance
{
    public static IReadOnlyList<GuidedReadingGuidance> Readings { get; } =
        ForeSiteSurveillanceCatalogue.All.Select(item => new GuidedReadingGuidance(item.Quantity, item.WellTypes)).ToArray();

    public static IReadOnlyList<GuidedSetpointGuidance> Setpoints { get; } =
        ForeSiteSetpointContract.Catalogue
            .Select(item => new GuidedSetpointGuidance(item.Quantity, item.ElementId, item.Group, item.Writable, item.Provisional))
            .ToArray();
}
