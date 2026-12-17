using WellSiteAutoPilot.Application.Connections;
using WellSiteAutoPilot.Integration.Contracts.Providers;

namespace WellSiteAutoPilot.Tests.Shared;

/// <summary>A rule source that always answers with the same rules, in place of the Gateway.</summary>
internal sealed class FixedReadRuleSource(AdapterReadRuleSet rules) : IAdapterReadRuleSource
{
    /// <summary>The shipped adapters' rules (<see cref="ShippedReadRules"/>), as a Server with the standard Gateway reads them.</summary>
    public static FixedReadRuleSource Shipped => new(ShippedReadRules.Set);

    public Task<AdapterReadRuleSet> GetAsync(CancellationToken cancellationToken = default) => Task.FromResult(rules);
}
