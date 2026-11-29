namespace WellSiteAutoPilot.Integration.Contracts.Providers;

/// <summary>
/// One configured setpoint the platform can read. A quantity in a group other than the primary one is written
/// "GROUP:ElementId". Unit applies when the source states none. Provisional means the group, unit or meaning is not yet
/// confirmed against a controller, and the authoring catalogue says so.
/// </summary>
public sealed record ForeSiteSetpointEntry(string Quantity, string ElementId, string? Group, string? Unit, string Kind,
    IReadOnlyList<string>? Values, bool Writable, bool Provisional);

public static class ForeSiteSetpointContract
{
    public const string NumberKind = "number";
    public const string EnumKind = "enum";

    /// <summary>
    /// Element ids of the recorded standard "Basic SetPoints Configuration" group, then the group-qualified ones the legacy
    /// ports need. A controller may serve more and element ids vary by controller type, so an id it does not serve fails the
    /// read with EXECUTION_INPUT_SETPOINT_MISSING.
    /// </summary>
    public static IReadOnlyList<ForeSiteSetpointEntry> Catalogue { get; } = Array.AsReadOnly(new[]
    {
        Primary("POLoadSP", null), Primary("POPosSP", null), Primary("PODeadBand", null), Primary("HiHiLim", null),
        Primary("HiLim", null), Primary("LoLim", null), Primary("LoLoLim", null), Primary("MinLdSpan", null),
        Primary("VFDMinSPM", "spm"), Primary("VFDMaxSPM", "spm"), Primary("IdealPF", "%"), Primary("MinPFA", null),
        Grouped("UNICO", "UMINSPM", "spm"), Grouped("UNICO", "DMINSPM", "spm"), Grouped("UNICO", "UMAXSPM", "spm"),
        Grouped("UNICO", "DMAXSPM", "spm"), Grouped("UNICO", "TPMPFIL", "%"),
        Grouped("VSD_SPEED_CFG_2", "Sec4ScaSpd", null), Grouped("VSD_SPEED_CFG_2", "Sec5ScaSpd", null)
    });

    public static IReadOnlyList<string> Quantities { get; } = Array.AsReadOnly([.. Catalogue.Select(entry => entry.Quantity)]);

    public static ForeSiteSetpointEntry? Find(string? quantity) =>
        Catalogue.FirstOrDefault(entry => string.Equals(entry.Quantity, quantity, StringComparison.Ordinal));

    private static ForeSiteSetpointEntry Primary(string element, string? unit) =>
        new(element, element, null, unit, NumberKind, null, true, false);

    private static ForeSiteSetpointEntry Grouped(string group, string element, string? unit) =>
        new(group + ":" + element, element, group, unit, NumberKind, null, false, true);
}
