using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using WellSiteAutoPilot.Application.Logic;
using WellSiteAutoPilot.Application.Logic.Projects;
using WellSiteAutoPilot.Application.Logic.Rules;
using WellSiteAutoPilot.Domain.Logic;
using WellSiteAutoPilot.Integration.Contracts.Providers;
using WellSiteAutoPilot.ModuleSdk;
using WellSiteAutoPilot.ModuleSdk.Rules;

/// <summary>
/// The rules modules the code writers are held to the engine on: every shipped sample and the fixtures under rules-to-code,
/// which between them use every function and operator of the formula language and set every field of every program record.
/// </summary>
internal static class RulesParitySources
{
    public const string FixturesFolder = "rules-to-code";

    public sealed record Source(string Name, LogicModuleManifest Manifest, string RulesJson, string ScenariosJson);

    public static async Task<List<Source>> LoadAsync()
    {
        var sources = new List<Source>();
        foreach (var sample in GuidedModuleSamples.List())
            sources.Add(new(sample.Info.Id, await ManifestAsync(sample.ManifestJson), sample.RulesJson, sample.ScenariosJson));
        foreach (var folder in Directory.GetDirectories(Path.Combine(AppContext.BaseDirectory, FixturesFolder)).Order(StringComparer.Ordinal))
            sources.Add(new(Path.GetFileName(folder), await ManifestAsync(File.ReadAllText(Path.Combine(folder, ModuleProjectFormat.ManifestFileName))),
                File.ReadAllText(Path.Combine(folder, ModuleProjectFormat.RulesFileName)),
                File.ReadAllText(Path.Combine(folder, ModuleProjectFormat.ScenariosFileName))));
        if (sources.Count < GuidedModuleSamples.Registered.Count + 2)
            throw new InvalidOperationException("The rules-to-code fixtures were not copied beside the checks.");
        return sources;
    }

    /// <summary>The adapter a source's project is written for. Its stub needs one asset type; what it reads plays no part in the code.</summary>
    public static GuidedProviderOption Provider(LogicModuleManifest manifest)
    {
        var adapterKey = manifest.RequiredAdapterKey ?? "adapter";
        return new GuidedProviderOption(adapterKey, "Adapter", [],
            [new AdapterAssetReads(new AdapterAssetType("Well", AdapterAssetNoun.Well),
                new AdapterReadRule(adapterKey, "Well", new HashSet<string>(StringComparer.Ordinal)))], 1);
    }

    public static Dictionary<string, decimal> Numbers(JsonNode? pairs) =>
        (pairs?.AsArray() ?? []).ToDictionary(item => (string)item!["name"]!, item => (decimal)item!["value"]!, StringComparer.Ordinal);

    public static Dictionary<string, string>? Texts(JsonNode? pairs) =>
        pairs?.AsArray().ToDictionary(item => (string)item!["name"]!, item => (string)item!["value"]!, StringComparer.Ordinal);

    public static readonly Guid Asset = Guid.Parse("4f0c1f3e-0a59-4c55-9a43-7d2c1b9e6a10");
    public static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    /// <summary>The scenario's context in the fixture envelope the offline runners read (contract-v1).</summary>
    public static string Envelope(Source source, RulesModuleShape shape, Scenario scenario) =>
        new JsonObject { ["contractVersion"] = 1, ["context"] = Context(source, shape, scenario) }.ToJsonString();

    /// <summary>The repository the checks run from, found upward from their output folder.</summary>
    public static string RepositoryRoot()
    {
        for (var folder = new DirectoryInfo(AppContext.BaseDirectory); folder is not null; folder = folder.Parent)
            if (File.Exists(Path.Combine(folder.FullName, "WellSiteAutoPilot.slnx"))) return folder.FullName;
        throw new InvalidOperationException("The checks must run from inside the repository.");
    }

    /// <summary>A process's exit code and output, with its input written and closed first.</summary>
    public static (int ExitCode, string Output, string Error) Run(string program, IEnumerable<string> arguments, string? input = null)
    {
        var start = new ProcessStartInfo(program)
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            StandardInputEncoding = new UTF8Encoding(false),
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        using var process = Process.Start(start) ?? throw new InvalidOperationException(program + " did not start.");
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        if (input is not null) process.StandardInput.Write(input);
        process.StandardInput.Close();
        process.WaitForExit();
        return (process.ExitCode, output.Result, error.Result);
    }

    public sealed record Scenario(string Name, IReadOnlyDictionary<string, RuleValue> Inputs, IReadOnlyDictionary<string, RuleValue> Settings,
        RulesRunContext Context, JsonObject Request);

    public static List<Scenario> Scenarios(Source source, LogicModuleManifest manifest, RulesDefinition definition)
    {
        var inputs = manifest.DataRequirements.Select(RulesInput.From).ToArray();
        var scenarios = new List<Scenario>();
        foreach (var scenario in JsonNode.Parse(source.ScenariosJson)!.AsArray())
        {
            var values = GuidedRulesCases.InputValues(inputs, Numbers(scenario!["values"]), Texts(scenario["textValues"]));
            var settings = GuidedRulesCases.SettingValues(Numbers(scenario["settings"]), Texts(scenario["textSettings"]));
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

    public static JsonObject Encode(IReadOnlyDictionary<string, RuleValue> values) =>
        new(values.Select(item => KeyValuePair.Create(item.Key, (JsonNode?)(item.Value.Kind switch
        {
            RuleValueKind.Number => new JsonObject { ["kind"] = "Number", ["number"] = item.Value.Number.ToString(CultureInfo.InvariantCulture) },
            RuleValueKind.Boolean => new JsonObject { ["kind"] = "Boolean", ["boolean"] = item.Value.Boolean },
            _ => new JsonObject { ["kind"] = "Text", ["text"] = item.Value.Text }
        }))));

    public static JsonObject Context(Source source, RulesModuleShape shape, Scenario scenario)
    {
        var time = scenario.Context.EvaluationTimeUtc;
        var empty = scenario.Context.EmptyHistoryInputs ?? [];
        var inputs = new List<LogicInputValue>();
        foreach (var declared in shape.Inputs)
        {
            if (!scenario.Inputs.TryGetValue(declared.Name, out var value) || empty.Contains(declared.Name)) continue;
            var requirement = source.Manifest.DataRequirements.First(item => item.Id == declared.RequirementId);
            inputs.Add(value.Kind == RuleValueKind.Text
                ? new LogicInputValue(declared.RequirementId, Asset, requirement.Quantity, 0m, requirement.CanonicalUnit ?? "", time, "Good", "parity", value.Text)
                : new LogicInputValue(declared.RequirementId, Asset, requirement.Quantity, value.Number, requirement.CanonicalUnit ?? "", time, "Good", "parity"));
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

    // Both sides as canonical JSON: object members in name order, numbers exactly as written (70.0 is not 70), text as text.
    public static void Same(JsonNode? expected, JsonNode? actual, string label)
    {
        var want = Canonical(expected);
        var got = Canonical(actual);
        if (want != got)
            throw new InvalidOperationException($"{label} differs between the engine and the Python code.\nEngine: {want}\nPython: {got}");
    }

    public static string Canonical(JsonNode? node)
    {
        var builder = new StringBuilder();
        Write(node, builder);
        return builder.ToString();
    }

    public static void Write(JsonNode? node, StringBuilder builder)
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

    private static async Task<LogicModuleManifest> ManifestAsync(string json)
    {
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(json));
        return await LogicModuleManifestReader.ReadDraftAsync(stream);
    }
}
