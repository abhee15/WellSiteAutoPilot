using System.Globalization;
using WellSiteAutoPilot.Integration.Contracts.Providers;
using WellSiteAutoPilot.Integration.CygNet;
using WellSiteAutoPilot.Integration.CygNet.Adapter;

namespace WellSiteAutoPilot.IntegrationGateway.Adapters;

/// <summary>Offers values for a setting from what this server already knows, so people pick instead of typing.</summary>
public static class AdapterSettingSuggester
{
    /// <summary>Null when the adapter is not installed, has no such setting or does not offer values for it.</summary>
    public static IReadOnlyList<AdapterSettingSuggestion>? Suggest(AdapterCatalog catalog, string adapterKey, string fieldKey)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        return catalog.FindRegistration(adapterKey) is { } registration &&
               registration.Descriptor.Fields.Any(field => field.Key == fieldKey && field.HasSuggestions)
            ? registration.SuggestSetting?.Invoke(fieldKey)
            : null;
    }

    /// <summary>The CygNet domains this server's own CygNet client knows, machine-wide or in a user profile.</summary>
    public static IReadOnlyList<AdapterSettingSuggestion>? CygNetDomains(string fieldKey) =>
        fieldKey == CygNetAdapter.DomainSetting ? Domains(CygNetRegistryDomains.Read()) : null;

    public static IReadOnlyList<AdapterSettingSuggestion> Domains(IEnumerable<CygNetHostDomain> domains) =>
        [.. domains.Select(domain => new AdapterSettingSuggestion(
            domain.Domain.ToString(CultureInfo.InvariantCulture),
            domain.Domain.ToString(CultureInfo.InvariantCulture) +
                (domain.Scope == CygNetHostDomains.MachineScope ? " (known to this server)" : " (known to a user profile on this server)")))];
}
