using WellSiteAutoPilot.Domain.Logic;

namespace WellSiteAutoPilot.Application.Logic;

/// <summary>
/// The one place that decides when a declared input may be absent from a run. Assignment, live preview and the worker
/// all ask here, so what an author sees before saving is what a run does (P241). A rules module honours Required = false:
/// its evaluator leaves the input out and lets hasValue() test it. So does a .NET code module built for SDK
/// <see cref="DeclaredInputsSdkVersion"/> or later, such as one generated from rules, because that SDK's contract hands a
/// module its inputs as its manifest declares them. Every other runtime needs every declared input, so an optional mark on
/// its manifest changes nothing. Which read failures mean "no value" is the adapter's to say
/// (<see cref="WellSiteAutoPilot.Integration.Contracts.Providers.AdapterReadFailures"/>).
/// </summary>
public static class OptionalInputs
{
    /// <summary>
    /// The SDK contract from which a scalar .NET module receives its inputs as declared: an optional input with no value,
    /// and a required History input whose window is empty, are left out of the run, and an enum input arrives as text.
    /// Modules built for an older SDK keep the stricter contract they were written against.
    /// </summary>
    public const string DeclaredInputsSdkVersion = "1.4.0";

    /// <summary>True when the module's runtime leaves an optional input out instead of failing the run.</summary>
    public static bool HonouredBy(LogicModuleManifest manifest)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        return Rules.DeclarativeRulesModule.UsesEntryPoint(manifest) || ReceivesDeclaredInputs(manifest);
    }

    /// <summary>
    /// True for a scalar (manifest version 1 or 3) .NET code module whose manifest needs SDK
    /// <see cref="DeclaredInputsSdkVersion"/> or later. The platform's own declarative entry points keep their own rules,
    /// and a structured module (manifest version 2) reads typed inputs through its own host.
    /// </summary>
    public static bool ReceivesDeclaredInputs(LogicModuleManifest manifest)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        return manifest.Runtime == LogicRuntimeKind.DotNet && manifest.ManifestVersion != 2 &&
            !DeclarativeThresholdModule.UsesReservedEntryPoint(manifest) &&
            LogicModuleSemanticVersion.TryParse(manifest.MinimumSdkVersion, out var needed) &&
            LogicModuleSemanticVersion.TryParse(DeclaredInputsSdkVersion, out var contract) &&
            needed!.CompareTo(contract) >= 0;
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
