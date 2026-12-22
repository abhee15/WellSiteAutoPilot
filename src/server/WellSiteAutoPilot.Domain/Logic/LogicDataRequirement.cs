using System.Text.Json.Serialization;

namespace WellSiteAutoPilot.Domain.Logic;

/// <summary>
/// One value a module reads. A History input reduces the last WindowMinutes of one quantity with Aggregation into that value,
/// counting only samples that satisfy the Where expression over the sample's value; WindowMinutesFrom names a setting
/// that chooses the window instead, in that setting's unit (WindowSettingUnit, min or h; minutes when absent), and then
/// WindowMinutes, when present, is the window used when the setting has no value. An executable manifest states both from
/// the setting's declaration, so a run needs nothing else to resolve the window. It is refused when the window holds fewer than MinimumSamples usable samples or its first
/// sample leaves less than MinimumCoveragePercent of the window covered (defaults apply when absent). Alias is the name its
/// rules use when the quantity alone is ambiguous, for example a current and a daily reading of the same field.
/// A Required of false makes the input optional, and a Values list makes it an enum of text.
/// </summary>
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
    int? MinimumCoveragePercent = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool? Required = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<string>? Values = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? WindowMinutesFrom = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Where = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? WindowSettingUnit = null)
{
    [JsonIgnore]
    public string Name => string.IsNullOrWhiteSpace(Alias) ? Quantity : Alias;

    [JsonIgnore]
    public bool IsRequired => Required != false;

    [JsonIgnore]
    public bool IsEnum => Values is not null;
}
