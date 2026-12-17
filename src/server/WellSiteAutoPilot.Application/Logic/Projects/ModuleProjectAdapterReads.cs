using WellSiteAutoPilot.Integration.Contracts.Providers;

namespace WellSiteAutoPilot.Application.Logic.Projects;

/// <summary>A structured current read: a quantity the adapter serves as one value of a published schema.</summary>
public sealed record ModuleProjectStructuredRead(string Quantity, string Capability, string SchemaId);

/// <summary>
/// What an adapter lets a module read, exactly as <see cref="AdapterReadRule.FromDescriptor"/> derives it from the adapter's
/// descriptor. Lists are sorted so the same descriptor always gives the same file. It is generated, never written by hand.
/// </summary>
public sealed record ModuleProjectAdapterReads(
    string ResourceKind,
    IReadOnlyList<string> CurrentQuantities,
    IReadOnlyList<ModuleProjectStructuredRead> StructuredCurrentReads,
    IReadOnlyList<string> HistoryQuantities,
    IReadOnlyList<string> WellTestQuantities,
    bool ServesDailyQuantities,
    bool ServesSetpoints,
    bool ServesAlarmCounts,
    bool ServesNamedPoints)
{
    public static ModuleProjectAdapterReads From(AdapterReadRule rule)
    {
        ArgumentNullException.ThrowIfNull(rule);
        static string[] Sorted(IEnumerable<string>? values) => [.. (values ?? []).Order(StringComparer.Ordinal)];
        return new(rule.ResourceKind, Sorted(rule.CurrentQuantities),
            [.. (rule.StructuredCurrentReads ?? []).Select(read => new ModuleProjectStructuredRead(read.Quantity, read.RequiredCapability, read.SchemaId))
                .OrderBy(read => read.Quantity, StringComparer.Ordinal).ThenBy(read => read.Capability, StringComparer.Ordinal)
                .ThenBy(read => read.SchemaId, StringComparer.Ordinal)],
            Sorted(rule.HistoryQuantities), Sorted(rule.WellTestQuantities), rule.ServesDailyQuantities, rule.ServesSetpoints,
            rule.ServesAlarmCounts, rule.ServesNamedPoints);
    }

    /// <summary>The read rule these reads describe, so a project is checked offline by the same code the app uses.</summary>
    public AdapterReadRule ToRule(string adapterKey) => new(adapterKey, ResourceKind,
        CurrentQuantities.ToHashSet(StringComparer.Ordinal),
        [.. StructuredCurrentReads.Select(read => new StructuredCurrentRead(read.Quantity, read.Capability, read.SchemaId))],
        ServesDailyQuantities, HistoryQuantities.ToHashSet(StringComparer.Ordinal), WellTestQuantities.ToHashSet(StringComparer.Ordinal),
        ServesSetpoints, ServesAlarmCounts, ServesNamedPoints);
}

/// <summary>
/// adapter.json, the generated adapter stub: the adapter a project is written against and what that adapter can read. A
/// download writes it from the installed descriptor, and modules/authoring/adapters holds one per installed adapter for
/// projects started offline. The app never trusts it: an import checks the project against the adapter installed there.
/// </summary>
public sealed record ModuleProjectAdapterStub(ModuleProjectAdapter Adapter, ModuleProjectAdapterReads Reads)
{
    public static ModuleProjectAdapterStub From(GuidedProviderOption provider)
    {
        ArgumentNullException.ThrowIfNull(provider);
        return new(ModuleProjectAdapter.From(provider), ModuleProjectAdapterReads.From(provider.Rule));
    }
}

/// <summary>An input the adapter cannot serve, with the reason code the app gives the same input in a live test.</summary>
public sealed record ModuleProjectUnservedInput(string InputId, string Quantity, string Reason)
{
    /// <summary>The reason in words, for the CLI and import messages.</summary>
    public string Explanation => Reason switch
    {
        GuidedInputSupport.AccessUnsupported => "only Current and History inputs are read from an adapter",
        GuidedInputSupport.AdapterMismatch => "the manifest names a different adapter",
        GuidedInputSupport.CapabilityUnsupported => "the adapter does not serve this kind of read",
        GuidedInputSupport.ValueTypeUnsupported => "the adapter serves this reading as a number, so declare it as one",
        GuidedInputSupport.QuantityUnregistered => "the adapter does not serve this reading, or not in this way",
        _ => "the adapter cannot serve this input"
    };
}
