using WellSiteAutoPilot.Application.Connections;
using WellSiteAutoPilot.Failures;
using WellSiteAutoPilot.Integration.Contracts.Providers;

namespace WellSiteAutoPilot.Application.Logic;

/// <summary>
/// A provider an author can write a module for: an installed adapter that declares current reads in its descriptor.
/// <paramref name="AssetTypes"/> are the adapter's asset types that something can be read from, each with its read rule, in the
/// descriptor's order. A module input may read from any of them; which one is settled per asset when the module is configured.
/// <paramref name="DescriptionVersion"/> is the installed descriptor's <see cref="AdapterDescriptor.DescriptionVersion"/>.
/// </summary>
public sealed record GuidedProviderOption(string AdapterKey, string DisplayName, IReadOnlyList<AdapterExternalSource> ExternalSources,
    IReadOnlyList<AdapterAssetReads> AssetTypes, int DescriptionVersion)
{
    /// <summary>The read rule of each asset type, in the descriptor's order.</summary>
    public IReadOnlyList<AdapterReadRule> Rules => [.. AssetTypes.Select(type => type.Rule)];

    /// <summary>True when no asset type of the adapter serves anything but current values.</summary>
    public bool CurrentValuesOnly => AssetTypes.All(type => type.Rule.CurrentValuesOnly);

    /// <summary>Rewrites the manifest key to the adapter's canonical spelling.</summary>
    public GuidedModuleDraftContent Canonicalize(GuidedModuleDraftContent content)
    {
        ArgumentNullException.ThrowIfNull(content);
        return content with { Manifest = content.Manifest with { RequiredAdapterKey = AdapterKey } };
    }
}

/// <summary>Every guided draft names one primary provider at creation; it is stored in canonical form and never changes.</summary>
public sealed class GuidedProviderCatalogue(IGatewayAdapters adapters)
{
    public async Task<IReadOnlyList<GuidedProviderOption>> ListAsync(CancellationToken cancellationToken = default) =>
        (await adapters.ListAsync(cancellationToken))
            .Where(AdapterReadRule.HasCurrentReads)
            .Select(adapter => new GuidedProviderOption(adapter.Key, adapter.DisplayName, adapter.ExternalSources ?? [],
                AdapterReadRule.ForAssetTypes(adapter), adapter.DescriptionVersion))
            .OrderBy(option => option.DisplayName, StringComparer.OrdinalIgnoreCase).ToArray();

    public async Task<GuidedProviderOption?> FindAsync(string? adapterKey, CancellationToken cancellationToken = default) =>
        (await ListAsync(cancellationToken)).FirstOrDefault(item => string.Equals(item.AdapterKey, adapterKey, StringComparison.OrdinalIgnoreCase));

    /// <summary>Requires the draft to name an installed provider that can be authored against.</summary>
    public async Task<GuidedProviderOption> RequireAsync(GuidedModuleDraftContent content, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(content);
        var key = content.Manifest.RequiredAdapterKey;
        if (string.IsNullOrWhiteSpace(key))
            throw new WellSiteAutoPilotException("GUIDED_DRAFT_PROVIDER_REQUIRED", FailureKind.Validation,
                "Choose the provider this module is written for.");
        return await FindAsync(key, cancellationToken) ??
            throw new WellSiteAutoPilotException("GUIDED_DRAFT_PROVIDER_UNKNOWN", FailureKind.Validation,
                "That provider is not supported for module authoring.");
    }
}
