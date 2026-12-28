using WellSiteAutoPilot.Domain.Logic;
using WellSiteAutoPilot.Failures;
using WellSiteAutoPilot.ModuleSdk;

namespace WellSiteAutoPilot.Application.Logic;

/// <summary>Reviewed input policy, shared by the production worker and trusted offline host.</summary>
public static class LogicModuleInputValidation
{
    public static void Validate(LogicInputValue input, LogicDataRequirement requirement, DateTimeOffset evaluationTimeUtc)
        => ValidateObservation(input.Quantity, input.Unit, input.TimestampUtc, input.Quality, requirement, evaluationTimeUtc);

    public static void ValidateObservation(string quantity, string? unit, DateTimeOffset timestampUtc,
        string quality, LogicDataRequirement requirement, DateTimeOffset evaluationTimeUtc)
    {
        if (requirement.Access is not ("Current" or "History")) Fail("EXECUTION_INPUT_ACCESS_UNSUPPORTED");
        if (timestampUtc == default) Fail("EXECUTION_INPUT_TIMESTAMP_INVALID");
        if (!string.Equals(quantity, requirement.Quantity, StringComparison.OrdinalIgnoreCase))
            Fail("EXECUTION_INPUT_QUANTITY_MISMATCH");
        // The quantity matched, so only the unit differs: a separate reason tells the author which declaration to fix.
        if (requirement.CanonicalUnit is not null && !string.Equals(unit, requirement.CanonicalUnit, StringComparison.OrdinalIgnoreCase))
            Fail("EXECUTION_INPUT_UNIT_MISMATCH");
        if (!string.Equals(quality, "Good", StringComparison.OrdinalIgnoreCase) &&
            !(requirement.AllowUncertainQuality && string.Equals(quality, "Uncertain", StringComparison.OrdinalIgnoreCase)))
            Fail("EXECUTION_INPUT_QUALITY_REJECTED");
        if (timestampUtc > evaluationTimeUtc.AddSeconds(30)) Fail("EXECUTION_INPUT_FUTURE");
        if (requirement.MaximumAgeSeconds is > 0 &&
            evaluationTimeUtc - timestampUtc > TimeSpan.FromSeconds(requirement.MaximumAgeSeconds.Value))
            Fail("EXECUTION_INPUT_STALE");
    }

    /// <summary>The longest unit label the platform carries, as the Gateway bounds a reported unit.</summary>
    public const int MaximumUnitLength = 32;

    /// <summary>
    /// A unit as evidence to show people: the label a provider reported, when it is one short line of plain text; else null.
    /// It is provider text, so it is held to the provider-message form (ADR-014) and never interpreted.
    /// </summary>
    public static string? UnitLabel(string? unit) =>
        unit?.Trim() is { Length: > 0 and <= MaximumUnitLength } label && ProviderMessages.IsNormalized(label) ? label : null;

    private static void Fail(string code) => throw new WellSiteAutoPilotException(code, FailureKind.Validation,
        "Execution input did not satisfy its declared requirements.");
}

/// <summary>
/// The two units behind <c>EXECUTION_INPUT_UNIT_MISMATCH</c>: what the provider reported and what the module declared, so the
/// author is told which declaration to change (gap 62). Provider neutral: it compares labels and knows no provider's spellings;
/// an adapter that recognises another spelling of the declared unit answers in the declared one.
/// </summary>
public sealed record InputUnitMismatch(string Reported, string Declared)
{
    /// <summary>The units when <paramref name="code"/> is a unit mismatch and both are known and showable; otherwise null.</summary>
    public static InputUnitMismatch? Of(string code, string? reportedUnit, string? declaredUnit) =>
        code == "EXECUTION_INPUT_UNIT_MISMATCH" && LogicModuleInputValidation.UnitLabel(reportedUnit) is { } reported &&
        LogicModuleInputValidation.UnitLabel(declaredUnit) is { } declared
            ? new(reported, declared)
            : null;
}
