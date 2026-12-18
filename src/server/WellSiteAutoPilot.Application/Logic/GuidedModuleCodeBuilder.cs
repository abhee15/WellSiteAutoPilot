using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using WellSiteAutoPilot.Domain.Logic;
using WellSiteAutoPilot.Failures;

namespace WellSiteAutoPilot.Application.Logic;

/// <summary>An assembly the compiler made from a .NET code draft, under the file name its project gives it.</summary>
public sealed record CompiledModuleAssembly(string FileName, ReadOnlyMemory<byte> Bytes);

/// <summary>
/// Compiles a .NET code draft's source into one assembly, or refuses with <c>MODULE_CODE_BUILD_FAILED</c> and the compiler's
/// first errors by file and line. It must never run the draft's code or anything the project names (MSBuild targets,
/// analyzers, source generators, packages), because nobody has reviewed the code yet, and it must give the same bytes for
/// the same source every time. <c>WellSiteAutoPilot.ModuleBuild</c> implements it with the C# compiler.
/// </summary>
public interface IModuleCodeCompiler
{
    Task<CompiledModuleAssembly> CompileAsync(IReadOnlyList<GuidedModuleCodeFile> files, CancellationToken cancellationToken = default);
}

/// <summary>
/// Builds the package a code draft is reviewed, approved and run as, from the draft's own source: a .NET package holds the
/// compiled assembly and, under <see cref="SourceFolder"/>, the source it was compiled from; a Python package is its source.
/// The reviewer therefore reads the code that runs, and the approved bytes keep the source they were built from. The same
/// revision always builds the same bytes.
/// </summary>
public sealed class GuidedModuleCodeBuilder(IModuleCodeCompiler compiler)
{
    /// <summary>Where a .NET package keeps the source its assembly was compiled from.</summary>
    public const string SourceFolder = "payload/source/";

    private const string PayloadFolder = "payload/";
    private static readonly DateTimeOffset ZipEpoch = new(1980, 1, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() }
    };

    public async Task<GuidedModuleArtifact> BuildAsync(GuidedModuleDraftContent content, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(content);
        await GuidedModuleCode.ValidateAsync(content, cancellationToken);
        if (content.Code is not { } code)
            throw new WellSiteAutoPilotException("GUIDED_CODE_MISSING", FailureKind.Validation, "This draft has no code to build.");

        var payload = new List<(string Path, ReadOnlyMemory<byte> Bytes)>();
        if (content.Manifest.Runtime == LogicRuntimeKind.DotNet)
        {
            var assembly = await compiler.CompileAsync(code.Files, cancellationToken);
            payload.Add((PayloadFolder + assembly.FileName, assembly.Bytes));
            payload.AddRange(code.Files.Select(file => (SourceFolder + file.Path, (ReadOnlyMemory<byte>)Utf8.GetBytes(file.Text))));
        }
        else
        {
            payload.AddRange(code.Files.Select(file => (PayloadFolder + file.Path, (ReadOnlyMemory<byte>)Utf8.GetBytes(file.Text))));
        }

        using var buffer = new MemoryStream();
        using (var archive = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            var manifestEntry = archive.CreateEntry("manifest.json", CompressionLevel.Optimal);
            manifestEntry.LastWriteTime = ZipEpoch;
            await using (var destination = manifestEntry.Open())
                await JsonSerializer.SerializeAsync(destination, content.Manifest, Options, cancellationToken);
            foreach (var (path, bytes) in payload.OrderBy(item => item.Path, StringComparer.Ordinal))
            {
                var entry = archive.CreateEntry(path, CompressionLevel.Optimal);
                entry.LastWriteTime = ZipEpoch;
                await using var destination = entry.Open();
                await destination.WriteAsync(bytes, cancellationToken);
            }
        }

        buffer.Position = 0;
        var inspected = await LogicModulePackageReader.ReadAsync(buffer, cancellationToken);
        return new GuidedModuleArtifact(buffer.ToArray(), inspected);
    }

    /// <summary>
    /// The source a code package built here carries, as a reviewer reads it: a .NET package's files under
    /// <see cref="SourceFolder"/>, or a Python package's payload. Null for a package this builder did not make.
    /// </summary>
    public static IReadOnlyList<GuidedModuleCodeFile>? SourceOf(InspectedLogicModulePackage package, ReadOnlyMemory<byte> bytes)
    {
        ArgumentNullException.ThrowIfNull(package);
        if (package.RulesModule is not null || package.DeclarativeModule is not null) return null;
        var folder = package.Manifest.Runtime == LogicRuntimeKind.DotNet ? SourceFolder : PayloadFolder;
        using var archive = new ZipArchive(new MemoryStream(bytes.ToArray(), writable: false), ZipArchiveMode.Read);
        var files = archive.Entries
            .Where(entry => entry.FullName.StartsWith(folder, StringComparison.Ordinal) && !entry.FullName.EndsWith('/'))
            .OrderBy(entry => entry.FullName, StringComparer.Ordinal)
            .Select(entry =>
            {
                using var reader = new StreamReader(entry.Open(), Utf8);
                return new GuidedModuleCodeFile(entry.FullName[folder.Length..], reader.ReadToEnd());
            })
            .ToArray();
        return files.Length == 0 ? null : files;
    }
}
