using WellSiteAutoPilot.Domain.ConfiguredLogic;

namespace WellSiteAutoPilot.Application.ConfiguredLogic;

/// <summary>How one declared input stands on one selected asset when a module is assigned.</summary>
public enum ConfiguredLogicInputReadiness
{
    /// <summary>The input is read from the asset's connection.</summary>
    Ready = 1,

    /// <summary>
    /// The provider never reports this optional input for the asset, so runs leave it out and only hasValue() sees it.
    /// It stays bound, so a later change to the asset (its well type, say) needs no reassignment.
    /// </summary>
    NotReported,

    /// <summary>The input cannot be read for this asset. The assignment cannot be saved until the module or the asset changes.</summary>
    Unsupported
}

/// <summary>One input on one asset, with the reason code when it is not simply Ready.</summary>
public sealed record ConfiguredLogicInputCheck(
    string RequirementId, Guid AssetId, ConfiguredLogicInputReadiness Readiness, string? ReasonCode);

/// <summary>
/// The input check for an assignment: the data bindings to save, and every input on every selected asset. An
/// Unsupported input has no binding, so an assignment built from these bindings cannot be saved while one remains.
/// </summary>
public sealed record ConfiguredLogicInputResolution(
    IReadOnlyCollection<ConfiguredLogicDataBinding> DataBindings, IReadOnlyCollection<ConfiguredLogicInputCheck> Inputs)
{
    public bool IsComplete => Inputs.All(input => input.Readiness != ConfiguredLogicInputReadiness.Unsupported);
}
