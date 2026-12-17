using WellSiteAutoPilot.Integration.Contracts.Providers;
using WellSiteAutoPilot.IntegrationGateway.Adapters;
using WellSiteAutoPilot.IntegrationGateway.Providers;

namespace WellSiteAutoPilot.Tests.Shared;

/// <summary>
/// The read rules the shipped adapters' own descriptors imply, built the way the Server builds them from the Gateway's adapter
/// list. Tests judge reads against these, never against a fixed list, so they follow whatever the adapters describe.
/// CygNet is described with every backend the Gateway can install (history, data groups), as the CI simulator runs it: a
/// CygNet with no historian describes no history reads, so the Server would not pin one.
/// </summary>
internal static class ShippedReadRules
{
    public static AdapterReadRuleSet Set { get; } = AdapterReadRuleSet.From(
        new AdapterCatalog(new SimulatedCygNetClient(new HttpClient())).List());

    /// <summary>The rule of the adapter's one readable asset type; null when nothing can be read from the adapter.</summary>
    public static AdapterReadRule? Find(string adapterKey) => Set.For(adapterKey)?.Single();
}
