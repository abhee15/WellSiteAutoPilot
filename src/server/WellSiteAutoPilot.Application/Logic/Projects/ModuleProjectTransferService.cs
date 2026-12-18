using WellSiteAutoPilot.Application.Security;
using WellSiteAutoPilot.Failures;

namespace WellSiteAutoPilot.Application.Logic.Projects;

/// <summary>A draft as a module project archive, with the file name the browser saves it under.</summary>
public sealed record ModuleProjectDownload(string FileName, byte[] Content);

/// <summary>
/// What a draft downloads as: its rules, which import back as a draft, or a .NET or Python code project written from those
/// rules, which does what the rules do (ADR-013).
/// </summary>
public enum ModuleProjectDownloadFormat
{
    Rules,
    DotNet,
    Python
}

/// <summary>The names a download format goes by in a request.</summary>
public static class ModuleProjectDownloadFormats
{
    public const string Rules = "rules";
    public const string DotNet = "dotnet";
    public const string Python = "python";

    /// <summary>The format a request names; none means the rules. Any other name is refused rather than guessed at.</summary>
    public static ModuleProjectDownloadFormat Parse(string? name) => name switch
    {
        null or "" or Rules => ModuleProjectDownloadFormat.Rules,
        DotNet => ModuleProjectDownloadFormat.DotNet,
        Python => ModuleProjectDownloadFormat.Python,
        _ => throw new WellSiteAutoPilotException("MODULE_PROJECT_FORMAT_UNKNOWN", FailureKind.Validation,
            $"A project downloads as '{Rules}', '{DotNet}' or '{Python}'.")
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
/// adapter, with that adapter's generated stub: as a rules project, or as a .NET or Python code project written from the rules, which
/// needs rules that pass every check a submitted draft passes; a code draft downloads as its own code project. An import
/// always makes a new draft owned by the importer and never touches an existing one: a rules draft from a rules project, a
/// code draft from a code project. The project names its adapter; an import is checked against the adapter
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
        if (draft.Content.Code is { } code)
        {
            // A code draft downloads as the project it was imported from; there is nothing to write it as.
            if (format != ModuleProjectDownloadFormat.Rules) draft.RequireRules();
            var codeManifest = draft.Content.Manifest;
            return new(FileNameOf($"{codeManifest.ModuleId}-{codeManifest.Version}"),
                ModuleProjectArchive.Write(ModuleProjectFormat.Write(ModuleProjectDotNet.FromCodeDraft(draft.Content, code, provider))));
        }
        var project = format switch
        {
            ModuleProjectDownloadFormat.Rules => ModuleProject.FromDraft(draft.Content, provider),
            ModuleProjectDownloadFormat.DotNet => await ModuleProjectDotNet.FromDraftAsync(draft.Content, provider, cancellationToken),
            ModuleProjectDownloadFormat.Python => await ModuleProjectPython.FromDraftAsync(draft.Content, provider, cancellationToken),
            _ => throw new ArgumentOutOfRangeException(nameof(format), format, "Unknown download format.")
        };
        var manifest = draft.Content.Manifest;
        var suffix = format switch
        {
            ModuleProjectDownloadFormat.DotNet => "-" + ModuleProjectDownloadFormats.DotNet,
            ModuleProjectDownloadFormat.Python => "-" + ModuleProjectDownloadFormats.Python,
            _ => string.Empty
        };
        return new(FileNameOf($"{manifest.ModuleId}-{manifest.Version}{suffix}"), ModuleProjectArchive.Write(ModuleProjectFormat.Write(project)));
    }

    public async Task<ModuleProjectImport> ImportAsync(Stream source, AccessSubject subject, SecurityActorContext actor,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        var (_, content, ignored, unserved) = await ReadProjectAsync(source, cancellationToken);
        var draft = await drafts.CreateAsync(content, subject, actor, cancellationToken);
        return new(draft, ignored, unserved);
    }

    /// <summary>
    /// Updates one of the author's code drafts from a newer copy of its project, as its next revision: how a change to code
    /// written offline, such as one a reviewer asked for, comes back to the same draft. Only a code project updates a code
    /// draft, and it must be the same module; see <see cref="GuidedModuleDraft.ReplaceCode"/>.
    /// </summary>
    public async Task<ModuleProjectImport> UpdateCodeAsync(Guid draftId, int expectedRevision, Stream source, AccessSubject subject,
        SecurityActorContext actor, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        var (project, content, ignored, unserved) = await ReadProjectAsync(source, cancellationToken);
        if (project.Definition != ModuleProjectDefinitionKind.Code)
            throw new WellSiteAutoPilotException("MODULE_PROJECT_NOT_CODE", FailureKind.Validation,
                "This is a rules project. Import it as a new draft, or choose the code project for this module.");
        var draft = await drafts.ReplaceCodeAsync(draftId, expectedRevision, content, subject, actor, cancellationToken);
        return new(draft, ignored, unserved);
    }

    private async Task<(ModuleProject Project, GuidedModuleDraftContent Content, IReadOnlyList<string> Ignored,
        IReadOnlyList<ModuleProjectUnservedInput> Unserved)> ReadProjectAsync(Stream source, CancellationToken cancellationToken)
    {
        // The stub is never trusted on import, so it is not read: a project downloaded by an older version of the app imports.
        var project = await ModuleProjectFormat.ReadAsync(await ModuleProjectArchive.ReadAsync(source, cancellationToken),
            readAdapterStub: false, cancellationToken);
        var provider = ModuleProjectFormat.RequireInstalled(project.Adapter, await providers.ListAsync(cancellationToken));
        var unserved = ModuleProjectFormat.UnservedInputs(project, provider.Rules);
        var content = project.Content;
        IReadOnlyList<string> ignored = project.Ignored;
        if (project.Definition == ModuleProjectDefinitionKind.Code)
        {
            // A code project becomes a code draft, which the draft service builds before saving it.
            var code = GuidedModuleCode.FromProject(project.CodeFiles.Select(file => (file.Path, file.Content)),
                ModuleProjectFormat.CodeFolder, Rules.RulesCSharpModule.SdkAssemblyName + ".dll", out var dropped);
            content = content with { Code = code };
            ignored = ignored.Concat(dropped).Order(StringComparer.Ordinal).ToArray();
        }
        return (project, content, ignored, unserved);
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
