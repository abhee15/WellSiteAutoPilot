using WellSiteAutoPilot.Integration.Contracts.Providers;
using WellSiteAutoPilot.Integration.CygNet.Adapter;
using WellSiteAutoPilot.IntegrationGateway.Adapters;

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
        var offered = AdapterSettingSuggester.Domains(found);
        Expect(offered.Select(item => item.Value).SequenceEqual(["22567", "27212"]) && offered[1].Label.Contains("known to this server") &&
            offered[0].Label.Contains("user profile"), "domains become suggestions that say who knows them");
        var domain = CygNetAdapter.Descriptor.Fields.Single(field => field.Key == CygNetAdapter.DomainSetting);
        Expect(domain.HasSuggestions && CygNetAdapter.Descriptor.Fields.Count(field => field.HasSuggestions) == 1,
            "only the CygNet domain setting offers suggestions");
        var catalog = new AdapterCatalog();
        Expect(AdapterSettingSuggester.Suggest(catalog, CygNetAdapter.Key, CygNetAdapter.SiteServiceSetting) is null &&
            AdapterSettingSuggester.Suggest(catalog, "foresite", "domain") is null &&
            AdapterSettingSuggester.Suggest(catalog, "nonexistent", "domain") is null,
            "settings that do not offer suggestions answer none");
        Expect(AdapterSettingSuggester.CygNetDomains(CygNetAdapter.SiteServiceSetting) is null,
            "CygNet offers domains only for its domain setting");
    }

    private static void Expect(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException("FAILED: " + message);

    }
}
