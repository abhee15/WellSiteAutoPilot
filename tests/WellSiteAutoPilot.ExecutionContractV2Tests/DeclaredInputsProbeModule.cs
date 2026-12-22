using WellSiteAutoPilot.ModuleSdk;
using WellSiteAutoPilot.ModuleSdk.Rules;

namespace WellSiteAutoPilot.ExecutionContractV2Tests;

/// <summary>
/// A code module written the way one generated from rules is: the logic of <see cref="RulesOptionalReadChecks"/> as formulas
/// in code, run by the SDK's rules host. The worker loads it from a package like any other .NET module.
/// </summary>
public sealed class DeclaredInputsProbeModule : ILogicModuleV1
{
    public const string ModuleId = "contract.declared-inputs";

    private static readonly RulesModuleShape Shape = new(new(ModuleId, "1.0.0"), "well",
        [new("fillage", "PumpFillage"), new("amps", "MotorAmps", Required: false)],
        new RulesProgram(
            [new RulesProgramSetting("LowFillage", Default: 70m, Minimum: 0m, Maximum: 100m)],
            [],
            [
                new RulesProgramRule("WithAmps",
                    RuleFormula.ForBool("PumpFillage < LowFillage and hasValue(MotorAmps)",
                        values => values.Number("PumpFillage") < values.Number("LowFillage") && values.Has("MotorAmps")),
                    "Low fillage at {MotorAmps} A.", "LOW_WITH_AMPS"),
                new RulesProgramRule("WithoutAmps",
                    RuleFormula.ForBool("PumpFillage < LowFillage and not hasValue(MotorAmps)",
                        values => values.Number("PumpFillage") < values.Number("LowFillage") && !values.Has("MotorAmps")),
                    "Low fillage, no amps reading.", "LOW_WITHOUT_AMPS")
            ]));

    public LogicModuleIdentity Identity => Shape.Identity;

    public ValueTask<LogicModuleExecutionResult> ExecuteAsync(LogicModuleExecutionContext context,
        CancellationToken cancellationToken = default) => RulesModuleHost.ExecuteAsync(Shape, context, cancellationToken);
}
