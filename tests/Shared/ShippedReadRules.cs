using WellSiteAutoPilot.Integration.Contracts.Providers;
using WellSiteAutoPilot.IntegrationGateway.Adapters;

namespace WellSiteAutoPilot.Tests.Shared;

/// <summary>
/// The read rules the shipped adapters' own descriptors imply, built the way the Server builds them from the Gateway's adapter
/// list. Tests judge reads against these, never against a fixed list, so they follow whatever the adapters describe.
/// </summary>
internal static class ShippedReadRules
{
    public static AdapterReadRuleSet Set { get; } = AdapterReadRuleSet.From(new AdapterCatalog().List());

    /// <summary>The rule of the adapter's one readable asset type; null when nothing can be read from the adapter.</summary>
    public static AdapterReadRule? Find(string adapterKey) => Set.For(adapterKey)?.Single();
}
