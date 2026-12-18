using WellSiteAutoPilot.Application.Logic.Projects;
using WellSiteAutoPilot.Failures;

/// <summary>
/// Checks a module project folder offline, with the same reader the app imports with: if this command calls a project valid,
/// the app can take it back, provided its adapter is installed at the same or a newer description version. When the project
/// has its generated adapter stub, each input is also checked against what the adapter can read, with the app's own rule.
/// </summary>
internal static class ModuleProjectCommand
{
    // Source control and links are not part of a project, and a link could reach outside the folder.
    private static readonly EnumerationOptions Walk = new()
    {
        RecurseSubdirectories = true,
        AttributesToSkip = FileAttributes.ReparsePoint,
        IgnoreInaccessible = false
    };

    public static async Task<int> ValidateAsync(string folder)
    {
        try
        {
            var project = await ModuleProjectFormat.ReadAsync(await ReadFolderAsync(folder));
            var manifest = project.Content.Manifest;
            Console.WriteLine($"Valid {(project.Definition == ModuleProjectDefinitionKind.Rules ? "rules" : "code")} project: {manifest.ModuleId} {manifest.Version}, " +
                              $"written for {project.Adapter.DisplayName} ({project.Adapter.Key}, description version {project.Adapter.DescriptionVersion}).");
            if (project.Ignored.Count > 0)
                Console.WriteLine("Not read: " + string.Join(", ", project.Ignored));
            if (project.AdapterAssetTypes is not { } assetTypes)
            {
                Console.WriteLine($"Inputs not checked against the adapter: the project has no {ModuleProjectFormat.AdapterFileName}. " +
                                  "Copy the stub for this adapter from modules/authoring/adapters.");
                return 0;
            }

            var unserved = ModuleProjectFormat.UnservedInputs(project, new ModuleProjectAdapterStub(project.Adapter, assetTypes).Rules());
            foreach (var input in unserved)
                Console.Error.WriteLine($"{input.Reason}: input {input.InputId} ({input.Quantity}): {input.Explanation}.");
            if (unserved.Count > 0) return 2;
            Console.WriteLine($"Every input is one {project.Adapter.DisplayName} can serve, or comes from one of its external sources.");
            return 0;
        }
        catch (WellSiteAutoPilotException exception)
        {
            Console.Error.WriteLine($"{exception.Code}: {exception.SafeDetail}");
            return 2;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine(exception.Message);
            return 2;
        }
    }

    private static async Task<IReadOnlyList<ModuleProjectEntry>> ReadFolderAsync(string folder)
    {
        var root = new DirectoryInfo(folder);
        if (!root.Exists) throw new DirectoryNotFoundException($"'{folder}' is not a folder.");
        var files = root.EnumerateFiles("*", Walk)
            .Select(file => (File: file, Path: Path.GetRelativePath(root.FullName, file.FullName).Replace('\\', '/')))
            .Where(item => !item.Path.StartsWith(".git/", StringComparison.Ordinal))
            .Take(ModuleProjectFormat.MaximumEntries + 1).ToArray();
        // Size is checked before anything is read, so a stray large file fails fast; the reader checks again.
        if (files.Sum(item => item.File.Length) > ModuleProjectFormat.MaximumProjectBytes)
            throw new WellSiteAutoPilotException("MODULE_PROJECT_INVALID", FailureKind.Validation, "The project is larger than 256 MB.");
        var entries = new List<ModuleProjectEntry>(files.Length);
        foreach (var (file, path) in files)
            entries.Add(new ModuleProjectEntry(path, await File.ReadAllBytesAsync(file.FullName)));
        return entries;
    }
}
