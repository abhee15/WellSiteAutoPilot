using System.Text.RegularExpressions;

/// <summary>
/// CygNet clients are reached through dynamic calls, so an interface cannot stop a write. This scan is the guard: every member the
/// CygNet project invokes on a provider object must be on the read-only allow-list, and reflection that could reach another
/// member is refused. Adding a provider call means adding it here, in review.
/// </summary>
internal static partial class ReadOnlyInvocationChecks
{
    private static readonly HashSet<string> ProviderReads = new(StringComparer.Ordinal)
    {
        "GetAlarmsForPoints", "GetAmbientDomain", "GetAssociatedService", "GetDataGroupList", "GetDataGroupTransactions", "GetDeviceIdListFromFacilityId",
        "GetDeviceProperties", "GetFacilityTagList", "GetHistoricalEntriesReverse",
        "GetPointTagList", "GetPointValueRecord", "GetServiceList", "ReadFacilityRecords", "ReadPointRecord", "ReadPointRecords",
    };

    // Framework or in-project members whose names look like provider verbs.
    private static readonly HashSet<string> Benign = new(StringComparer.Ordinal)
    {
        "GetOrAdd", "GetType", "GetValueOrDefault", "GetValue", "GetValues", "GetCurrentAsync", "Add", "AddDays", "AddRange", "CreateInstance", "TryAdd", "StartsWith", "EndsWith", "GetSubKeyNames", "OpenSubKey", "OpenBaseKey",
    };

    private static readonly Regex Verb = VerbPattern();

    // Read-style names are provider calls only in files that use dynamic dispatch; elsewhere they are ordinary framework calls.
    private static readonly Regex ReadVerb = ReadVerbPattern();

    private static readonly string[] Reflection = ["InvokeMember", "DynamicInvoke", "GetMethod(", "GetMethods(", "MethodInfo", ".Invoke("];

    public static void Run()
    {
        var root = FindProject();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var file in Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories)
                     .Where(path => !path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") &&
                                    !path.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}")))
        {
            var source = File.ReadAllText(file);
            foreach (Match call in InvocationPattern().Matches(source))
            {
                var name = call.Groups[1].Value;
                if (!Verb.IsMatch(name) || Benign.Contains(name) || ReadVerb.IsMatch(name) && !source.Contains("dynamic", StringComparison.Ordinal))
                    continue;
                if (!ProviderReads.Contains(name))
                    throw new InvalidOperationException($"{Path.GetFileName(file)} invokes '{name}', which is not on the read-only CygNet allow-list.");
                seen.Add(name);
            }
            foreach (var token in Reflection)
                if (source.Contains(token, StringComparison.Ordinal))
                    throw new InvalidOperationException($"{Path.GetFileName(file)} uses reflection ('{token}') that could bypass the read-only allow-list.");
        }
        if (!seen.SetEquals(ProviderReads))
            throw new InvalidOperationException("The read-only allow-list has entries no code uses: " + string.Join(", ", ProviderReads.Except(seen)));

        RejectsWriteStyleCalls();
        Console.WriteLine("CygNet read-only invocation allow-list: every provider call is an allowed read, reflection is absent, write-style calls are rejected.");
    }

    private static void RejectsWriteStyleCalls()
    {
        foreach (var name in new[] { "SendCommand", "PollPoint", "SetPointValue", "WriteValue", "DeletePoint", "UpdateRecord", "AcknowledgeAlarm", "ExecuteCommand" })
            if (!Verb.IsMatch(name) || ProviderReads.Contains(name) || Benign.Contains(name))
                throw new InvalidOperationException($"A write-style call '{name}' would not be rejected by the allow-list scan.");
    }

    private static string FindProject()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, "src", "integration", "WellSiteAutoPilot.Integration.CygNet");
            if (Directory.Exists(candidate))
                return candidate;
        }
        throw new DirectoryNotFoundException("The CygNet integration project was not found above the test output.");
    }

    [GeneratedRegex(@"\.\s*([A-Z]\w*)\s*\(")]
    private static partial Regex InvocationPattern();

    [GeneratedRegex("^(Get|Read)[A-Z]")]
    private static partial Regex ReadVerbPattern();

    [GeneratedRegex("^(Get|Read|Set|Write|Send|Poll|Add|Remove|Delete|Update|Create|Clear|Acknowledge|Execute|Invoke|Save|Store|Put|Insert|Reset|Enable|Disable|Start|Stop|Subscribe|Apply|Post)[A-Z]?")]
    private static partial Regex VerbPattern();
}
