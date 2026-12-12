namespace WellSiteAutoPilot.Integration.Contracts.Providers;

public sealed record LatestWellTestReadRequest(string AssetExternalId);

/// <summary>A provider's latest reported test. Its presence does not establish eligibility for evaluation.</summary>
public sealed record LatestWellTestResult(string AssetExternalId, WellTestRecord? Test, DateTimeOffset RetrievedAtUtc, string Source);

public sealed record WellTestRecord(string Id, DateTimeOffset? SampleDate, DateTimeOffset? TestEndDate,
    string? Status, WellTestValidation Validation)
{
    /// <summary>Recognized source fields with numeric values on this report. Presence conveys no eligibility or units.</summary>
    public IReadOnlyList<string>? ReportedQuantityFields { get; init; }

    /// <summary>Reported numeric values with the unit the provider states for them; a unit is null when the provider did not state one.</summary>
    public IReadOnlyList<WellTestQuantity>? Quantities { get; init; }
}

public sealed record WellTestQuantity(string Name, decimal Value, string? UnitKey);

public sealed record WellTestValidation(string? ClassificationCode, string? ClassificationDescription,
    string? Code, string? Description);

public static class ForeSiteLatestWellTestContract
{
    public const string OperationKey = "well-test.latest-reported";
    public const string Version = "1.0";

    /// <summary>
    /// The numeric fields of ForeSite's own well test record (<c>WellTestDTO</c>) that this adapter offers as readable
    /// quantities. ForeSite does not keep a separate table of "which field applies to which well type"; which of these
    /// are actually populated on a given well's tests is read off the test record itself (see
    /// <see cref="WellTestRecord.ReportedQuantityFields"/>), which is how live probing found 10-26 populated fields per
    /// well type even though every well type shares this same field catalogue. Excluded on purpose: identity and
    /// classification fields (Id, WellId, SPTCode, Status, ...), non-numeric fields, and the six "Model*" tuning-model
    /// counterparts of LFactor, ReservoirPressure, ProductivityIndex, DarcyFlowCoefficient, UpstrokeTuningFactor and
    /// FallTuningFactor (model-side comparison values, not reported test results).
    /// </summary>
    public static IReadOnlyList<string> QuantityFields { get; } = Array.AsReadOnly(new[]
    {
        "Oil", "Gas", "Water", "Steam", "TotalFluid", "WaterCut", "WaterGasRatio", "GLR", "GOR", "producedGOR", "CGR",
        "OilGravity", "GasGravity", "InjectionGasGravity", "WaterGravity", "LabResultWaterGravity", "UserDefinedWaterGravity",
        "StrokePerMinute", "PumpEfficiency", "AverageCasingPressure", "MaximumCasingPressure", "MinimumCasingPressure",
        "AverageTubingPressure", "MaximumTubingPressure", "MinimumTubingPressure", "PumpIntakePressure",
        "AverageTubingTemperature", "AverageFluidAbovePump", "GasFreeLiquid", "PumpingHours", "TestDuration",
        "GasInjectionRate", "TotalGasRate", "InjectionGLR", "PumpDischargePressure", "GaugePressure", "GaugeTemperature",
        "LFactor", "ReservoirPressure", "ProductivityIndex", "InjectivityIndex", "DarcyFlowCoefficient",
        "FlowingBottomholePressure", "BottomholeAssemblyPressure", "ChokeSize", "FlowLinePressure", "OrificeSize",
        "SeparatorPressure", "SeparatorTemperature", "Frequency", "ChokeDFactor", "PumpWearFactor", "MinimumLoadFactor",
        "MotorVolts", "MotorCurrent", "BuildTime", "AfterFlowTime", "FallTime", "RiseTime", "CycleTime",
        "CycleSlugVolume", "CycleGasVolume", "CycleOilVolume", "CycleWaterVolume", "RunTime", "PumpSpeed", "PumpTorque",
        "PolishedRodTorque", "RateFactor", "FrictionFactor", "TorqueFactor", "FlowLineTemperature",
        "CalcPumpIntakePressure", "CalcPumpDischargePressure", "TotalDynamicHead", "IntakeTemperature", "MotorTemperature",
        "TotalInjectedFluid", "InjectedFluidAPI", "InjectedFluidBSW", "TotalReturnedFluid", "ReturnFluidAPI",
        "ReturnFluidBSW", "LiquidLoadingMaxDepth", "LiquidLoadingMinDepth", "LiquidLoadingCriticalGasRate",
        "LiquidLoadingCriticalInjectionGasRate", "TechnicalLimit", "OilTechnicalLimit", "WaterTechnicalLimit",
        "GasTechnicalLimit", "SteamTechnicalLimit", "TubingGradient", "FormationGLR", "PumpVerticalDepth",
        "AverageOilDensity", "HydrostaticLossFraction", "FluidLevel", "Salinity", "LabResultSalinity",
        "UserDefinedSalinity", "UpstrokeTuningFactor", "FallTuningFactor"
    });
}
