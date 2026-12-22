using System.Text.Json;
using WellSiteAutoPilot.Failures;

namespace WellSiteAutoPilot.Application.Logic;

/// <summary>What the catalogue shows about a sample, before anyone starts it.</summary>
public sealed record GuidedModuleSampleInfo(
    string Id,
    string Title,
    string Summary,
    string AdapterKey,
    string Category,
    IReadOnlyList<string> Tags,
    IReadOnlyList<string> Showcases,
    IReadOnlyList<string> Limitations);

/// <summary>
/// One controller setpoint a sample reads, as the sample suggests it: the input's id and the name its rules use, and where the
/// controller the sample was written for keeps it. Group and element names differ by controller and provider, so the author
/// confirms or changes each one when starting the sample (see <see cref="GuidedSampleSetpoints"/>).
/// </summary>
public sealed record GuidedSampleSetpoint(string InputId, string Name, string Group, int? Ordinal, string ElementId, string Unit);

/// <summary>A sample bundle: catalogue metadata beside the manifest, rules and scenarios of one working module.</summary>
public sealed record GuidedModuleSample(GuidedModuleSampleInfo Info, string ManifestJson, string RulesJson, string ScenariosJson)
{
    /// <summary>The setpoints the sample reads, in manifest order; empty when it reads none.</summary>
    public IReadOnlyList<GuidedSampleSetpoint> Setpoints { get; } = GuidedSampleSetpoints.Of(ManifestJson);
}

/// <summary>
/// Working example modules shipped inside the application. Each lives in its own folder under Logic/Samples with
/// sample.json, module.manifest.json, module.rules.json and scenarios.json (the draft's saved scenarios).
/// Adding a sample is dropping a folder there and adding its id to <see cref="Registered"/>.
/// </summary>
public static class GuidedModuleSamples
{
    public static readonly IReadOnlyList<string> Registered = ["vsd-target-fillage", "rod-buckling-downstroke-speed", "unico-target-fillage", "auc-basic-setpoints",
        "cygnet-low-fillage-review", "cygnet-pressure-differential", "cygnet-rod-load-check", "cygnet-average-fillage-review"];

    private static readonly Lazy<IReadOnlyList<GuidedModuleSample>> Loaded = new(() => Registered.Select(Load).ToArray());
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);

    public static IReadOnlyList<GuidedModuleSample> List() => Loaded.Value;

    public static GuidedModuleSample Find(string sampleId) =>
        List().FirstOrDefault(item => string.Equals(item.Info.Id, sampleId, StringComparison.Ordinal)) ??
        throw new WellSiteAutoPilotException("GUIDED_SAMPLE_NOT_FOUND", FailureKind.NotFound, "That sample module was not found.");

    private static GuidedModuleSample Load(string folder)
    {
        var info = JsonSerializer.Deserialize<GuidedModuleSampleInfo>(Read(folder, "sample.json"), Options) ??
            throw new InvalidOperationException("Sample " + folder + " has no catalogue entry.");
        if (!string.Equals(info.Id, folder, StringComparison.Ordinal))
            throw new InvalidOperationException("Sample " + folder + " must use its folder name as its id.");
        return new(info, Read(folder, "module.manifest.json"), Read(folder, "module.rules.json"), Read(folder, "scenarios.json"));
    }

    private static string Read(string folder, string file)
    {
        var assembly = typeof(GuidedModuleSamples).Assembly;
        var suffix = "Samples/" + folder + "/" + file;
        var name = assembly.GetManifestResourceNames()
            .FirstOrDefault(item => item.Replace('\\', '/').EndsWith(suffix, StringComparison.Ordinal)) ??
            throw new InvalidOperationException("Sample file " + suffix + " is not embedded.");
        using var stream = assembly.GetManifestResourceStream(name)!;
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}
