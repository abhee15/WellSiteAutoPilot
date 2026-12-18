using System.Text;
using System.Text.Json.Nodes;
using WellSiteAutoPilot.Application.Logic;
using WellSiteAutoPilot.Application.Logic.Projects;
using WellSiteAutoPilot.Domain.Logic;
using WellSiteAutoPilot.Integration.Contracts.Providers;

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

    private static async Task<LogicModuleManifest> ManifestAsync(string json)
    {
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(json));
        return await LogicModuleManifestReader.ReadDraftAsync(stream);
    }
}
