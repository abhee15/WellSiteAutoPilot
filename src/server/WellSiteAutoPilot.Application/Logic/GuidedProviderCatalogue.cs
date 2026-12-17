using WellSiteAutoPilot.Application.Connections;
using WellSiteAutoPilot.Failures;
using WellSiteAutoPilot.Integration.Contracts.Providers;

namespace WellSiteAutoPilot.Application.Logic;

/// <summary>
/// A provider an author can write a module for: an installed adapter that declares current reads in its descriptor.
/// <paramref name="DescriptionVersion"/> is the installed descriptor's <see cref="AdapterDescriptor.DescriptionVersion"/>.
/// </summary>
public sealed record GuidedProviderOption(string AdapterKey, string DisplayName, IReadOnlyList<AdapterExternalSource> ExternalSources,
    AdapterReadRule Rule, int DescriptionVersion)
{
    public bool CurrentValuesOnly => Rule.CurrentValuesOnly;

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
            .Select(adapter => AdapterReadRule.FromDescriptor(adapter) is { } rule
                ? new GuidedProviderOption(adapter.Key, adapter.DisplayName, adapter.ExternalSources ?? [], rule,
                    adapter.DescriptionVersion) : null)
            .OfType<GuidedProviderOption>().OrderBy(option => option.DisplayName, StringComparer.OrdinalIgnoreCase).ToArray();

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
