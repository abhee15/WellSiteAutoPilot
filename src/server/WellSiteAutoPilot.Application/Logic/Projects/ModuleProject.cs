using WellSiteAutoPilot.Integration.Contracts.Providers;

namespace WellSiteAutoPilot.Application.Logic.Projects;

/// <summary>What carries a project's logic: a rules definition the app can open in its editors, or code under code/.</summary>
public enum ModuleProjectDefinitionKind
{
    Rules,
    Code
}

/// <summary>
/// The adapter a project was written against, as its descriptor described it then. The key and description version decide
/// whether an installation can take the project back; the name and external sources let the CLI check the project without one.
/// </summary>
public sealed record ModuleProjectAdapter(
    string Key,
    int DescriptionVersion,
    string DisplayName,
    IReadOnlyList<AdapterExternalSource> ExternalSources)
{
    public static ModuleProjectAdapter From(GuidedProviderOption provider)
    {
        ArgumentNullException.ThrowIfNull(provider);
        return new(provider.AdapterKey, provider.DescriptionVersion, provider.DisplayName, provider.ExternalSources);
    }
}

/// <summary>
/// wsa-project.json exactly as it is read and written: the file that makes a folder a module project. The published
/// schema (modules/authoring/schemas/module-project.v1.schema.json) describes this shape.
/// </summary>
public sealed record ModuleProjectFile(
    int ProjectFormat,
    ModuleProjectAdapter Adapter,
    ModuleProjectDefinitionKind Definition,
    IReadOnlyList<GuidedSourceHint>? SourceHints = null);

/// <summary>One file of a project, by its path inside the project folder (forward slashes, no leading slash).</summary>
public sealed record ModuleProjectEntry(string Path, ReadOnlyMemory<byte> Content);

/// <summary>
/// A module project: a draft's content and the adapter it was written for, plus code files for a code project. Reading a
/// project also lists the files it did not use (a README, editor files, anything unknown), so an offline author sees a
/// misnamed file instead of losing it silently. <paramref name="AdapterAssetTypes"/> comes from the generated adapter stub
/// (adapter.json) when the project has one: the adapter's asset types and what can be read from each. It lets the CLI check
/// inputs offline and is never trusted by an import.
/// </summary>
public sealed record ModuleProject(
    ModuleProjectAdapter Adapter,
    ModuleProjectDefinitionKind Definition,
    GuidedModuleDraftContent Content,
    IReadOnlyList<ModuleProjectEntry> CodeFiles,
    IReadOnlyList<string> Ignored,
    IReadOnlyList<ModuleProjectAssetType>? AdapterAssetTypes = null)
{
    /// <summary>
    /// The project for a saved guided draft: a rules project, written against the draft's pinned provider, with the
    /// provider's generated adapter stub.
    /// </summary>
    public static ModuleProject FromDraft(GuidedModuleDraftContent content, GuidedProviderOption provider)
    {
        ArgumentNullException.ThrowIfNull(content);
        ArgumentNullException.ThrowIfNull(provider);
        return new(ModuleProjectAdapter.From(provider), ModuleProjectDefinitionKind.Rules, content, [], [],
            ModuleProjectAdapterStub.From(provider).AssetTypes);
    }
}
