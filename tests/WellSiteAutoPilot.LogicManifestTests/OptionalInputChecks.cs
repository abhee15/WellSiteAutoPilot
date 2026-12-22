using WellSiteAutoPilot.Integration.Contracts.Providers;
using WellSiteAutoPilot.Application.Logic;
using WellSiteAutoPilot.Domain.Logic;

/// <summary>
/// P241: the shared rule behind assignment, live preview and the worker. An optional input is waived only when the
/// runtime leaves missing optional inputs out (a rules module, or a .NET code module built for SDK 1.4.0 or later) and the
/// provider never reports it for the well; every other support problem still blocks, and every other runtime still needs
/// every input.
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
        if (!OptionalInputs.HonouredBy(Manifest("wsa.declarative.rules.v2")))
            throw new InvalidOperationException("A rules module that makes several decisions must honour optional inputs.");
        foreach (var entryPoint in new[] { "wsa.declarative.threshold.v1", "wsa.declarative.difference.v1", "main:run", "WSA.DECLARATIVE.RULES.V1", "wsa.declarative.rules.v3" })
            if (OptionalInputs.HonouredBy(Manifest(entryPoint)))
                throw new InvalidOperationException($"Entry point '{entryPoint}' needs every input, so it must not honour optional.");

        // A .NET code module built for the SDK that hands a module its inputs as declared (one written from rules, for
        // example) honours optional inputs too; a module built for an older SDK, a structured module and the platform's other
        // declarative modules keep the contract they were written against.
        LogicModuleManifest Code(string sdk, int manifestVersion = 1) =>
            Manifest("Acme.Module") with { MinimumSdkVersion = sdk, ManifestVersion = manifestVersion };
        foreach (var honouring in new[] { Code(OptionalInputs.DeclaredInputsSdkVersion), Code("1.10.0"), Code("2.0.0"), Code("1.4.0", 3) })
            if (!OptionalInputs.HonouredBy(honouring) || !OptionalInputs.ReceivesDeclaredInputs(honouring))
                throw new InvalidOperationException($"A code module needing SDK {honouring.MinimumSdkVersion} must receive its inputs as declared.");
        foreach (var older in new[]
                 {
                     Code("1.3.9"), Code("1.4.0-beta.1"), Code("1.0.0"), Code("1.4.0", 2), Code("1.4"),
                     Manifest(DeclarativeThresholdModule.EntryPoint) with { MinimumSdkVersion = "1.4.0" },
                     Code("1.4.0") with { Runtime = LogicRuntimeKind.Python }
                 })
            if (OptionalInputs.HonouredBy(older) || OptionalInputs.ReceivesDeclaredInputs(older))
                throw new InvalidOperationException($"{older.EntryPoint} needing SDK {older.MinimumSdkVersion} ({older.Runtime}, manifest {older.ManifestVersion}) must need every input.");
        if (OptionalInputs.ReceivesDeclaredInputs(Manifest("wsa.declarative.rules.v1") with { MinimumSdkVersion = "1.4.0" }))
            throw new InvalidOperationException("A rules module honours optional inputs through its own entry point, not as a code module.");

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
        // Platform codes keep a fixed meaning; every provider code means only what its adapter's description declares.
        foreach (var code in new[] { "EXECUTION_INPUT_WELL_TEST_MISSING", "EXECUTION_INPUT_SETPOINT_MISSING", "EXECUTION_INPUT_HISTORY_EMPTY" })
            if (AdapterReadFailures.Meaning(null, code) != AdapterReadFailureMeaning.NoValue) throw new InvalidOperationException($"{code} must count as a missing value.");
        if (AdapterReadFailures.Meaning(null, "EXECUTION_INPUT_WELL_TEST_NOT_VALID") != AdapterReadFailureMeaning.InvalidValue)
            throw new InvalidOperationException("An invalid well test must not count as a missing value.");
        var adapter = Describe([new("ACME_EMPTY", AdapterReadFailureMeaning.NoValue), new("ACME_BAD", AdapterReadFailureMeaning.InvalidValue),
            new("ACME_NOT_SERVED", AdapterReadFailureMeaning.NotServed)]);
        if (AdapterReadFailures.Meaning(adapter, "ACME_EMPTY") != AdapterReadFailureMeaning.NoValue) throw new InvalidOperationException("A declared no-value code was not read.");
        if (AdapterReadFailures.Meaning(adapter, "ACME_BAD") != AdapterReadFailureMeaning.InvalidValue) throw new InvalidOperationException("A declared invalid-value code was not read.");
        if (AdapterReadFailures.Meaning(adapter, "ACME_NOT_SERVED") != AdapterReadFailureMeaning.NotServed) throw new InvalidOperationException("A declared not-served code was not read.");
        foreach (var code in new[] { "ACME_UNAVAILABLE", "acme_empty", "FORESITE_MEASUREMENT_MISSING", "", null })
            if (AdapterReadFailures.Meaning(adapter, code) is not null) throw new InvalidOperationException($"{code ?? "null"} must have no meaning for an adapter that never declared it.");
        if (AdapterReadFailures.Meaning(null, "ACME_EMPTY") is not null) throw new InvalidOperationException("A provider code must mean nothing without its adapter.");
        var readRules = AdapterReadRuleSet.From([adapter]);
        if (readRules.FailureMeaning("acme", "ACME_EMPTY") != AdapterReadFailureMeaning.NoValue || readRules.FailureMeaning("other", "ACME_EMPTY") is not null)
            throw new InvalidOperationException("The read rules must answer failure meanings per adapter.");
        if (AdapterReadRuleSet.Unavailable(() => new InvalidOperationException("down")).FailureMeaning("acme", "EXECUTION_INPUT_SETPOINT_MISSING") != AdapterReadFailureMeaning.NoValue)
            throw new InvalidOperationException("Platform codes must keep their meaning while adapter descriptions are unavailable.");

        // A description that misdeclares its failures is refused before it can change what a run skips.
        ExpectProblem(Describe([new("EXECUTION_INPUT_SETPOINT_MISSING", AdapterReadFailureMeaning.InvalidValue)]), "platform");
        ExpectProblem(Describe([new("acme lower", AdapterReadFailureMeaning.NoValue)]), "code");
        ExpectProblem(Describe([new("ACME_TWICE", AdapterReadFailureMeaning.NoValue), new("ACME_TWICE", AdapterReadFailureMeaning.InvalidValue)]), "more than once");
        ExpectProblem(Describe([new("ACME_ODD", (AdapterReadFailureMeaning)9)]), "meaning");
        ExpectProblem(Describe([.. Enumerable.Range(0, AdapterReadFailures.MaximumDeclared + 1).Select(index => new AdapterReadFailure($"ACME_{index}", AdapterReadFailureMeaning.NoValue))]), "at most");
        if (AdapterReadFailures.Problems(adapter).Any()) throw new InvalidOperationException("A well-formed failure list was refused.");
    }

    private static void ExpectProblem(AdapterDescriptor descriptor, string fragment)
    {
        var problems = AdapterReadFailures.Problems(descriptor).ToArray();
        if (!problems.Any(problem => problem.Contains(fragment, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException($"Expected a read failure problem mentioning '{fragment}', got: {string.Join(" | ", problems)}");
    }

    private static AdapterDescriptor Describe(IReadOnlyList<AdapterReadFailure> failures) =>
        new("acme", "Acme", "Made up for this check.", 1, [], [], ReadFailures: failures);

    private static LogicModuleManifest Manifest(string entryPoint) =>
        new(1, "acme.optional", "1.0.0", "Optional", "Acme", LogicRuntimeKind.DotNet, ExecutionProfile.ScheduledOneShot,
            entryPoint, "1.0.0", [new LogicAssetRequirement("well", 1, 1, "well", [])], [], []);
}
