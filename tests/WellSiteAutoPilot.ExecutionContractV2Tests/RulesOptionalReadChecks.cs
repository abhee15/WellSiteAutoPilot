using WellSiteAutoPilot.Application.Logic;
using WellSiteAutoPilot.Application.Logic.Projects;
using WellSiteAutoPilot.Application.Logic.Rules;
using WellSiteAutoPilot.Domain.Logic;
using WellSiteAutoPilot.Failures;
using WellSiteAutoPilot.Integration.Contracts.Providers;
using WellSiteAutoPilot.Messaging.Contracts.Execution;
using WellSiteAutoPilot.ModuleBuild;
using WellSiteAutoPilot.ModuleSdk;
using WellSiteAutoPilot.Worker.DotNet.Execution;

namespace WellSiteAutoPilot.ExecutionContractV2Tests;

/// <summary>
/// P241: the hosted run reader leaves out an optional input the provider has no value for, so a rule's hasValue()
/// decides; a required input, or an optional input whose read was refused for any other reason, still fails the run. "No value"
/// reaches the engine as <see cref="FailureKind.NotFound"/> from the reader, never as a provider's code.
/// </summary>
internal static class RulesOptionalReadChecks
{
    private const string Rules = """
        {
          "parameters": [ { "id": "LowFillage", "unit": "%", "default": 70, "minimum": 0, "maximum": 100, "assignable": false } ],
          "calculations": [],
          "rules": [
            { "id": "WithAmps", "when": "PumpFillage < LowFillage and hasValue(MotorAmps)", "reason": "Low fillage at {MotorAmps} A.",
              "outcomeCode": "LOW_WITH_AMPS", "title": null, "recommend": null },
            { "id": "WithoutAmps", "when": "PumpFillage < LowFillage and not hasValue(MotorAmps)", "reason": "Low fillage, no amps reading.",
              "outcomeCode": "LOW_WITHOUT_AMPS", "title": null, "recommend": null }
          ]
        }
        """;

    public static async Task RunAsync(ExecutionRequestedV2 template, DateTimeOffset now)
    {
        var assetId = Guid.NewGuid();
        var manifest = new LogicModuleManifest(1, "guided.optional-read", "1.0.0", "Optional read", "Test",
            LogicRuntimeKind.DotNet, ExecutionProfile.ScheduledOneShot, "contract.unset", "1.1.0",
            [new("well", 1, 1, null, [])],
            [new("fillage", "well", "PumpFillage", "Current", "%", 3600, false),
             new("amps", "well", "MotorAmps", "Current", "A", 3600, false, Required: false)], []);
        var artifact = await RulesPackageBuilder.BuildAsync(manifest, RulesDefinition.Parse(Rules));
        var bytes = artifact.Bytes.ToArray();
        var reviewed = artifact.Package.ManifestJson;
        var inputs = manifest.DataRequirements.Select(input => new ExecutionInputBindingV2(input.Id, assetId, "simulator", "WELL-OPT",
            input.Quantity, input.Access, input.CanonicalUnit, input.MaximumAgeSeconds, input.AllowUncertainQuality, "{}")).ToArray();
        var request = template with
        {
            ModuleId = manifest.ModuleId, ModuleVersion = manifest.Version, ParametersJson = "{}",
            Assets = [new ExecutionAssetBindingV2("well", assetId, "{}")], Inputs = inputs
        };
        var hosted = new ExecutionRequestedV3(request, new(artifact.Package.Sha256, reviewed));
        var directory = Path.Combine(Path.GetTempPath(), "wsa-optional-read-" + Guid.NewGuid().ToString("N"));
        var host = new DotNetModulePackageHost(new CopySource(bytes), directory);

        async Task<ObservedExecutionResult> Run(Refusal? amps, Refusal? fillage = null) =>
            await new ModuleExecutionEngine(new Reader(now, amps, fillage), new BuiltInLogicModuleResolver(), packageHost: host)
                .ExecuteObservedAsync(hosted, "optional-read", now);

        var present = await Run(null);
        if (present.Result.OutcomeCode != "LOW_WITH_AMPS" || present.InputObservations.Count != 2)
            throw new InvalidOperationException("A present optional input did not reach the rules.");

        // The reader reports "the provider has no value" as NotFound, whichever adapter's code it carries (the Server decides
        // that from the adapter's declared read failures); the engine never looks at the code itself.
        foreach (var code in new[] { "FORESITE_MEASUREMENT_MISSING", "CYGNET_POINT_NO_VALUE", "EXECUTION_INPUT_SETPOINT_MISSING", "ACME_READING_EMPTY" })
        {
            var skipped = await Run(new(code, FailureKind.NotFound));
            if (skipped.Result.OutcomeCode != "LOW_WITHOUT_AMPS" || skipped.InputObservations.Single().RequirementId != "fillage")
                throw new InvalidOperationException($"{code} with no value on an optional input failed the run instead of being left out for hasValue().");
        }

        // A refused read is not a missing value: it still stops the run, with evidence naming the input. That holds for a code
        // that means "no value" on another adapter too, because the meaning came from the Server, not from the code.
        await RejectAsync(() => Run(new("FORESITE_UNAVAILABLE", FailureKind.DependencyUnavailable)), "FORESITE_UNAVAILABLE");
        await RejectAsync(() => Run(new("FORESITE_MEASUREMENT_MISSING", FailureKind.DependencyUnavailable)), "FORESITE_MEASUREMENT_MISSING");
        await RejectAsync(() => Run(new("FORESITE_MEASUREMENT_INVALID", FailureKind.Validation)), "FORESITE_MEASUREMENT_INVALID");
        // A required input is never left out, whatever the read said.
        await RejectAsync(() => Run(null, new("FORESITE_MEASUREMENT_MISSING", FailureKind.NotFound)), "FORESITE_MEASUREMENT_MISSING");

        if (Directory.Exists(directory)) throw new InvalidOperationException("Rules execution extracted package files.");
        await CodePackageAsync(request, manifest, now, present, Run);
        await AppBuiltPackageAsync(request, manifest, now, present, Run);
        Console.WriteLine("Hosted rules runs leave out a missing optional input and still fail a required or refused one.");
    }

    /// <summary>
    /// The same logic as a code package written against SDK 1.4.0 runs as the rules package does: the same results, the same
    /// inputs left out and the same refusals. A package written for an older SDK keeps the contract it was built for, so a
    /// missing optional input still fails its run.
    /// </summary>
    private static async Task CodePackageAsync(ExecutionRequestedV2 request, LogicModuleManifest rules, DateTimeOffset now,
        ObservedExecutionResult rulesPresent, Func<Refusal?, Refusal?, Task<ObservedExecutionResult>> runRules)
    {
        var manifest = rules with
        {
            ModuleId = DeclaredInputsProbeModule.ModuleId, EntryPoint = typeof(DeclaredInputsProbeModule).FullName!,
            MinimumSdkVersion = WellSiteAutoPilot.Application.Logic.OptionalInputs.DeclaredInputsSdkVersion
        };
        var older = manifest with { MinimumSdkVersion = "1.3.0" };
        if (!WellSiteAutoPilot.Application.Logic.OptionalInputs.HonouredBy(manifest) ||
            WellSiteAutoPilot.Application.Logic.OptionalInputs.HonouredBy(older))
            throw new InvalidOperationException("Only a code module built for SDK 1.4.0 or later receives its inputs as declared.");

        async Task<ObservedExecutionResult> Run(LogicModuleManifest declared, Refusal? amps, Refusal? fillage = null)
        {
            var package = await PackageHostChecks.PackAsync(declared);
            var directory = Path.Combine(Path.GetTempPath(), "wsa-declared-inputs-" + Guid.NewGuid().ToString("N"));
            try
            {
                var host = new DotNetModulePackageHost(new CopySource(package.Bytes), directory);
                var hosted = new ExecutionRequestedV3(request with { ModuleId = declared.ModuleId, ModuleVersion = declared.Version },
                    new(package.Hash, package.Manifest));
                return await new ModuleExecutionEngine(new Reader(now, amps, fillage), new BuiltInLogicModuleResolver(), packageHost: host)
                    .ExecuteObservedAsync(hosted, "declared-inputs", now);
            }
            finally
            {
                if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
                if (Directory.Exists(directory + ".leases")) Directory.Delete(directory + ".leases", recursive: true);
            }
        }

        static string Json(LogicModuleExecutionResult result) => System.Text.Json.JsonSerializer.Serialize(result);

        var present = await Run(manifest, null);
        if (Json(present.Result) != Json(rulesPresent.Result) || present.InputObservations.Count != 2)
            throw new InvalidOperationException("A code module written from rules did not reach the rules package's result.");
        var missing = new Refusal("ACME_READING_EMPTY", FailureKind.NotFound);
        var skipped = await Run(manifest, missing);
        if (Json(skipped.Result) != Json((await runRules(missing, null)).Result) || skipped.InputObservations.Single().RequirementId != "fillage")
            throw new InvalidOperationException("A code module built for SDK 1.4.0 did not have its missing optional input left out.");
        await RejectAsync(() => Run(manifest, new("FORESITE_UNAVAILABLE", FailureKind.DependencyUnavailable)), "FORESITE_UNAVAILABLE");
        await RejectAsync(() => Run(manifest, null, new("FORESITE_MEASUREMENT_MISSING", FailureKind.NotFound)), "FORESITE_MEASUREMENT_MISSING");

        if ((await Run(older, null)).Result.OutcomeCode != "LOW_WITH_AMPS")
            throw new InvalidOperationException("A code module built for an older SDK did not run with every input present.");
        await RejectAsync(() => Run(older, missing), "ACME_READING_EMPTY");
    }

    /// <summary>
    /// The same rules downloaded as a .NET project, imported back as a code draft and built by the app run in the worker as
    /// the rules package does: the package the app builds is one the worker loads, under the manifest's identity, with the
    /// same results, the same optional input left out and the same refusals.
    /// </summary>
    private static async Task AppBuiltPackageAsync(ExecutionRequestedV2 request, LogicModuleManifest rules, DateTimeOffset now,
        ObservedExecutionResult rulesPresent, Func<Refusal?, Refusal?, Task<ObservedExecutionResult>> runRules)
    {
        var provider = new GuidedProviderOption("simulator", "Simulator", [],
            [new AdapterAssetReads(new AdapterAssetType("Well", AdapterAssetNoun.Well),
                new AdapterReadRule("simulator", "Well", new HashSet<string>(StringComparer.Ordinal)))], 1);
        var project = await ModuleProjectDotNet.FromDraftAsync(new GuidedModuleDraftContent(rules, RulesJson: Rules), provider);
        var code = GuidedModuleCode.FromProject(project.CodeFiles.Select(file => (file.Path, file.Content)), ModuleProjectFormat.CodeFolder,
            RulesCSharpModule.SdkAssemblyName + ".dll", out _);
        var artifact = await new GuidedModuleCodeBuilder(new RoslynModuleCompiler())
            .BuildAsync(new GuidedModuleDraftContent(project.Content.Manifest) with { Code = code });
        var bytes = artifact.Bytes.ToArray();
        var hosted = new ExecutionRequestedV3(request, new(artifact.Package.Sha256, artifact.Package.ManifestJson));

        async Task<ObservedExecutionResult> Run(Refusal? amps, Refusal? fillage = null)
        {
            var directory = Path.Combine(Path.GetTempPath(), "wsa-app-built-" + Guid.NewGuid().ToString("N"));
            try
            {
                var host = new DotNetModulePackageHost(new CopySource(bytes), directory);
                return await new ModuleExecutionEngine(new Reader(now, amps, fillage), new BuiltInLogicModuleResolver(), packageHost: host)
                    .ExecuteObservedAsync(hosted, "app-built", now);
            }
            finally
            {
                if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
                if (Directory.Exists(directory + ".leases")) Directory.Delete(directory + ".leases", recursive: true);
            }
        }

        static string Json(LogicModuleExecutionResult result) => System.Text.Json.JsonSerializer.Serialize(result);

        var present = await Run(null);
        if (Json(present.Result) != Json(rulesPresent.Result) || present.InputObservations.Count != 2)
            throw new InvalidOperationException("A code draft built by the app did not reach the rules package's result in the worker.");
        var missing = new Refusal("ACME_READING_EMPTY", FailureKind.NotFound);
        var skipped = await Run(missing);
        if (Json(skipped.Result) != Json((await runRules(missing, null)).Result) || skipped.InputObservations.Single().RequirementId != "fillage")
            throw new InvalidOperationException("A code draft built by the app did not have its missing optional input left out.");
        await RejectAsync(() => Run(new("FORESITE_UNAVAILABLE", FailureKind.DependencyUnavailable)), "FORESITE_UNAVAILABLE");
        await RejectAsync(() => Run(null, new("FORESITE_MEASUREMENT_MISSING", FailureKind.NotFound)), "FORESITE_MEASUREMENT_MISSING");

        // The worker loads a package only under the identity it was reviewed as.
        var renamed = new ExecutionRequestedV3(request with { ModuleVersion = "9.9.9" }, hosted.Package);
        var elsewhere = Path.Combine(Path.GetTempPath(), "wsa-app-built-" + Guid.NewGuid().ToString("N"));
        try
        {
            var host = new DotNetModulePackageHost(new CopySource(bytes), elsewhere);
            await RejectAnyAsync(() => new ModuleExecutionEngine(new Reader(now, null, null), new BuiltInLogicModuleResolver(), packageHost: host)
                .ExecuteObservedAsync(renamed, "app-built", now));
        }
        finally
        {
            if (Directory.Exists(elsewhere)) Directory.Delete(elsewhere, recursive: true);
            if (Directory.Exists(elsewhere + ".leases")) Directory.Delete(elsewhere + ".leases", recursive: true);
        }
    }

    private static async Task RejectAnyAsync(Func<Task> operation)
    {
        try { await operation(); }
        catch (WellSiteAutoPilotException) { return; }
        throw new InvalidOperationException("The worker ran a package under an identity other than the one it was built for.");
    }

    private static async Task RejectAsync(Func<Task> operation, string code)
    {
        try { await operation(); }
        catch (WellSiteAutoPilotException error) when (error.Code == code) { return; }
        throw new InvalidOperationException("Expected the run to fail with " + code);
    }

    private sealed class CopySource(byte[] bytes) : IModulePackageSource
    {
        public Task CopyToAsync(string sha256, Stream destination, CancellationToken cancellationToken) =>
            destination.WriteAsync(bytes, cancellationToken).AsTask();
    }

    private sealed record Refusal(string Code, FailureKind Kind);

    private sealed class Reader(DateTimeOffset now, Refusal? ampsFailure, Refusal? fillageFailure) : IExecutionInputReader
    {
        public Task<EngineeringValue> GetCurrentAsync(Guid executionId, ExecutionInputBindingV2 input, CancellationToken cancellationToken = default)
        {
            var failure = input.Quantity == "MotorAmps" ? ampsFailure : fillageFailure;
            if (failure is not null)
                throw new WellSiteAutoPilotException(failure.Code, failure.Kind, "The fixture refused this read.");
            return Task.FromResult(input.Quantity == "MotorAmps"
                ? new EngineeringValue("MotorAmps", 41.5m, "A", now, "Good", "fixture")
                : new EngineeringValue("PumpFillage", 55m, "%", now, "Good", "fixture"));
        }

        public Task<EngineeringValue> GetCurrentAsync(string assetExternalId, string quantity, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("A hosted run must not use the legacy read.");
    }
}
