namespace WellSiteAutoPilot.Integration.Contracts.Providers;

public static class ForeSiteSetpointContract
{
    /// <summary>
    /// Numeric element ids of the recorded standard "Basic SetPoints Configuration" group. A controller may serve more
    /// and element ids vary by controller type, so an id it does not serve fails the read with EXECUTION_INPUT_SETPOINT_MISSING.
    /// </summary>
    public static IReadOnlyList<string> Quantities { get; } = Array.AsReadOnly(new[]
    {
        "POLoadSP", "POPosSP", "PODeadBand", "HiHiLim", "HiLim", "LoLim", "LoLoLim", "MinLdSpan", "VFDMinSPM", "VFDMaxSPM", "IdealPF", "MinPFA"
    });
}
