using System.Text.Json;
using WellSiteAutoPilot.Integration.Contracts.Providers;
using WellSiteAutoPilot.Integration.CygNet;
using WellSiteAutoPilot.IntegrationGateway.Adapters;

/// <summary>
/// An adapter's DescriptionVersion tells a downloaded project which description it was written against, so an import knows when
/// the installed adapter is older than the project (ADR-013). It is only useful if it moves whenever the authoring surface does.
/// tests/fixtures/adapter-description-versions.json records the fingerprint of each version of each installed adapter's authoring
/// surface (<see cref="AdapterDescriptionFingerprint"/>), and only ever grows. This check fails when the surface changed but the
/// version did not, when a version went down, when a new version is not recorded, and when the record names an adapter that is
/// not installed. With <see cref="AdapterStubChecks.WriteVariable"/> set to 1 it records new versions, and still refuses to change
/// the fingerprint of a version already recorded.
/// </summary>
internal static class AdapterDescriptionVersionChecks
{
    private const string RecordPath = "tests/fixtures/" + RecordName;
    private const string RecordName = "adapter-description-versions.json";
    private const string Regenerate =
        "Raise the adapter's DescriptionVersion when its authoring surface changes, then run from the repository root: " +
        AdapterStubChecks.WriteVariable + "=1 dotnet run --project tests/WellSiteAutoPilot.ConnectionImportTests";

    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    public static async Task RunAsync()
    {
        var installed = new AdapterCatalog(new CygNetApiClient()).List()
            .ToDictionary(adapter => adapter.Key, StringComparer.Ordinal);
        var writing = Environment.GetEnvironmentVariable(AdapterStubChecks.WriteVariable) == "1";
        var path = writing ? RecordPath : Path.Combine(AppContext.BaseDirectory, RecordName);
        var record = File.Exists(path)
            ? JsonSerializer.Deserialize<DescriptionVersionRecord>(await File.ReadAllTextAsync(path), Options) ?? new([])
            : new([]);

        var problems = new List<string>();
        var expected = new List<AdapterVersions>();
        foreach (var adapter in installed.Values.OrderBy(item => item.Key, StringComparer.Ordinal))
        {
            var fingerprint = AdapterDescriptionFingerprint.Of(adapter);
            var versions = record.Adapters.FirstOrDefault(item => item.Key == adapter.Key)?.Versions ?? [];
            var latest = versions.Count == 0 ? 0 : versions.Max(item => item.DescriptionVersion);
            var same = versions.FirstOrDefault(item => item.DescriptionVersion == adapter.DescriptionVersion);
            if (adapter.DescriptionVersion < latest)
                problems.Add($"'{adapter.Key}' is at description version {adapter.DescriptionVersion}, below the recorded {latest}. A version never goes down.");
            else if (same is not null && same.Fingerprint != fingerprint)
                problems.Add($"The authoring surface of '{adapter.Key}' changed, but its DescriptionVersion is still {adapter.DescriptionVersion}. " +
                             "Projects written against the old surface would import as if nothing changed.");
            else if (same is null)
                problems.Add($"Description version {adapter.DescriptionVersion} of '{adapter.Key}' is not recorded.");
            expected.Add(new(adapter.Key, same is null && adapter.DescriptionVersion > latest
                ? [.. versions, new VersionEntry(adapter.DescriptionVersion, fingerprint)]
                : versions));
        }
        foreach (var stale in record.Adapters.Where(item => !installed.ContainsKey(item.Key)))
            problems.Add($"'{stale.Key}' is recorded but not installed.");

        var text = JsonSerializer.Serialize(new DescriptionVersionRecord(expected), Options).ReplaceLineEndings("\n") + "\n";
        if (writing)
        {
            // Writing records new versions and drops adapters that are gone; it never rewrites a recorded fingerprint.
            var refused = problems.Where(problem => problem.Contains("changed", StringComparison.Ordinal) ||
                                                    problem.Contains("goes down", StringComparison.Ordinal)).ToArray();
            if (refused.Length > 0) throw new InvalidOperationException(string.Join("\n", refused) + "\n" + Regenerate);
            await File.WriteAllTextAsync(RecordPath, text);
            Console.WriteLine($"Wrote {RecordPath}. Build and run again to check it.");
            return;
        }

        if (problems.Count > 0)
            // The expected record goes into the log so a new version can be reviewed (and copied) where the CI ran.
            throw new InvalidOperationException("Adapter description versions do not match their authoring surfaces. " + Regenerate + "\n" +
                                                string.Join("\n", problems) +
                                                $"\nExpected {RecordPath} once any version that needs raising is raised:\n" +
                                                $"----- BEGIN {RecordName} -----\n{text}----- END {RecordName} -----");
        Console.WriteLine($"Adapter description versions match their authoring surfaces for {string.Join(", ", installed.Keys.Order(StringComparer.Ordinal))}.");
    }

    private sealed record DescriptionVersionRecord(IReadOnlyList<AdapterVersions> Adapters);

    private sealed record AdapterVersions(string Key, IReadOnlyList<VersionEntry> Versions);

    private sealed record VersionEntry(int DescriptionVersion, string Fingerprint);
}
