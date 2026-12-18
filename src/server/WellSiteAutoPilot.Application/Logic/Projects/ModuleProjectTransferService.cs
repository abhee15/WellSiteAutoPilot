using WellSiteAutoPilot.Application.Security;
using WellSiteAutoPilot.Failures;

namespace WellSiteAutoPilot.Application.Logic.Projects;

/// <summary>A draft as a module project archive, with the file name the browser saves it under.</summary>
public sealed record ModuleProjectDownload(string FileName, byte[] Content);

/// <summary>
/// What a draft downloads as: its rules, which import back as a draft, or a .NET code project written from those rules,
/// which builds into a module package and does what the rules do (ADR-013).
/// </summary>
public enum ModuleProjectDownloadFormat
{
    Rules,
    DotNet
}

/// <summary>The names a download format goes by in a request.</summary>
public static class ModuleProjectDownloadFormats
{
    public const string Rules = "rules";
    public const string DotNet = "dotnet";

    /// <summary>The format a request names; none means the rules. Any other name is refused rather than guessed at.</summary>
    public static ModuleProjectDownloadFormat Parse(string? name) => name switch
    {
        null or "" or Rules => ModuleProjectDownloadFormat.Rules,
        DotNet => ModuleProjectDownloadFormat.DotNet,
        _ => throw new WellSiteAutoPilotException("MODULE_PROJECT_FORMAT_UNKNOWN", FailureKind.Validation,
            $"A project downloads as '{Rules}' or '{DotNet}'.")
    };
}

/// <summary>
/// The draft an import made. <paramref name="Ignored"/> lists the files the project carried but nothing reads (a README,
/// editor files), and <paramref name="UnservedInputs"/> the inputs the installed adapter cannot read, so the author sees
/// both on arrival. Neither stops an import: a draft in the app can hold the same, and only a live test or a
/// configuration needs every input served.
/// </summary>
public sealed record ModuleProjectImport(GuidedModuleDraft Draft, IReadOnlyList<string> Ignored,
    IReadOnlyList<ModuleProjectUnservedInput> UnservedInputs);

/// <summary>
/// Download and import of module projects (ADR-013). A download is one of the author's own drafts written for its pinned
/// adapter, with that adapter's generated stub: as a rules project, or as a .NET code project written from the rules, which
/// needs rules that pass every check a submitted draft passes. An import always makes a new draft owned by the
/// importer and never touches an existing one. The project names its adapter; an import is checked against the adapter
/// installed here, never against the stub it carries, and saves through the draft service, so it passes every check a
/// draft saved in the app passes.
/// </summary>
public sealed class ModuleProjectTransferService(GuidedModuleDraftService drafts, GuidedProviderCatalogue providers)
{
    public async Task<ModuleProjectDownload> DownloadAsync(Guid id, AccessSubject subject,
        ModuleProjectDownloadFormat format = ModuleProjectDownloadFormat.Rules, CancellationToken cancellationToken = default)
    {
        // The draft service only returns the caller's own drafts, so a download is as private as the draft.
        var draft = await drafts.GetAsync(id, subject, cancellationToken);
        var provider = await providers.RequireAsync(draft.Content, cancellationToken);
        var project = format switch
        {
            ModuleProjectDownloadFormat.Rules => ModuleProject.FromDraft(draft.Content, provider),
            ModuleProjectDownloadFormat.DotNet => await ModuleProjectDotNet.FromDraftAsync(draft.Content, provider, cancellationToken),
            _ => throw new ArgumentOutOfRangeException(nameof(format), format, "Unknown download format.")
        };
        var manifest = draft.Content.Manifest;
        var name = format == ModuleProjectDownloadFormat.DotNet ? $"{manifest.ModuleId}-{manifest.Version}-dotnet" : null;
        return new(FileNameOf(name ?? $"{manifest.ModuleId}-{manifest.Version}"), ModuleProjectArchive.Write(ModuleProjectFormat.Write(project)));
    }

    public async Task<ModuleProjectImport> ImportAsync(Stream source, AccessSubject subject, SecurityActorContext actor,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        // The stub is never trusted on import, so it is not read: a project downloaded by an older version of the app imports.
        var project = await ModuleProjectFormat.ReadAsync(await ModuleProjectArchive.ReadAsync(source, cancellationToken),
            readAdapterStub: false, cancellationToken);
        if (project.Definition == ModuleProjectDefinitionKind.Code)
            throw new WellSiteAutoPilotException("MODULE_PROJECT_CODE_NOT_IMPORTABLE", FailureKind.Validation,
                "This is a code project. Drafts hold rules projects; pack a code project with the module SDK and upload the " +
                "package under Logic modules.");
        var provider = ModuleProjectFormat.RequireInstalled(project.Adapter, await providers.ListAsync(cancellationToken));
        var unserved = ModuleProjectFormat.UnservedInputs(project, provider.Rules);
        var draft = await drafts.CreateAsync(project.Content, subject, actor, cancellationToken);
        return new(draft, project.Ignored, unserved);
    }

    /// <summary>
    /// "module-id-1.2.3.zip". Module ids and versions are already limited to safe characters; anything else is replaced so
    /// the name is safe on every file system whatever the manifest holds.
    /// </summary>
    public static string FileNameOf(string moduleId, string version) => FileNameOf($"{moduleId}-{version}");

    private static string FileNameOf(string name)
    {
        var safe = new string(name.Select(character => char.IsAsciiLetterOrDigit(character) || character is '.' or '-' or '_'
            ? character : '_').ToArray()).Trim('.', '-', '_');
        return (safe.Length == 0 ? "module" : safe) + ".zip";
    }
}
