using WellSiteAutoPilot.Application.Logic.Rules;

/// <summary>
/// Writes the rules contract (definition schema and language) into the repository, or checks the checked-in copy is
/// current. The web app generates its rules types from these files, so write them after changing the rules records,
/// the engine's limits or the function list, then regenerate the web copy.
/// </summary>
internal static class RulesContractCommand
{
    public static int Run(bool write, string repositoryRoot)
    {
        var folder = Path.Combine(repositoryRoot, RulesContract.Folder);
        if (!Directory.Exists(Path.Combine(repositoryRoot, "modules")))
        {
            Console.Error.WriteLine($"'{Path.GetFullPath(repositoryRoot)}' is not the repository root.");
            return 2;
        }

        var stale = 0;
        foreach (var (name, content) in RulesContract.Files())
        {
            var path = Path.Combine(folder, name);
            var current = File.Exists(path) ? File.ReadAllText(path).ReplaceLineEndings("\n") : null;
            if (current == content) continue;
            stale++;
            if (write)
            {
                Directory.CreateDirectory(folder);
                File.WriteAllText(path, content);
                Console.WriteLine($"Wrote {RulesContract.Folder}/{name}");
            }
            else
            {
                Console.Error.WriteLine($"{RulesContract.Folder}/{name} is out of date. Run: {RulesContract.RegenerateCommand}");
            }
        }

        if (stale == 0) Console.WriteLine("The rules contract is current.");
        return write || stale == 0 ? 0 : 1;
    }
}
