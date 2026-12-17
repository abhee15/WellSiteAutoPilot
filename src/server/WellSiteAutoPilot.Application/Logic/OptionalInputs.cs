using System.Collections.Frozen;
using WellSiteAutoPilot.Domain.Logic;

namespace WellSiteAutoPilot.Application.Logic;

/// <summary>
/// The one place that decides when a declared input may be absent from a run. Assignment, live preview and the worker
/// all ask here, so what an author sees before saving is what a run does (P241). Only a rules module honours
/// Required = false: its evaluator leaves the input out and lets hasValue() test it. Every other runtime needs every
/// declared input, so an optional mark on its manifest changes nothing.
/// </summary>
public static class OptionalInputs
{
    /// <summary>Read failures that mean the provider had no value for the input, as opposed to a bad or unreachable read.</summary>
    public static readonly FrozenSet<string> MissingValueCodes = new[]
    {
        "FORESITE_MEASUREMENT_MISSING", "EXECUTION_INPUT_WELL_TEST_MISSING", "EXECUTION_INPUT_SETPOINT_MISSING",
        "EXECUTION_INPUT_HISTORY_EMPTY", "CYGNET_POINT_NO_VALUE", "CYGNET_POINT_NOT_FOUND"
    }.ToFrozenSet(StringComparer.Ordinal);

    /// <summary>True when the module's runtime leaves an optional input out instead of failing the run.</summary>
    public static bool HonouredBy(LogicModuleManifest manifest)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        return Rules.DeclarativeRulesModule.UsesEntryPoint(manifest);
    }

    /// <summary>True when a run may go ahead without this input.</summary>
    public static bool MayBeAbsent(LogicDataRequirement input, bool optionalHonoured)
    {
        ArgumentNullException.ThrowIfNull(input);
        return optionalHonoured && !input.IsRequired;
    }

    /// <summary>
    /// True when a support reason says the provider never reports the input for this asset, rather than that the module
    /// and the connection disagree about how to read it.
    /// </summary>
    public static bool IsNotReported(string reason) =>
        reason is GuidedInputSupport.AssetClassUnsupported or GuidedInputSupport.NoApplicableQuantities;

    /// <summary>
    /// Whether a support reason stops the input: always, except when the provider never reports an input that the
    /// run may leave out. A module, adapter or value-type mismatch blocks an optional input too, because that is a
    /// mistake in the module rather than a fact about the well.
    /// </summary>
    public static bool Blocks(LogicDataRequirement input, string reason, bool optionalHonoured)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);
        return !(MayBeAbsent(input, optionalHonoured) && IsNotReported(reason));
    }
}
