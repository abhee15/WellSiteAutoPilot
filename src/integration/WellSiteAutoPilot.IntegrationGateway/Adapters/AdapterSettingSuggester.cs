using System.Globalization;
using WellSiteAutoPilot.Integration.Contracts.Providers;
using WellSiteAutoPilot.Integration.CygNet;
using WellSiteAutoPilot.Integration.CygNet.Adapter;

namespace WellSiteAutoPilot.IntegrationGateway.Adapters;

/// <summary>Offers values for a setting from what this server already knows, so people pick instead of typing. One branch per adapter that does.</summary>
public static class AdapterSettingSuggester
{
    /// <summary>Null when the adapter has no such setting or does not offer values for it.</summary>
    public static IReadOnlyList<AdapterSettingSuggestion>? Suggest(AdapterDescriptor descriptor, string fieldKey)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        if (!descriptor.Fields.Any(field => field.Key == fieldKey && field.HasSuggestions))
            return null;
        if (descriptor.Key == CygNetAdapter.Key && fieldKey == CygNetAdapter.DomainSetting)
            return Domains(CygNetRegistryDomains.Read());
        return null;
    }

    public static IReadOnlyList<AdapterSettingSuggestion> Domains(IEnumerable<CygNetHostDomain> domains) =>
        [.. domains.Select(domain => new AdapterSettingSuggestion(
            domain.Domain.ToString(CultureInfo.InvariantCulture),
            domain.Domain.ToString(CultureInfo.InvariantCulture) +
                (domain.Scope == CygNetHostDomains.MachineScope ? " (known to this server)" : " (known to a user profile on this server)")))];
}
