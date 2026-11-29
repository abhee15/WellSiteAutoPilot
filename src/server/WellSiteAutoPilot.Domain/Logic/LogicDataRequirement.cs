using System.Text.Json.Serialization;

namespace WellSiteAutoPilot.Domain.Logic;

/// <summary>One value a module reads. A History input reduces the last WindowMinutes of one quantity with Aggregation into that value, and is refused when the window holds fewer than MinimumSamples usable samples or its first sample leaves less than MinimumCoveragePercent of the window covered (defaults apply when absent). Alias is the name its rules use when the quantity alone is ambiguous, for example a current and a daily reading of the same field.</summary>
public sealed record LogicDataRequirement(
    string Id,
    string AssetRole,
    string Quantity,
    string Access,
    string? CanonicalUnit,
    int? MaximumAgeSeconds,
    bool AllowUncertainQuality,
    LogicValueSchema? ValueSchema = null,
    string? RequiredCapability = null,
    string? Alias = null,
    int? WindowMinutes = null,
    string? Aggregation = null,
    int? MinimumSamples = null,
    int? MinimumCoveragePercent = null)
{
    [JsonIgnore]
    public string Name => string.IsNullOrWhiteSpace(Alias) ? Quantity : Alias;
}
