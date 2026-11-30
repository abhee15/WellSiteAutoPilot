using WellSiteAutoPilot.Integration.CygNet.Adapter;

internal static class HostDomainChecks
{
    public static void Run()
    {
        var found = CygNetHostDomains.Collect(
        [
            new("user", "27212", "10.5.240.53"),
            new("machine", "27212", "10.5.240.53"),
            new("user", "22567", "10.1.1.1"),
            new("machine", "0", "10.1.1.2"),
            new("machine", "70000", "10.1.1.2"),
            new("machine", "abc", "10.1.1.2"),
            new("machine", "31000", " "),
            new("machine", "32000", null),
        ]);
        Expect(found.Select(domain => (domain.Domain, domain.Scope)).SequenceEqual([(22567, "user"), (27212, "machine")]),
            "host domains keep valid numbers with a known ARS, prefer machine scope and sort by number");
        Expect(CygNetHostDomains.Collect([]).Count == 0, "no entries, no domains");
    }

    private static void Expect(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException("FAILED: " + message);

    }
}
