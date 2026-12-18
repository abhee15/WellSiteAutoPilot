using System.Text;
using WellSiteAutoPilot.Domain.Logic;
using WellSiteAutoPilot.Failures;

namespace WellSiteAutoPilot.Application.Logic;

/// <summary>One source file of a code draft, by its path inside the project's code folder (forward slashes, no leading slash).</summary>
public sealed record GuidedModuleCodeFile(string Path, string Text);

/// <summary>
/// The source of a code module draft: what a code project carried under code/, as text. A draft holds rules or code, never
/// both. The app builds the package a reviewer approves from these files (<see cref="GuidedModuleCodeBuilder"/>), so a code
/// draft keeps source only: the module SDK a .NET project carries is left out, because the app always builds and runs
/// against its own copy.
/// </summary>
public sealed record GuidedModuleCode(IReadOnlyList<GuidedModuleCodeFile> Files)
{
    public const int MaximumFiles = 200;
    public const int MaximumBytes = 1024 * 1024;

    /// <summary>The project file of a .NET code draft. The builder reads it; there is exactly one.</summary>
    public const string ProjectFileExtension = ".csproj";

    /// <summary>
    /// Folders a build or an editor leaves beside the source (bin, obj, caches, editor settings). A project folder zipped as it
    /// stands carries them, so they are listed as not read rather than refused, and never kept.
    /// </summary>
    private static readonly HashSet<string> GeneratedFolders = new(StringComparer.OrdinalIgnoreCase)
        { "bin", "obj", "__pycache__", ".vs", ".vscode", ".idea", ".pytest_cache", ".mypy_cache" };

    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    /// <summary>Whether a path under the code folder is one a build or an editor wrote, which a draft never keeps.</summary>
    public static bool IsGenerated(string path) =>
        path.Split('/').SkipLast(1).Any(GeneratedFolders.Contains) || path.EndsWith(".pyc", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The source of a code project: each file under code/ as text, by its path inside the folder, in path order.
    /// The module SDK (any file named <paramref name="sdkFileName"/>) is left out, and <paramref name="dropped"/> names what
    /// a build or an editor left behind, which is not kept either. Any other file that is not UTF-8 text is refused.
    /// </summary>
    public static GuidedModuleCode FromProject(IEnumerable<(string Path, ReadOnlyMemory<byte> Content)> files, string codeFolder,
        string sdkFileName, out IReadOnlyList<string> dropped)
    {
        ArgumentNullException.ThrowIfNull(files);
        var kept = new List<GuidedModuleCodeFile>();
        var skipped = new List<string>();
        foreach (var (path, content) in files.OrderBy(item => item.Path, StringComparer.Ordinal))
        {
            if (!path.StartsWith(codeFolder, StringComparison.Ordinal))
                throw new ArgumentException("Code files must be under " + codeFolder + ".", nameof(files));
            var relative = path[codeFolder.Length..];
            // The app builds and runs against its own copy of the SDK and puts it back on download, so it is not listed.
            if (string.Equals(relative.Split('/')[^1], sdkFileName, StringComparison.OrdinalIgnoreCase)) continue;
            if (IsGenerated(relative))
            {
                skipped.Add(path);
                continue;
            }
            kept.Add(new GuidedModuleCodeFile(relative, TextOf(path, content)));
        }
        dropped = skipped;
        return new GuidedModuleCode(kept);
    }

    /// <summary>The files as a project carries them, as UTF-8 without a byte order mark.</summary>
    public IEnumerable<(string Path, byte[] Content)> ToProject(string codeFolder) =>
        Files.Select(file => (codeFolder + file.Path, StrictUtf8.GetBytes(file.Text)));

    /// <summary>
    /// Checks a code draft's content: code and nothing a rules draft holds, an executable manifest that names the code's entry
    /// point, and a bounded set of source files with safe, distinct paths. A .NET draft has exactly one project file; a
    /// Python draft has the module its entry point names. Whether the code builds is the builder's check.
    /// </summary>
    public static async Task ValidateAsync(GuidedModuleDraftContent content, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(content);
        if (content.Code is not { } code) return;
        if (content.RulesJson is not null || content.ScenariosJson is not null)
            throw Invalid("A draft holds rules or code, not both.");
        if (content.SourceHints is { Count: > 0 })
            throw Invalid("External input sources apply to rules drafts only.");
        var manifest = content.Manifest;
        if (string.Equals(manifest.EntryPoint, GuidedContractDraft.UnsetEntryPoint, StringComparison.Ordinal))
            throw Invalid("A code draft's manifest must name the entry point of its code.");
        LogicModuleManifestValidator.Validate(manifest);
        await LogicModuleManifestValidator.ValidateSchemasAsync(manifest, cancellationToken);

        if (code.Files is not { Count: > 0 } files) throw Invalid("A code draft needs its source files.");
        if (files.Count > MaximumFiles) throw Invalid($"A code draft can hold at most {MaximumFiles} source files.");
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        long bytes = 0;
        foreach (var file in files)
        {
            if (file?.Path is not { } path || file.Text is null || !LogicModulePackageReader.IsSafeName(path) || path.EndsWith('/') ||
                IsGenerated(path))
                throw Invalid("A code draft has a source file whose path is not a safe relative path.");
            if (!names.Add(path)) throw Invalid("A code draft has two files named " + path + " (names are compared without letter case).");
            if (file.Text.Contains('\0')) throw Invalid(path + " is not text. A code draft keeps source files only.");
            bytes += Encoding.UTF8.GetByteCount(file.Text);
            if (bytes > MaximumBytes) throw Invalid("A code draft's source can be at most 1 MiB.");
        }

        switch (manifest.Runtime)
        {
            case LogicRuntimeKind.DotNet:
                var projects = files.Count(file => file.Path.EndsWith(ProjectFileExtension, StringComparison.OrdinalIgnoreCase));
                if (projects != 1)
                    throw Invalid($"A .NET code draft has exactly one {ProjectFileExtension} file; this one has {projects}.");
                break;
            case LogicRuntimeKind.Python:
                var module = PythonModulePath(manifest.EntryPoint);
                if (module is null || !files.Any(file => string.Equals(file.Path, module + ".py", StringComparison.Ordinal) ||
                                                         string.Equals(file.Path, module + "/__init__.py", StringComparison.Ordinal)))
                    throw Invalid("A Python code draft's entry point must name a module and function, such as well_check:execute, " +
                                  "whose module file is in the code folder.");
                break;
            default:
                throw Invalid("A code draft is .NET or Python.");
        }
    }

    /// <summary>The module path a Python entry point names ("package.module:function" gives "package/module"), or null.</summary>
    public static string? PythonModulePath(string entryPoint)
    {
        var parts = entryPoint.Split(':');
        if (parts.Length != 2 || !IsPythonName(parts[1])) return null;
        var modules = parts[0].Split('.');
        return modules.All(IsPythonName) ? string.Join('/', modules) : null;
    }

    private static bool IsPythonName(string name) =>
        name.Length > 0 && (char.IsAsciiLetter(name[0]) || name[0] == '_') && name.All(c => char.IsAsciiLetterOrDigit(c) || c == '_');

    private static string TextOf(string path, ReadOnlyMemory<byte> content)
    {
        var span = content.Span;
        if (span.StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF])) span = span[3..];
        string text;
        try
        {
            text = StrictUtf8.GetString(span);
        }
        catch (DecoderFallbackException)
        {
            throw Invalid(path + " is not UTF-8 text. A code draft keeps source files only.");
        }
        return text.Contains('\0') ? throw Invalid(path + " is not text. A code draft keeps source files only.") : text;
    }

    private static WellSiteAutoPilotException Invalid(string detail) =>
        new("GUIDED_CODE_INVALID", FailureKind.Validation, detail);
}
