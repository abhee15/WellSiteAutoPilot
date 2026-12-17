using WellSiteAutoPilot.Application.Logic;
using WellSiteAutoPilot.Domain.Logic;

/// <summary>
/// P241: the shared rule behind assignment, live preview and the worker. An optional input is waived only when the
/// runtime leaves missing optional inputs out (a rules module) and the provider never reports it for the well; every
/// other support problem still blocks, and every other runtime still needs every input.
/// </summary>
internal static class OptionalInputChecks
{
    private static readonly string[] NotReported = [GuidedInputSupport.AssetClassUnsupported, GuidedInputSupport.NoApplicableQuantities];

    private static readonly string[] Mismatches =
    [
        GuidedInputSupport.Generic, GuidedInputSupport.AccessUnsupported, GuidedInputSupport.AdapterMismatch,
        GuidedInputSupport.CapabilityUnsupported, GuidedInputSupport.ValueTypeUnsupported, GuidedInputSupport.QuantityUnregistered
    ];

    public static void Run()
    {
        var required = new LogicDataRequirement("motorAmps", "well", "MotorAmps", "Current", "A", 300, false);
        var explicitRequired = required with { Required = true };
        var optional = required with { Required = false };

        var rules = Manifest("wsa.declarative.rules.v1");
        if (!OptionalInputs.HonouredBy(rules)) throw new InvalidOperationException("A rules module must honour optional inputs.");
        foreach (var entryPoint in new[] { "wsa.declarative.threshold.v1", "wsa.declarative.difference.v1", "main:run", "WSA.DECLARATIVE.RULES.V1" })
            if (OptionalInputs.HonouredBy(Manifest(entryPoint)))
                throw new InvalidOperationException($"Entry point '{entryPoint}' needs every input, so it must not honour optional.");

        foreach (var honoured in new[] { true, false })
        {
            if (OptionalInputs.MayBeAbsent(required, honoured) || OptionalInputs.MayBeAbsent(explicitRequired, honoured))
                throw new InvalidOperationException("A required input was allowed to be absent.");
            if (OptionalInputs.MayBeAbsent(optional, honoured) != honoured)
                throw new InvalidOperationException("An optional input's absence did not follow whether its runtime honours it.");
            foreach (var reason in NotReported.Concat(Mismatches))
            {
                if (!OptionalInputs.Blocks(required, reason, honoured) || !OptionalInputs.Blocks(explicitRequired, reason, honoured))
                    throw new InvalidOperationException($"A required input was not blocked by {reason}.");
                var waived = honoured && NotReported.Contains(reason);
                if (OptionalInputs.Blocks(optional, reason, honoured) == waived)
                    throw new InvalidOperationException($"An optional input was judged wrongly for {reason} (honoured: {honoured}).");
            }
        }

        foreach (var reason in NotReported)
            if (!OptionalInputs.IsNotReported(reason)) throw new InvalidOperationException($"{reason} must count as not reported.");
        foreach (var reason in Mismatches)
            if (OptionalInputs.IsNotReported(reason)) throw new InvalidOperationException($"{reason} is a mismatch, not a fact about the well.");
        foreach (var blank in new[] { "", " " })
        {
            try { OptionalInputs.Blocks(optional, blank, true); }
            catch (ArgumentException) { continue; }
            throw new InvalidOperationException("A blank support reason was accepted.");
        }

        // Only "the provider had no value" may be skipped at run time; a refused or broken read still fails the run.
        foreach (var code in new[] { "FORESITE_MEASUREMENT_MISSING", "EXECUTION_INPUT_WELL_TEST_MISSING", "EXECUTION_INPUT_SETPOINT_MISSING",
                     "EXECUTION_INPUT_HISTORY_EMPTY", "CYGNET_POINT_NO_VALUE", "CYGNET_POINT_NOT_FOUND" })
            if (!OptionalInputs.MissingValueCodes.Contains(code)) throw new InvalidOperationException($"{code} must count as a missing value.");
        foreach (var code in new[] { "FORESITE_UNAVAILABLE", "FORESITE_AUTHENTICATION_FAILED", "EXECUTION_INPUT_QUALITY_REJECTED", "foresite_measurement_missing" })
            if (OptionalInputs.MissingValueCodes.Contains(code)) throw new InvalidOperationException($"{code} must not count as a missing value.");
    }

    private static LogicModuleManifest Manifest(string entryPoint) =>
        new(1, "acme.optional", "1.0.0", "Optional", "Acme", LogicRuntimeKind.DotNet, ExecutionProfile.ScheduledOneShot,
            entryPoint, "1.0.0", [new LogicAssetRequirement("well", 1, 1, "well", [])], [], []);
}
