using System.Collections;
using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using WellSiteAutoPilot.Application.Logic;
using WellSiteAutoPilot.Application.Logic.Projects;
using WellSiteAutoPilot.Application.Logic.Rules;
using WellSiteAutoPilot.Domain.Logic;
using WellSiteAutoPilot.ModuleSdk;
using WellSiteAutoPilot.ModuleSdk.Rules;

/// <summary>
/// A rules module written as Python does what the rules engine does. Every shipped sample and the fixtures under
/// rules-to-code are written as the Python project a draft downloads, put on disk and run with Python, and held to the engine:
/// the same module shape, record by record; the runtime's record classes with the SDK's fields and defaults, and its
/// constants with the SDK's values; the same run result (or the same failure) for every scenario; and the same module result
/// as the SDK's rules host for each scenario and for contexts the host refuses. A seeded set of arithmetic cases holds the
/// runtime's decimal numbers to .NET's. Python is required: the checks fail, never skip, when no Python 3.10 or later is found.
/// </summary>
internal static class RulesPythonParityChecks
{
    private const string DriverFile = "rules-to-python/rules_parity_driver.py";
    private const int ArithmeticCases = 20000;
    private static readonly Guid Asset = Guid.Parse("4f0c1f3e-0a59-4c55-9a43-7d2c1b9e6a10");
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    public static async Task RunAsync()
    {
        var python = Python();
        var driver = Path.Combine(AppContext.BaseDirectory, DriverFile.Replace('/', Path.DirectorySeparatorChar));
        if (!File.Exists(driver)) throw new InvalidOperationException("The rules-to-Python driver was not copied beside the checks.");
        var sources = await RulesParitySources.LoadAsync();
        var records = Records();
        var constants = Constants();
        var arithmetic = Arithmetic();

        var root = Directory.CreateTempSubdirectory("wsa-rules-to-python-");
        try
        {
            var runs = 0;
            var executions = 0;
            foreach (var source in sources)
            {
                var (definition, manifest, folder) = await WriteAsync(source, root.FullName);
                var engine = DeclarativeRulesModule.ShapeOf(manifest, definition);
                var scenarios = Scenarios(source, manifest, definition);
                var contexts = Contexts(source, engine, scenarios).ToArray();
                var request = new JsonObject
                {
                    ["records"] = new JsonArray(records.Select(type => (JsonNode)type.Name).ToArray()),
                    ["constants"] = new JsonArray(constants.Select(item => (JsonNode)new JsonObject
                        { ["type"] = item.Owner.Name, ["name"] = item.Name }).ToArray()),
                    ["runs"] = new JsonArray(scenarios.Select(scenario => (JsonNode)scenario.Request).ToArray()),
                    ["executions"] = new JsonArray(contexts.Select(item => (JsonNode)item.Json).ToArray()),
                    // The arithmetic runs once; every module carries the same runtime.
                    ["arithmetic"] = runs == 0 ? new JsonArray(arithmetic.Select(item => (JsonNode)item.Case.DeepClone()).ToArray()) : new JsonArray()
                };
                var response = Drive(python, driver, folder, request.ToJsonString(), source.Name);

                if ((string?)response["sdkVersion"] != RulesPythonModule.RuntimeSdkVersion)
                    throw new InvalidOperationException(source.Name + ": wsa_rules.py must port the SDK version the writer names.");
                Same(Describe(engine), response["shape"], source.Name + ": the shape");
                SameClasses(records, response["classes"]!.AsObject(), source.Name);
                SameConstants(constants, response["constants"]!.AsObject(), source.Name);

                var ran = response["runs"]!.AsArray();
                for (var index = 0; index < scenarios.Count; index++)
                    Same(Outcome(() => RulesRuntime.Run(engine.Program, scenarios[index].Inputs, scenarios[index].Settings, scenarios[index].Context)),
                        ran[index], source.Name + ": '" + scenarios[index].Name + "'");
                var executed = response["executions"]!.AsArray();
                for (var index = 0; index < contexts.Length; index++)
                {
                    var context = JsonSerializer.Deserialize<LogicModuleExecutionContext>(contexts[index].Json, Web)!;
                    var expected = JsonSerializer.SerializeToNode(await RulesModuleHost.ExecuteAsync(engine, context), Web);
                    Same(expected, executed[index], source.Name + ": module result for " + contexts[index].Name);
                }

                if (runs == 0)
                {
                    var answers = response["arithmetic"]!.AsArray();
                    for (var index = 0; index < arithmetic.Count; index++)
                        if ((string?)answers[index] != arithmetic[index].Expected)
                            throw new InvalidOperationException($"wsa_rules.py works {arithmetic[index].Case.ToJsonString()} out as " +
                                $"{answers[index]?.ToJsonString()}; .NET gives {arithmetic[index].Expected}.");
                }
                runs += scenarios.Count;
                executions += contexts.Length;
            }

            Console.WriteLine($"Rules-to-Python parity checks passed for {sources.Count} modules: {runs} scenario runs, {executions} module " +
                              $"executions and {arithmetic.Count} arithmetic cases matched the engine.");
        }
        finally
        {
            try
            {
                root.Delete(recursive: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // The folder is under the temp directory either way.
            }
        }
    }

    // The draft written as the Python project a download carries, put on disk; the manifest names the written module.
    private static async Task<(RulesDefinition, LogicModuleManifest, string)> WriteAsync(RulesParitySources.Source source, string root)
    {
        var project = await ModuleProjectPython.FromDraftAsync(
            new GuidedModuleDraftContent(source.Manifest, RulesJson: source.RulesJson, ScenariosJson: source.ScenariosJson),
            RulesParitySources.Provider(source.Manifest));
        var read = await ModuleProjectFormat.ReadAsync(ModuleProjectFormat.Write(project));
        var manifest = read.Content.Manifest;
        if (read.Definition != ModuleProjectDefinitionKind.Code || read.Ignored.Count != 0 || manifest.Runtime != LogicRuntimeKind.Python ||
            manifest.EntryPoint != RulesPythonModule.EntryPoint)
            throw new InvalidOperationException(source.Name + ": the Python project must read back as a Python code project naming its module.");
        var code = GuidedModuleCode.FromProject(read.CodeFiles.Select(file => (file.Path, file.Content)), ModuleProjectFormat.CodeFolder,
            RulesCSharpModule.SdkAssemblyName + ".dll", out var dropped);
        if (dropped.Count != 0) throw new InvalidOperationException(source.Name + ": a written project holds nothing a run left behind.");
        await GuidedModuleCode.ValidateAsync(new GuidedModuleDraftContent(manifest) with { Code = code });

        var folder = Path.Combine(root, source.Name);
        foreach (var file in read.CodeFiles)
        {
            var path = Path.Combine(folder, file.Path.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await File.WriteAllBytesAsync(path, file.Content.ToArray());
        }
        return (RulesDefinition.Parse(source.RulesJson), manifest, Path.Combine(folder, "code"));
    }

    private sealed record Scenario(string Name, IReadOnlyDictionary<string, RuleValue> Inputs, IReadOnlyDictionary<string, RuleValue> Settings,
        RulesRunContext Context, JsonObject Request);

    private static List<Scenario> Scenarios(RulesParitySources.Source source, LogicModuleManifest manifest, RulesDefinition definition)
    {
        var inputs = manifest.DataRequirements.Select(RulesInput.From).ToArray();
        var scenarios = new List<Scenario>();
        foreach (var scenario in JsonNode.Parse(source.ScenariosJson)!.AsArray())
        {
            var values = GuidedRulesCases.InputValues(inputs, RulesParitySources.Numbers(scenario!["values"]), RulesParitySources.Texts(scenario["textValues"]));
            var settings = GuidedRulesCases.SettingValues(RulesParitySources.Numbers(scenario["settings"]), RulesParitySources.Texts(scenario["textSettings"]));
            var previous = scenario["previousState"]?.AsObject().ToDictionary(item => item.Key, item => (string)item.Value!, StringComparer.Ordinal);
            var context = GuidedRulesCases.ContextOf(definition, previous);
            var request = new JsonObject
            {
                ["inputs"] = Encode(values),
                ["settings"] = Encode(settings),
                ["context"] = new JsonObject
                {
                    ["evaluationTimeUtc"] = context.EvaluationTimeUtc.ToString("yyyy-MM-dd'T'HH:mm:ss.ffffffzzz", CultureInfo.InvariantCulture),
                    ["previousState"] = context.PreviousState is { } state
                        ? new JsonObject(state.Select(item => KeyValuePair.Create(item.Key, (JsonNode?)item.Value)))
                        : null,
                    ["emptyHistoryInputs"] = context.EmptyHistoryInputs is { } empty
                        ? new JsonArray(empty.Select(name => (JsonNode)name).ToArray())
                        : null
                }
            };
            scenarios.Add(new((string?)scenario["name"] ?? "scenario", values, settings, context, request));
        }
        if (scenarios.Count == 0) throw new InvalidOperationException(source.Name + ": there is no scenario to run.");
        return scenarios;
    }

    private static JsonObject Encode(IReadOnlyDictionary<string, RuleValue> values) =>
        new(values.Select(item => KeyValuePair.Create(item.Key, (JsonNode?)(item.Value.Kind switch
        {
            RuleValueKind.Number => new JsonObject { ["kind"] = "Number", ["number"] = item.Value.Number.ToString(CultureInfo.InvariantCulture) },
            RuleValueKind.Boolean => new JsonObject { ["kind"] = "Boolean", ["boolean"] = item.Value.Boolean },
            _ => new JsonObject { ["kind"] = "Text", ["text"] = item.Value.Text }
        }))));

    // Each scenario as the execution context a host hands the module, and contexts the host refuses or reads differently.
    private static IEnumerable<(string Name, string Json)> Contexts(RulesParitySources.Source source, RulesModuleShape shape,
        IReadOnlyList<Scenario> scenarios)
    {
        foreach (var scenario in scenarios) yield return ("'" + scenario.Name + "'", Context(source, shape, scenario).ToJsonString());

        var first = Context(source, shape, scenarios[0]);
        JsonObject Changed(Action<JsonObject> change)
        {
            var copy = first.DeepClone().AsObject();
            change(copy);
            return copy;
        }
        yield return ("another version", Changed(context => context["moduleIdentity"]!["version"] = "9.9.9").ToJsonString());
        yield return ("the role in capitals", Changed(context => context["assets"]![0]!["role"] = shape.AssetRole.ToUpperInvariant()).ToJsonString());
        yield return ("no asset", Changed(context => context["assets"] = new JsonArray()).ToJsonString());
        yield return ("two assets", Changed(context => context["assets"]!.AsArray().Add(context["assets"]![0]!.DeepClone())).ToJsonString());
        yield return ("an empty asset id", Changed(context => context["assets"]![0]!["assetId"] = Guid.Empty.ToString()).ToJsonString());
        yield return ("settings that are not an object", Changed(context => context["parametersJson"] = "[]").ToJsonString());
        yield return ("settings that are not JSON", Changed(context => context["parametersJson"] = "{").ToJsonString());
        yield return ("a setting named twice", Changed(context => context["parametersJson"] = "{\"a\": 1, \"a\": 2}").ToJsonString());
        if (first["inputs"]!.AsArray().Count > 0)
        {
            yield return ("an input given twice", Changed(context => context["inputs"]!.AsArray().Add(context["inputs"]![0]!.DeepClone())).ToJsonString());
            yield return ("a requirement id in capitals", Changed(context =>
            {
                foreach (var input in context["inputs"]!.AsArray()) input!["requirementId"] = ((string)input["requirementId"]!).ToUpperInvariant();
            }).ToJsonString());
        }
        if (shape.Inputs.FirstOrDefault(input => !input.IsEnum && input.Required && input.Access == RulesModuleInput.CurrentAccess) is { } number)
        {
            yield return ("a number input given text", Changed(context =>
            {
                foreach (var input in context["inputs"]!.AsArray())
                    if ((string)input!["requirementId"]! == number.RequirementId) input["text"] = "text";
            }).ToJsonString());
            yield return ("a required input left out", Changed(context =>
            {
                var inputs = context["inputs"]!.AsArray();
                foreach (var input in inputs.ToArray())
                    if ((string)input!["requirementId"]! == number.RequirementId) inputs.Remove(input);
            }).ToJsonString());
        }
        if (shape.Inputs.FirstOrDefault(input => input.IsEnum) is { } choice)
            yield return ("an enum input outside its values", Changed(context =>
            {
                foreach (var input in context["inputs"]!.AsArray())
                    if ((string)input!["requirementId"]! == choice.RequirementId) input["text"] = "not one of its values";
            }).ToJsonString());
        foreach (var setting in shape.Program.Settings)
        {
            var wrong = setting.Kind == RulesProgramSetting.NumberKind ? "\"text\"" : "12";
            yield return ($"setting {setting.Id} of the wrong kind",
                Changed(context => context["parametersJson"] = $"{{\"{setting.Id}\": {wrong}}}").ToJsonString());
            if (setting.Maximum is { } maximum)
                yield return ($"setting {setting.Id} above its maximum", Changed(context =>
                    context["assets"]![0]!["parameterOverridesJson"] =
                        $"{{\"{setting.Id}\": {(maximum + 1m).ToString(CultureInfo.InvariantCulture)}}}").ToJsonString());
            if (setting.Kind == RulesProgramSetting.NumberKind)
                yield return ($"setting {setting.Id} beyond a decimal", Changed(context =>
                    context["parametersJson"] = $"{{\"{setting.Id}\": 1e40}}").ToJsonString());
        }
    }

    private static JsonObject Context(RulesParitySources.Source source, RulesModuleShape shape, Scenario scenario)
    {
        var time = scenario.Context.EvaluationTimeUtc;
        var empty = scenario.Context.EmptyHistoryInputs ?? [];
        var inputs = new List<LogicInputValue>();
        foreach (var declared in shape.Inputs)
        {
            if (!scenario.Inputs.TryGetValue(declared.Name, out var value) || empty.Contains(declared.Name)) continue;
            var quantity = source.Manifest.DataRequirements.First(item => item.Id == declared.RequirementId).Quantity;
            inputs.Add(value.Kind == RuleValueKind.Text
                ? new LogicInputValue(declared.RequirementId, Asset, quantity, 0m, "", time, "Good", "parity", value.Text)
                : new LogicInputValue(declared.RequirementId, Asset, quantity, value.Number, "", time, "Good", "parity"));
        }
        var settings = new JsonObject();
        foreach (var (name, value) in scenario.Settings)
            settings[name] = value.Kind switch
            {
                RuleValueKind.Number => JsonValue.Create(value.Number),
                RuleValueKind.Boolean => JsonValue.Create(value.Boolean),
                _ => JsonValue.Create(value.Text)
            };
        var context = new LogicModuleExecutionContext(Guid.Parse("0e6c7a52-37b2-4d4e-8a35-3f5f8d6f2b41"), shape.Identity, "parity", time,
            settings.ToJsonString(), [new LogicAssetContext(shape.AssetRole, Asset, "{}")], inputs, scenario.Context.PreviousState);
        return JsonSerializer.SerializeToNode(context, Web)!.AsObject();
    }

    private static JsonNode Outcome(Func<RulesRunResult> run)
    {
        try
        {
            return Describe(run())!;
        }
        catch (RuleExpressionException ex)
        {
            return new JsonObject { ["$failed"] = ex.Code, ["message"] = ex.Message };
        }
    }

    // A value as the driver describes the Python one: records with their type and every constructor field, maps in order.
    private static JsonNode? Describe(object? value) => value switch
    {
        null => null,
        string text => JsonValue.Create(text),
        bool flag => JsonValue.Create(flag),
        decimal number => JsonValue.Create(number),
        int count => JsonValue.Create(count),
        RuleFormula formula => new JsonObject { ["$formula"] = formula.Text },
        IDictionary map => new JsonObject { ["$map"] = Entries(map) },
        IEnumerable items => new JsonArray(items.Cast<object?>().Select(Describe).ToArray()),
        _ when IsRecord(value.GetType()) => Record(value),
        _ => throw new InvalidOperationException($"Nothing describes a {value.GetType().Name}.")
    };

    private static JsonArray Entries(IDictionary map)
    {
        var entries = new JsonArray();
        foreach (DictionaryEntry entry in map) entries.Add(new JsonArray((string)entry.Key, Describe(entry.Value)));
        return entries;
    }

    private static JsonObject Record(object value)
    {
        var type = value.GetType();
        var described = new JsonObject { ["$type"] = type.Name };
        foreach (var parameter in Constructor(type).GetParameters())
            described[parameter.Name!] = Describe(type.GetProperty(parameter.Name!)!.GetValue(value));
        return described;
    }

    // Every public record of the SDK's rules runtime, and the identity its shape starts with, which wsa_rules.py mirrors.
    private static List<Type> Records() =>
        typeof(RulesRuntime).Assembly.GetExportedTypes()
            .Where(type => type.Namespace == typeof(RulesRuntime).Namespace && IsRecord(type) && type != typeof(RuleValue))
            .Append(typeof(LogicModuleIdentity))
            .OrderBy(type => type.Name, StringComparer.Ordinal).ToList();

    private static bool IsRecord(Type type) =>
        type.Namespace?.StartsWith("WellSiteAutoPilot.ModuleSdk", StringComparison.Ordinal) == true &&
        type.GetMethod("<Clone>$") is not null;

    private static void SameClasses(List<Type> records, JsonObject classes, string label)
    {
        foreach (var type in records)
        {
            var expected = new JsonArray(Constructor(type).GetParameters().Select(parameter => (JsonNode)new JsonObject
            {
                ["name"] = Snake(parameter.Name!),
                ["required"] = !parameter.HasDefaultValue,
                ["default"] = parameter.HasDefaultValue ? Describe(parameter.DefaultValue) : null
            }).ToArray());
            Same(expected, classes[type.Name], $"{label}: wsa_rules.{type.Name}, its fields in order and their defaults");
        }
    }

    private static List<(Type Owner, string Name, object Value)> Constants() =>
        typeof(RulesRuntime).Assembly.GetExportedTypes()
            .Where(type => type.Namespace == typeof(RulesRuntime).Namespace && !type.IsEnum)
            .SelectMany(type => type.GetFields(BindingFlags.Public | BindingFlags.Static)
                .Where(field => field.IsLiteral && field.FieldType == typeof(string) || field.IsLiteral && field.FieldType == typeof(int))
                .Select(field => (type, Snake(field.Name).ToUpperInvariant(), field.GetRawConstantValue()!)))
            .OrderBy(item => item.Item1.Name, StringComparer.Ordinal).ThenBy(item => item.Item2, StringComparer.Ordinal).ToList();

    private static void SameConstants(List<(Type Owner, string Name, object Value)> constants, JsonObject found, string label)
    {
        foreach (var (owner, name, value) in constants)
            Same(Describe(value), found[owner.Name + "." + name], $"{label}: wsa_rules.{owner.Name}.{name}");
    }

    // LowFillageWhen gives low_fillage_when and PIPLimit pip_limit, as the Python writer names fields.
    private static string Snake(string pascal)
    {
        var builder = new StringBuilder(pascal.Length + 8);
        for (var index = 0; index < pascal.Length; index++)
        {
            var character = pascal[index];
            if (char.IsAsciiLetterUpper(character) && index > 0)
            {
                var before = pascal[index - 1];
                var lowerAfter = index + 1 < pascal.Length && char.IsAsciiLetterLower(pascal[index + 1]);
                if (char.IsAsciiLetterLower(before) || char.IsAsciiDigit(before) || (char.IsAsciiLetterUpper(before) && lowerAfter))
                    builder.Append('_');
            }
            builder.Append(char.ToLowerInvariant(character));
        }
        return builder.ToString();
    }

    private static ConstructorInfo Constructor(Type type) =>
        type.GetConstructors().OrderByDescending(item => item.GetParameters().Length).First();

    // Both sides as canonical JSON: object members in name order, numbers exactly as written (70.0 is not 70), text as text.
    private static void Same(JsonNode? expected, JsonNode? actual, string label)
    {
        var want = Canonical(expected);
        var got = Canonical(actual);
        if (want != got)
            throw new InvalidOperationException($"{label} differs between the engine and the Python code.\nEngine: {want}\nPython: {got}");
    }

    private static string Canonical(JsonNode? node)
    {
        var builder = new StringBuilder();
        Write(node, builder);
        return builder.ToString();
    }

    private static void Write(JsonNode? node, StringBuilder builder)
    {
        switch (node)
        {
            case null:
                builder.Append("null");
                break;
            case JsonObject members:
                builder.Append('{');
                var first = true;
                foreach (var (name, value) in members.OrderBy(item => item.Key, StringComparer.Ordinal))
                {
                    if (!first) builder.Append(',');
                    first = false;
                    builder.Append(JsonSerializer.Serialize(name)).Append(':');
                    Write(value, builder);
                }
                builder.Append('}');
                break;
            case JsonArray items:
                builder.Append('[');
                for (var index = 0; index < items.Count; index++)
                {
                    if (index > 0) builder.Append(',');
                    Write(items[index], builder);
                }
                builder.Append(']');
                break;
            case JsonValue value:
                builder.Append(value.GetValueKind() switch
                {
                    JsonValueKind.String => JsonSerializer.Serialize(value.GetValue<string>()),
                    JsonValueKind.Number when value.TryGetValue<JsonElement>(out var element) => element.GetRawText(),
                    _ => value.ToJsonString()
                });
                break;
        }
    }

    private static JsonObject Drive(string python, string driver, string folder, string request, string label)
    {
        var start = new ProcessStartInfo(python)
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            StandardInputEncoding = new UTF8Encoding(false),
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        foreach (var argument in new[] { "-I", "-B", "-X", "utf8", driver, folder }) start.ArgumentList.Add(argument);
        using var process = Process.Start(start) ?? throw new InvalidOperationException("Python did not start.");
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        process.StandardInput.Write(request);
        process.StandardInput.Close();
        process.WaitForExit();
        if (process.ExitCode != 0)
            throw new InvalidOperationException($"{label}: the Python module did not run.\n{error.Result}");
        return JsonNode.Parse(output.Result)!.AsObject();
    }

    // WSA_PYTHON, then python3, then python: the first that is Python 3.10 or later.
    private static string Python()
    {
        var tried = new List<string>();
        foreach (var candidate in new[] { Environment.GetEnvironmentVariable("WSA_PYTHON"), "python3", "python" })
        {
            if (string.IsNullOrWhiteSpace(candidate)) continue;
            tried.Add(candidate);
            try
            {
                var start = new ProcessStartInfo(candidate) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
                foreach (var argument in new[] { "-I", "-c", "import sys; print(sys.version_info >= (3, 10))" }) start.ArgumentList.Add(argument);
                using var process = Process.Start(start);
                if (process is null) continue;
                var output = process.StandardOutput.ReadToEnd().Trim();
                process.WaitForExit();
                if (process.ExitCode == 0 && output == "True") return candidate;
            }
            catch (System.ComponentModel.Win32Exception)
            {
                // Not installed under this name; try the next.
            }
        }
        throw new InvalidOperationException("The rules-to-Python parity checks need Python 3.10 or later (tried " + string.Join(", ", tried) +
                                            "). Install it, or name it in WSA_PYTHON.");
    }

    private sealed record ArithmeticCase(JsonArray Case, string Expected);

    // Seeded cases over the decimal range: scales from 0 to 28, coefficients up to 96 bits, both signs, and the edges.
    private static List<ArithmeticCase> Arithmetic()
    {
        var random = new Random(20261218);
        var edges = new[]
        {
            "0", "1", "-1", "0.5", "-0.5", "2.5", "-2.5", "1.0", "0.00", "10", "3", "7", "0.1", "1000000",
            "79228162514264337593543950335", "-79228162514264337593543950335", "0.0000000000000000000000000001"
        };
        string Number()
        {
            if (random.NextDouble() < 0.1) return edges[random.Next(edges.Length)];
            var digits = new[] { 1, 1, 2, 3, 5, 8, 12, 15, 20, 25, 28, 29 }[random.Next(12)];
            var text = new StringBuilder();
            for (var index = 0; index < digits; index++) text.Append((char)('0' + random.Next(10)));
            var coefficient = System.Numerics.BigInteger.Parse(text.ToString(), CultureInfo.InvariantCulture);
            if (coefficient > (System.Numerics.BigInteger.One << 96) - 1) coefficient >>= 4;
            var scale = new[] { 0, 0, 1, 2, 2, 3, 4, 6, 10, 15, 20, 27, 28, random.Next(29) }[random.Next(14)];
            var plain = coefficient.ToString(CultureInfo.InvariantCulture).PadLeft(scale + 1, '0');
            var number = scale == 0 ? plain : plain[..^scale] + "." + plain[^scale..];
            return (random.NextDouble() < 0.4 ? "-" : "") + number;
        }
        string Text()
        {
            string Pick(params string[] choices) => choices[random.Next(choices.Length)];
            return Pick("", " ", "\t", "  ") + Pick("", "", "-", "+") +
                   Pick("", "1", "12", "1,234", "0", "007", ",", "1,", "123456789012345678901234567890", "79228162514264337593543950335") +
                   Pick("", ".", ".5", ".50", ".0000000000000000000000000000001", ".99999999999999999999999999995",
                       ".00000000000000000000000000005", ".00000000000000000000000000015") +
                   Pick("", "", "-", "+", "e2", "x") + Pick("", " ", "\n");
        }
        var decimals = new[] { "0", "1", "2", "3", "10", "12", "-1", "2.7" };
        decimal Parse(string text) => decimal.Parse(text, NumberStyles.Number, CultureInfo.InvariantCulture);
        var cases = new List<ArithmeticCase>(ArithmeticCases);
        while (cases.Count < ArithmeticCases)
        {
            var pick = random.Next(20);
            string[] arguments;
            string operation;
            if (pick == 0)
            {
                operation = "parse";
                arguments = [Text()];
            }
            else if (pick < 8)
            {
                operation = new[] { "negate", "abs", "format", "round", "ceil", "floor", "format" }[pick - 1];
                arguments = operation is "round" or "ceil" or "floor" ? [Number(), decimals[random.Next(decimals.Length)]] : [Number()];
            }
            else if (pick < 10)
            {
                operation = pick == 8 ? "avg" : "clamp";
                arguments = [Number(), Number(), Number()];
            }
            else
            {
                operation = new[] { "add", "subtract", "multiply", "divide", "min", "max", "less", "equal", "add", "divide" }[pick - 10];
                arguments = [Number(), Number()];
            }

            string expected;
            try
            {
                var values = operation == "parse" ? [] : arguments.Select(Parse).ToArray();
                expected = operation switch
                {
                    "parse" => decimal.TryParse(arguments[0], NumberStyles.Number, CultureInfo.InvariantCulture, out var parsed)
                        ? parsed.ToString(CultureInfo.InvariantCulture) : "fail",
                    "format" => RuleTemplate.Render("{a}", new Dictionary<string, RuleValue> { ["a"] = RuleValue.OfNumber(values[0]) }, 500),
                    "less" => values[0] < values[1] ? "true" : "false",
                    "equal" => values[0] == values[1] ? "true" : "false",
                    _ => (operation switch
                    {
                        "negate" => -values[0],
                        "abs" => RuleMath.Abs(values[0]),
                        "round" => RuleMath.Round(values[0], values[1]),
                        "ceil" => RuleMath.Ceil(values[0], values[1]),
                        "floor" => RuleMath.Floor(values[0], values[1]),
                        "avg" => RuleMath.Avg(values),
                        "clamp" => RuleMath.Clamp(values[0], values[1], values[2]),
                        "add" => values[0] + values[1],
                        "subtract" => values[0] - values[1],
                        "multiply" => values[0] * values[1],
                        "divide" => RuleMath.Divide(values[0], values[1]),
                        "min" => RuleMath.Min(values),
                        _ => RuleMath.Max(values)
                    }).ToString(CultureInfo.InvariantCulture)
                };
            }
            catch (OverflowException)
            {
                expected = "failed " + RuleMath.Overflow().Code;
            }
            catch (RuleExpressionException ex)
            {
                expected = "failed " + ex.Code;
            }
            cases.Add(new(new JsonArray([operation, .. arguments.Select(argument => (JsonNode)argument)]), expected));
        }
        return cases;
    }
}
