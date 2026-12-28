using System.Text.Json.Serialization;
using WellSiteAutoPilot.Integration.Contracts.Providers;

namespace WellSiteAutoPilot.Application.Logic.Projects;

/// <summary>A structured current read: a quantity the adapter serves as one value of a published schema.</summary>
public sealed record ModuleProjectStructuredRead(string Quantity, string Capability, string SchemaId);

/// <summary>A family of readings served by name: any quantity whose whole name matches the pattern, read with the capability.</summary>
public sealed record ModuleProjectQuantityName(string Capability, string Pattern);

/// <summary>The classes of the asset type a reading exists for, by the reading's capability and quantity.</summary>
public sealed record ModuleProjectApplicability(string Capability, string Quantity, IReadOnlyList<string> Classes);

/// <summary>
/// What an adapter lets a module read from one of its asset types, exactly as <see cref="AdapterReadRule.FromDescriptor"/> derives
/// it from the adapter's descriptor. Lists are sorted so the same descriptor always gives the same file. It is generated, never
/// written by hand. <paramref name="AttributeQuantities"/> are the asset attributes it serves as text; a stub written before
/// attributes existed has none, which means its adapter served none.
/// </summary>
public sealed record ModuleProjectAdapterReads(
    IReadOnlyList<string> CurrentQuantities,
    IReadOnlyList<ModuleProjectStructuredRead> StructuredCurrentReads,
    IReadOnlyList<string> HistoryQuantities,
    IReadOnlyList<string> WellTestQuantities,
    IReadOnlyList<string> DailyQuantities,
    IReadOnlyList<string> AlarmQuantities,
    IReadOnlyList<ModuleProjectQuantityName> QuantityNames,
    bool ServesDailyQuantities,
    bool ServesSetpoints,
    bool ServesAlarmCounts,
    IReadOnlyList<ModuleProjectApplicability> Applicability,
    IReadOnlyList<string>? AttributeQuantities = null)
{
    public static ModuleProjectAdapterReads From(AdapterReadRule rule)
    {
        ArgumentNullException.ThrowIfNull(rule);
        static string[] Sorted(IEnumerable<string>? values) => [.. (values ?? []).Order(StringComparer.Ordinal)];
        return new(Sorted(rule.CurrentQuantities),
            [.. (rule.StructuredCurrentReads ?? []).Select(read => new ModuleProjectStructuredRead(read.Quantity, read.RequiredCapability, read.SchemaId))
                .OrderBy(read => read.Quantity, StringComparer.Ordinal).ThenBy(read => read.Capability, StringComparer.Ordinal)
                .ThenBy(read => read.SchemaId, StringComparer.Ordinal)],
            Sorted(rule.HistoryQuantities), Sorted(rule.WellTestQuantities), Sorted(rule.DailyQuantities), Sorted(rule.AlarmQuantities),
            [.. (rule.QuantityNames ?? []).Select(name => new ModuleProjectQuantityName(name.CapabilityId, name.Pattern))
                .OrderBy(name => name.Capability, StringComparer.Ordinal).ThenBy(name => name.Pattern, StringComparer.Ordinal)],
            rule.ServesDailyQuantities, rule.ServesSetpoints, rule.ServesAlarmCounts,
            [.. (rule.Applicability ?? []).Select(item => new ModuleProjectApplicability(item.CapabilityId, item.Quantity, Sorted(item.Classes)))
                .OrderBy(item => item.Quantity, StringComparer.Ordinal).ThenBy(item => item.Capability, StringComparer.Ordinal)],
            Sorted(rule.AttributeQuantities));
    }
}

/// <summary>
/// One asset type of the adapter, as the stub describes it: the resource kind its imported objects have, the words for them,
/// how the provider classifies them (null when it does not; always written, so the file says so) and what can be read from them.
/// </summary>
public sealed record ModuleProjectAssetType(
    string ResourceKind,
    AdapterAssetNoun Noun,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] AdapterAssetClassification? Classification,
    ModuleProjectAdapterReads Reads)
{
    public static ModuleProjectAssetType From(AdapterAssetReads assetType)
    {
        ArgumentNullException.ThrowIfNull(assetType);
        return new(assetType.AssetType.ResourceKind, assetType.AssetType.Noun, assetType.AssetType.Classification,
            ModuleProjectAdapterReads.From(assetType.Rule));
    }

    /// <summary>The read rule this asset type describes, so a project is checked offline by the same code the app uses.</summary>
    public AdapterReadRule ToRule(string adapterKey) => new(adapterKey, ResourceKind,
        Reads.CurrentQuantities.ToHashSet(StringComparer.Ordinal),
        [.. Reads.StructuredCurrentReads.Select(read => new StructuredCurrentRead(read.Quantity, read.Capability, read.SchemaId))],
        Reads.ServesDailyQuantities, Reads.HistoryQuantities.ToHashSet(StringComparer.Ordinal), Reads.WellTestQuantities.ToHashSet(StringComparer.Ordinal),
        Reads.ServesSetpoints, Reads.ServesAlarmCounts, Classification,
        Classification is null ? null : [.. Reads.Applicability.Select(item =>
            new AdapterReadApplicability(item.Capability, item.Quantity, item.Classes.ToHashSet(StringComparer.Ordinal)))],
        [.. Reads.QuantityNames.Select(name => new AdapterQuantityName(name.Capability, name.Pattern))],
        Reads.DailyQuantities.ToHashSet(StringComparer.Ordinal), Reads.AlarmQuantities.ToHashSet(StringComparer.Ordinal),
        (Reads.AttributeQuantities ?? []).ToHashSet(StringComparer.Ordinal));
}

/// <summary>
/// adapter.json, the generated adapter stub: the adapter a project is written against and, for each of its asset types, what
/// can be read from it. A download writes it from the installed descriptor, and modules/authoring/adapters holds one per
/// installed adapter for projects started offline. The app never trusts it: an import checks the project against the adapter
/// installed there.
/// </summary>
public sealed record ModuleProjectAdapterStub(ModuleProjectAdapter Adapter, IReadOnlyList<ModuleProjectAssetType> AssetTypes)
{
    public static ModuleProjectAdapterStub From(GuidedProviderOption provider)
    {
        ArgumentNullException.ThrowIfNull(provider);
        return new(ModuleProjectAdapter.From(provider), [.. provider.AssetTypes.Select(ModuleProjectAssetType.From)]);
    }

    /// <summary>The read rule of each asset type, in the stub's order.</summary>
    public IReadOnlyList<AdapterReadRule> Rules() => [.. AssetTypes.Select(type => type.ToRule(Adapter.Key))];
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
        GuidedInputSupport.AttributeValuesRequired => "an asset attribute is text, so list the values the module handles",
        _ => "the adapter cannot serve this input"
    };
}
