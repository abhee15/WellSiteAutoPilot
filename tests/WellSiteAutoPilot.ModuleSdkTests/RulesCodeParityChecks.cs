using System.Collections;
using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Runtime.Loader;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using WellSiteAutoPilot.Application.Logic;
using WellSiteAutoPilot.Application.Logic.Projects;
using WellSiteAutoPilot.Application.Logic.Rules;
using WellSiteAutoPilot.Domain.Logic;
using WellSiteAutoPilot.Integration.Contracts.Providers;
using WellSiteAutoPilot.ModuleBuild;
using WellSiteAutoPilot.ModuleSdk;
using WellSiteAutoPilot.ModuleSdk.Rules;

/// <summary>
/// A rules module written as .NET code does what the rules engine does. Every shipped sample and the fixtures under
/// rules-to-code are written as the code project a draft downloads, built with the .NET SDK, loaded, and held to the engine:
/// the same module shape, field by field, and the same result (or the same failure) for every scenario. The fixtures between
/// them use every function and operator of the formula language and set every field of every program record, so a new
/// function, operator or field fails here until the code writer carries it. Each project is also built the way the app
/// builds an imported code draft, with its own compiler, and held to the engine the same way.
/// </summary>
internal static class RulesCodeParityChecks
{
    private sealed record Built(RulesParitySources.Source Source, RulesDefinition Definition, LogicModuleManifest Manifest, ModuleProject Project,
        string ProjectFile, string Assembly);

    public static async Task RunAsync()
    {
        var sources = await RulesParitySources.LoadAsync();

        var root = Directory.CreateTempSubdirectory("wsa-rules-to-code-");
        try
        {
            var built = new List<Built>();
            foreach (var source in sources) built.Add(await WriteAsync(source, root.FullName));
            Build(root.FullName, built);

            var shapes = new List<RulesModuleShape>();
            var formulas = new List<string>();
            var context = new AssemblyLoadContext("rules-to-code", isCollectible: true);
            var inApp = new AssemblyLoadContext("rules-to-code-in-app", isCollectible: true);
            using var compiler = new RoslynModuleCompiler();
            try
            {
                foreach (var module in built)
                {
                    var code = Check(module, context.LoadFromAssemblyPath(module.Assembly), "built offline");
                    shapes.Add(code);
                    formulas.AddRange(FormulaTexts(code.Program));

                    // The same project built the way the app builds an imported code draft does the same.
                    var files = GuidedModuleCode.FromProject(module.Project.CodeFiles.Select(file => (file.Path, file.Content)),
                        ModuleProjectFormat.CodeFolder, RulesCSharpModule.SdkAssemblyName + ".dll", out var dropped).Files;
                    if (dropped.Count != 0)
                        throw new InvalidOperationException(module.Source.Name + ": a written project holds nothing a build left behind.");
                    var compiled = await compiler.CompileAsync(files);
                    var again = await compiler.CompileAsync(files);
                    if (compiled.FileName != RulesCSharpModule.NamespaceOf(module.Manifest.ModuleId) + ".dll" ||
                        !compiled.Bytes.Span.SequenceEqual(again.Bytes.Span))
                        throw new InvalidOperationException(module.Source.Name + ": the app builds the project's assembly, the same bytes each time.");
                    using var stream = new MemoryStream(compiled.Bytes.ToArray(), writable: false);
                    Check(module, inApp.LoadFromStream(stream), "built in the app");
                }
            }
            finally
            {
                context.Unload();
                inApp.Unload();
            }

            CoversLanguage(formulas);
            CoversFields(shapes);
            await OfflineRunsAsync(built);
            Console.WriteLine($"Rules-to-code parity checks passed for {built.Count} modules, each also run by the kit's offline runner.");
        }
        finally
        {
            try
            {
                root.Delete(recursive: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // A build server can hold a file for a moment; the folder is under the temp directory either way.
            }
        }
    }

    // The loaded module has the engine's shape, reports the manifest's identity and gives the engine's result for every scenario.
    private static RulesModuleShape Check(Built module, Assembly assembly, string how)
    {
        var label = module.Source.Name + " (" + how + ")";
        var type = assembly.GetType(module.Manifest.EntryPoint)
            ?? throw new InvalidOperationException(label + ": the code has no " + module.Manifest.EntryPoint + ".");
        var code = (RulesModuleShape)type.GetProperty("Shape")!.GetValue(null)!;
        var engine = DeclarativeRulesModule.ShapeOf(module.Manifest, module.Definition);
        Same(engine, code, label + ": shape");
        if (Activator.CreateInstance(type) is not ILogicModuleV1 instance ||
            instance.Identity != new LogicModuleIdentity(module.Manifest.ModuleId, module.Manifest.Version))
            throw new InvalidOperationException(label + ": the module must report the manifest's identity.");
        RunScenarios(module, engine.Program, code.Program);
        return code;
    }

    // The draft written as the code project a download carries, put on disk, and read back as a project.
    private static async Task<Built> WriteAsync(RulesParitySources.Source source, string root)
    {
        var provider = RulesParitySources.Provider(source.Manifest);
        var content = new GuidedModuleDraftContent(source.Manifest, RulesJson: source.RulesJson, ScenariosJson: source.ScenariosJson);
        var project = await ModuleProjectDotNet.FromDraftAsync(content, provider);
        var entries = ModuleProjectFormat.Write(project);
        var read = await ModuleProjectFormat.ReadAsync(entries);
        if (read.Definition != ModuleProjectDefinitionKind.Code || read.Ignored.Count != 0 || read.CodeFiles.Count != project.CodeFiles.Count)
            throw new InvalidOperationException(source.Name + ": the code project must read back as the same code project.");

        var folder = Path.Combine(root, source.Name);
        foreach (var entry in entries)
        {
            var path = Path.Combine(folder, entry.Path.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await File.WriteAllBytesAsync(path, entry.Content.ToArray());
        }

        var manifest = read.Content.Manifest;
        var name = RulesCSharpModule.NamespaceOf(manifest.ModuleId);
        var definition = RulesDefinition.Parse(source.RulesJson);
        // The code needs the SDK that hands it declared inputs, or the later one its rules need (1.5.0 for a remembered value
        // in a reason, 1.6.0 for lookup tables).
        var sdk = Version.Parse(definition.MinimumSdkVersion) > Version.Parse(OptionalInputs.DeclaredInputsSdkVersion)
            ? definition.MinimumSdkVersion : OptionalInputs.DeclaredInputsSdkVersion;
        if (manifest.EntryPoint != name + "." + RulesCSharpModule.ModuleClass || manifest.MinimumSdkVersion != sdk ||
            !OptionalInputs.ReceivesDeclaredInputs(manifest))
            throw new InvalidOperationException(source.Name + ": the code's manifest must name its module class and the SDK its rules need.");
        var projectFile = Path.Combine(folder, "code", RulesCSharpModule.ProjectFileOf(manifest.ModuleId));
        var assembly = Path.Combine(folder, "code", "bin", "Release", RulesCSharpModule.TargetFramework, name + ".dll");
        return new(source, definition, manifest, project, projectFile, assembly);
    }

    // The kit's .NET offline runner runs each built project as it stands, under its manifest's input policy, and gives the
    // result the SDK's rules host gives for the module's first scenario.
    private static async Task OfflineRunsAsync(IReadOnlyList<Built> built)
    {
        var runner = Path.Combine(RulesParitySources.RepositoryRoot(), "modules", "authoring", "dotnet", "OfflineRunner", "bin", "Release",
            RulesCSharpModule.TargetFramework, "OfflineRunner.dll");
        if (!File.Exists(runner))
            throw new InvalidOperationException("Build the kit's offline runner first: dotnet build modules/authoring/dotnet/OfflineRunner -c Release.");
        var host = Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") is { Length: > 0 } path ? path : "dotnet";
        foreach (var module in built)
        {
            var project = Path.GetDirectoryName(Path.GetDirectoryName(module.ProjectFile))!;
            var engine = DeclarativeRulesModule.ShapeOf(module.Manifest, module.Definition);
            var scenario = RulesParitySources.Scenarios(module.Source, module.Manifest, module.Definition)[0];
            var envelope = RulesParitySources.Envelope(module.Source, engine, scenario);
            var fixture = Path.Combine(project, "fixture.json");
            await File.WriteAllTextAsync(fixture, envelope);
            var context = JsonSerializer.Deserialize<LogicModuleExecutionContext>(JsonNode.Parse(envelope)!["context"]!.ToJsonString(),
                RulesParitySources.Web)!;
            var expected = JsonSerializer.SerializeToNode(await RulesModuleHost.ExecuteAsync(engine, context), RulesParitySources.Web);
            var offline = RulesParitySources.Run(host, [runner, fixture, "--project", project]);
            var report = offline.Output.Length > 0 ? JsonNode.Parse(offline.Output) : null;
            if (report?["result"] is not { } result || offline.ExitCode != (result["failureCode"] is null ? 0 : 2))
                throw new InvalidOperationException(module.Source.Name + ": the offline runner did not run the project.\n" + offline.Error);
            RulesParitySources.Same(expected, result, module.Source.Name + ": the offline runner on the project");
        }
    }

    // One build of every project, as an author would build theirs: warnings are errors, and the SDK stays out of the output.
    private static void Build(string root, IReadOnlyList<Built> built)
    {
        var solution = Path.Combine(root, "rules-to-code.slnx");
        File.WriteAllText(solution, "<Solution>\n" +
            string.Concat(built.Select(item => $"  <Project Path=\"{Path.GetRelativePath(root, item.ProjectFile).Replace('\\', '/')}\" />\n")) +
            "</Solution>\n");
        var start = new ProcessStartInfo(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") is { Length: > 0 } host ? host : "dotnet")
        {
            WorkingDirectory = root,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false
        };
        foreach (var argument in new[] { "build", solution, "-c", "Release", "-nologo", "-v", "q", "-p:UseSharedCompilation=false" })
            start.ArgumentList.Add(argument);
        // The checks run under dotnet run; the inner build must not inherit the outer one's MSBuild settings.
        foreach (var name in new[] { "MSBuildExtensionsPath", "MSBUILD_EXE_PATH", "MSBuildSDKsPath", "MSBuildLoadMicrosoftTargetsReadOnly" })
            start.Environment.Remove(name);
        using var process = Process.Start(start) ?? throw new InvalidOperationException("dotnet build did not start.");
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        process.WaitForExit();
        if (process.ExitCode != 0)
            throw new InvalidOperationException("The code written from rules did not build:\n" + output.Result + error.Result);
        foreach (var item in built)
        {
            if (!File.Exists(item.Assembly))
                throw new InvalidOperationException(item.Source.Name + ": the build left no " + item.Assembly + ".");
            if (File.Exists(Path.Combine(Path.GetDirectoryName(item.Assembly)!, RulesCSharpModule.SdkAssemblyName + ".dll")))
                throw new InvalidOperationException(item.Source.Name + ": the build output must not carry the module SDK.");
        }
    }

    private static void RunScenarios(Built module, RulesProgram engine, RulesProgram code)
    {
        var inputs = module.Manifest.DataRequirements.Select(RulesInput.From).ToArray();
        var scenarios = JsonNode.Parse(module.Source.ScenariosJson)!.AsArray();
        if (scenarios.Count == 0) throw new InvalidOperationException(module.Source.Name + ": there is no scenario to run.");
        foreach (var scenario in scenarios)
        {
            var name = module.Source.Name + ": '" + (string?)scenario!["name"] + "'";
            var values = GuidedRulesCases.InputValues(inputs, RulesParitySources.Numbers(scenario["values"]),
                RulesParitySources.Texts(scenario["textValues"]));
            var settings = GuidedRulesCases.SettingValues(RulesParitySources.Numbers(scenario["settings"]),
                RulesParitySources.Texts(scenario["textSettings"]));
            var previous = scenario["previousState"]?.AsObject().ToDictionary(item => item.Key, item => (string)item.Value!, StringComparer.Ordinal);
            var context = GuidedRulesCases.ContextOf(module.Definition, previous);
            var expected = Outcome(() => RulesRuntime.Run(engine, values, settings, context));
            var actual = Outcome(() => RulesRuntime.Run(code, values, settings, context));
            if (expected != actual)
                throw new InvalidOperationException(name + " differs between the engine and the code.\nEngine: " + expected + "\nCode:   " + actual);
        }
    }

    // The whole result as JSON, or the code and message of the failure: a run must fail at the same step, the same way.
    private static string Outcome(Func<RulesRunResult> run)
    {
        try
        {
            return JsonSerializer.Serialize(run());
        }
        catch (RuleExpressionException ex)
        {
            return "failed " + ex.Code + ": " + ex.Message;
        }
    }

    // Records compared field by field through their constructors, lists item by item, and formulas by their text.
    private static void Same(object? expected, object? actual, string path)
    {
        switch (expected)
        {
            case null when actual is null:
                return;
            case null:
                throw Differs(path, "null", actual);
            case RuleFormula formula:
                if (actual is not RuleFormula otherFormula || otherFormula.Text != formula.Text) throw Differs(path, formula.Text, actual);
                return;
            case string or bool or decimal or int:
                if (!Equals(expected, actual)) throw Differs(path, expected, actual);
                return;
            case IReadOnlyDictionary<string, string> map:
                if (actual is not IReadOnlyDictionary<string, string> otherMap || map.Count != otherMap.Count ||
                    map.Any(item => !otherMap.TryGetValue(item.Key, out var value) || value != item.Value))
                    throw Differs(path, string.Join(", ", map), actual);
                return;
            case IList list:
                if (actual is not IList otherList || otherList.Count != list.Count) throw Differs(path, list.Count + " items", actual);
                for (var index = 0; index < list.Count; index++) Same(list[index], otherList[index], $"{path}[{index}]");
                return;
            default:
                if (actual is null || actual.GetType() != expected.GetType()) throw Differs(path, expected, actual);
                foreach (var parameter in Constructor(expected.GetType()).GetParameters())
                {
                    var property = expected.GetType().GetProperty(parameter.Name!)!;
                    Same(property.GetValue(expected), property.GetValue(actual), path + "." + parameter.Name);
                }
                return;
        }
    }

    private static InvalidOperationException Differs(string path, object expected, object? actual) =>
        new($"{path} differs: the engine has {expected}, the code {actual ?? "null"}.");

    private static ConstructorInfo Constructor(Type type) =>
        type.GetConstructors().OrderByDescending(item => item.GetParameters().Length).First();

    private static IEnumerable<string> FormulaTexts(object? value) => value switch
    {
        RuleFormula formula => [formula.Text],
        string or null => [],
        IEnumerable items => items.Cast<object?>().SelectMany(FormulaTexts),
        _ when value.GetType().Namespace?.StartsWith("WellSiteAutoPilot.ModuleSdk", StringComparison.Ordinal) == true =>
            Constructor(value.GetType()).GetParameters().SelectMany(parameter => FormulaTexts(value.GetType().GetProperty(parameter.Name!)!.GetValue(value))),
        _ => []
    };

    private static readonly string[] BinaryOperators = ["+", "-", "*", "/", "<", "<=", ">", ">=", "==", "!=", "and", "or"];
    private static readonly string[] OtherNodes = ["unary not", "unary -", "literal Number", "literal Boolean", "literal Text"];

    // Every function, operator and kind of literal of the language appears in some fixture.
    private static void CoversLanguage(IReadOnlyList<string> formulas)
    {
        var used = new HashSet<string>(StringComparer.Ordinal);
        foreach (var formula in formulas) Walk(RuleExpressionParser.Parse(formula), used);
        var wanted = RuleEvaluator.FunctionNames.Select(name => "call " + name.ToLowerInvariant())
            .Concat(BinaryOperators.Select(symbol => "binary " + symbol))
            .Concat(OtherNodes);
        var missing = wanted.Where(item => !used.Contains(item)).ToArray();
        if (missing.Length != 0)
            throw new InvalidOperationException("No rules-to-code fixture uses " + string.Join(", ", missing) +
                "; add it to a fixture so the code writer is held to the engine for it.");
    }

    private static void Walk(RuleNode node, HashSet<string> used)
    {
        switch (node)
        {
            case RuleLiteral literal:
                used.Add("literal " + literal.Value.Kind);
                break;
            case RuleUnary unary:
                used.Add("unary " + unary.Operator);
                Walk(unary.Operand, used);
                break;
            case RuleBinary binary:
                used.Add("binary " + binary.Operator);
                Walk(binary.Left, used);
                Walk(binary.Right, used);
                break;
            case RuleCall call:
                used.Add("call " + call.Name);
                foreach (var argument in call.Arguments) Walk(argument, used);
                break;
        }
    }

    // Every constructor parameter of every record a module shape is made of differs from its default in some fixture.
    private static void CoversFields(IReadOnlyList<RulesModuleShape> shapes)
    {
        var set = new HashSet<string>(StringComparer.Ordinal);
        var all = new HashSet<string>(StringComparer.Ordinal);
        foreach (var shape in shapes) Collect(shape, set);
        Declared(typeof(RulesModuleShape), all, []);
        var missing = all.Where(item => !set.Contains(item)).Order(StringComparer.Ordinal).ToArray();
        if (missing.Length != 0)
            throw new InvalidOperationException("No rules-to-code fixture sets " + string.Join(", ", missing) +
                "; set it in a fixture so the code writer is held to the engine for it.");
    }

    private static void Collect(object? value, HashSet<string> set)
    {
        switch (value)
        {
            case null or string or RuleFormula:
                return;
            case IEnumerable items:
                foreach (var item in items) Collect(item, set);
                return;
        }

        var type = value.GetType();
        if (type.Namespace?.StartsWith("WellSiteAutoPilot.ModuleSdk", StringComparison.Ordinal) != true) return;
        foreach (var parameter in Constructor(type).GetParameters())
        {
            var argument = type.GetProperty(parameter.Name!)!.GetValue(value);
            var empty = argument is null || argument is ICollection { Count: 0 } ||
                parameter.HasDefaultValue && Equals(argument, parameter.DefaultValue);
            if (!empty) set.Add(type.Name + "." + parameter.Name);
            Collect(argument, set);
        }
    }

    private static void Declared(Type type, HashSet<string> all, HashSet<Type> seen)
    {
        if (!seen.Add(type)) return;
        foreach (var parameter in Constructor(type).GetParameters())
        {
            all.Add(type.Name + "." + parameter.Name);
            var parameterType = Nullable.GetUnderlyingType(parameter.ParameterType) ?? parameter.ParameterType;
            var element = parameterType.IsGenericType && parameterType.GetGenericTypeDefinition() == typeof(IReadOnlyList<>)
                ? parameterType.GetGenericArguments()[0] : parameterType;
            if (element.Namespace?.StartsWith("WellSiteAutoPilot.ModuleSdk", StringComparison.Ordinal) == true && element != typeof(RuleFormula) &&
                !element.IsPrimitive && element.IsClass)
                Declared(element, all, seen);
        }
    }
}
