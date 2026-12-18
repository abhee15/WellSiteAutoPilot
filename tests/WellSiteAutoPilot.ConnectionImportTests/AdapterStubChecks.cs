using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using WellSiteAutoPilot.Application.Logic;
using WellSiteAutoPilot.Application.Logic.Projects;
using WellSiteAutoPilot.Integration.CygNet;
using WellSiteAutoPilot.IntegrationGateway.Adapters;

/// <summary>
/// modules/authoring/adapters holds one generated adapter stub for every installed adapter an author can write a module for
/// (ADR-013). The stubs come from the installed descriptors, never from a hand edit: this check fails when a descriptor's
/// reads change and the stubs were not regenerated, and regenerates them when <see cref="WriteVariable"/> is 1.
/// CygNet is described as on a Gateway with the CygNet API installed, which serves its full set of reads.
/// </summary>
internal static class AdapterStubChecks
{
    public const string WriteVariable = "WSA_WRITE_ADAPTER_STUBS";
    private const string Folder = "modules/authoring/adapters";
    private const string FixtureStub = "tests/fixtures/module-project/" + ModuleProjectFormat.AdapterFileName;
    private const string FixtureProject = "tests/fixtures/module-project/" + ModuleProjectFormat.ProjectFileName;
    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };
    private const string Regenerate =
        "Run from the repository root: " + WriteVariable + "=1 dotnet run --project tests/WellSiteAutoPilot.ConnectionImportTests";

    public static async Task RunAsync()
    {
        var options = await new GuidedProviderCatalogue(new AdapterCatalogueChecks.Gateway(new AdapterCatalog(new CygNetApiClient()).List()))
            .ListAsync();
        var expected = options.ToDictionary(option => option.AdapterKey + ".json",
            option => Encoding.UTF8.GetString(ModuleProjectFormat.WriteAdapterStub(ModuleProjectAdapterStub.From(option)).Content.Span),
            StringComparer.Ordinal);

        if (Environment.GetEnvironmentVariable(WriteVariable) == "1")
        {
            // Run from the repository root; the copies in the build output are stale until the next build.
            Directory.CreateDirectory(Folder);
            foreach (var stale in Directory.GetFiles(Folder, "*.json").Where(path => !expected.ContainsKey(Path.GetFileName(path))))
                File.Delete(stale);
            foreach (var (name, text) in expected) await File.WriteAllTextAsync(Path.Combine(Folder, name), text);
            await File.WriteAllTextAsync(FixtureStub, expected["foresite.json"]);
            // The fixture project names the adapter version it was written against, so it moves with the stub it carries. Only the
            // key and version tie the two together (the reader's rule); the external sources the project uses stay its own.
            var projectFile = JsonNode.Parse(await File.ReadAllTextAsync(FixtureProject))!.AsObject();
            var stubAdapter = StubAdapter(expected["foresite.json"]);
            projectFile["adapter"]!["key"] = stubAdapter["key"]!.DeepClone();
            projectFile["adapter"]!["descriptionVersion"] = stubAdapter["descriptionVersion"]!.DeepClone();
            await File.WriteAllTextAsync(FixtureProject,
                projectFile.ToJsonString(Indented).ReplaceLineEndings("\n") + "\n");
            Console.WriteLine($"Wrote {expected.Count} adapter stubs to {Folder}, the ForeSite stub to {FixtureStub} and its version to {FixtureProject}. " +
                              "Build and run again to check them.");
            return;
        }

        var folder = Path.Combine(AppContext.BaseDirectory, "adapter-stubs");
        var present = new HashSet<string>(StringComparer.Ordinal);
        if (Directory.Exists(folder))
            present.UnionWith(Directory.GetFiles(folder, "*.json").Select(path => Path.GetFileName(path)));
        var problems = new List<string>();
        foreach (var name in present.Where(name => !expected.ContainsKey(name)).Order(StringComparer.Ordinal))
            problems.Add($"{Folder}/{name} is for an adapter that is not installed or cannot be authored against.");
        foreach (var (name, text) in expected.OrderBy(item => item.Key, StringComparer.Ordinal))
        {
            var path = Path.Combine(folder, name);
            if (!present.Contains(name) || (await File.ReadAllTextAsync(path)).ReplaceLineEndings("\n") != text)
                // The expected file goes into the log, so a change can be reviewed (and copied) where the CI ran.
                problems.Add($"{Folder}/{name} is {(present.Contains(name) ? "out of date" : "missing")}. Expected:\n" +
                             $"----- BEGIN {name} -----\n{text}----- END {name} -----");
        }

        if (problems.Count > 0)
            throw new InvalidOperationException("The generated adapter stubs do not match the installed adapters. " + Regenerate +
                                                "\n" + string.Join("\n", problems));

        // The fixture project carries the ForeSite stub, and every input of the shipped sample is one ForeSite serves.
        var fixture = Path.Combine(AppContext.BaseDirectory, "module-project");
        var fixtureAdapter = JsonNode.Parse(await File.ReadAllTextAsync(Path.Combine(fixture, ModuleProjectFormat.ProjectFileName)))?["adapter"];
        var expectedAdapter = StubAdapter(expected["foresite.json"]);
        Check(JsonNode.DeepEquals(fixtureAdapter?["key"], expectedAdapter["key"]) &&
              JsonNode.DeepEquals(fixtureAdapter?["descriptionVersion"], expectedAdapter["descriptionVersion"]),
            $"{FixtureProject} must name the adapter its stub describes, at the same description version. " + Regenerate);
        var project = await ModuleProjectFormat.ReadAsync(await Task.WhenAll(Directory.GetFiles(fixture)
            .Select(async path => new ModuleProjectEntry(Path.GetFileName(path), await File.ReadAllBytesAsync(path)))));
        var foresite = options.Single(option => option.AdapterKey == project.Adapter.Key);
        Check((await File.ReadAllTextAsync(Path.Combine(fixture, ModuleProjectFormat.AdapterFileName))).ReplaceLineEndings("\n") ==
              expected[foresite.AdapterKey + ".json"],
            $"{FixtureStub} must be a copy of {Folder}/{foresite.AdapterKey}.json. " + Regenerate);
        var unserved = ModuleProjectFormat.UnservedInputs(project, foresite.Rules);
        Check(unserved.Count == 0, "The ForeSite sample asks for inputs ForeSite cannot serve: " +
                                   string.Join(", ", unserved.Select(input => $"{input.InputId} {input.Reason}")));
        Check(ModuleProjectFormat.UnservedInputs(project, new ModuleProjectAdapterStub(project.Adapter, project.AdapterAssetTypes!).Rules()).Count == 0,
            "Offline, the stub's reads must judge the sample as the installed adapter does.");
        Console.WriteLine($"Adapter stubs are current for {string.Join(", ", expected.Keys.Order(StringComparer.Ordinal))}.");
    }

    private static JsonNode StubAdapter(string stub) => JsonNode.Parse(stub)!["adapter"]!;

    private static void Check(bool valid, string message) { if (!valid) throw new InvalidOperationException(message); }
}
