using System.IO.Compression;
using WellSiteAutoPilot.Failures;

namespace WellSiteAutoPilot.Application.Logic.Projects;

/// <summary>
/// A module project as one .zip file, for download and import. The archive is only the carrier: what a project holds and
/// how it is checked is <see cref="ModuleProjectFormat"/>'s. Writing is deterministic (entries in the order given, one fixed
/// timestamp), so downloading the same draft twice gives the same bytes and a round trip can be compared byte for byte.
/// </summary>
public static class ModuleProjectArchive
{
    /// <summary>The largest archive an import accepts, the same as a module package upload.</summary>
    public const long MaximumArchiveBytes = 16L * 1024L * 1024L;

    /// <summary>The most an archive may expand to; a project's files are small, so this only stops a compression bomb.</summary>
    public const long MaximumExpandedBytes = 64L * 1024L * 1024L;

    // Zip stores local times from 1980 on; a fixed one keeps downloads byte-identical.
    private static readonly DateTimeOffset EntryTime = new(2000, 1, 1, 0, 0, 0, TimeSpan.Zero);

    // macOS's Archive Utility adds resource forks under this folder; they are never part of a project.
    private const string MacResourceFolder = "__MACOSX/";

    public static byte[] Write(IReadOnlyList<ModuleProjectEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        using var buffer = new MemoryStream();
        using (var archive = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var entry in entries)
            {
                var item = archive.CreateEntry(entry.Path, CompressionLevel.Optimal);
                item.LastWriteTime = EntryTime;
                using var stream = item.Open();
                stream.Write(entry.Content.Span);
            }
        }
        return buffer.ToArray();
    }

    /// <summary>
    /// Reads an uploaded archive into project files. A project zipped together with its folder (every file under one top
    /// folder and no wsa-project.json beside it) is read from inside that folder, since that is how most tools zip a folder.
    /// Paths use forward slashes; safety and duplicate checks on the paths are <see cref="ModuleProjectFormat.ReadAsync"/>'s.
    /// </summary>
    public static async Task<IReadOnlyList<ModuleProjectEntry>> ReadAsync(Stream source, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        using var snapshot = new MemoryStream();
        var buffer = new byte[81920];
        int read;
        while ((read = await source.ReadAsync(buffer, cancellationToken)) != 0)
        {
            if (snapshot.Length + read > MaximumArchiveBytes) throw TooLarge();
            await snapshot.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
        }
        if (snapshot.Length == 0) throw Invalid("The file is empty. Choose the .zip file of a module project.");
        snapshot.Position = 0;

        var files = new List<ModuleProjectEntry>();
        try
        {
            using var archive = new ZipArchive(snapshot, ZipArchiveMode.Read);
            if (archive.Entries.Count > ModuleProjectFormat.MaximumEntries) throw Invalid("A project can hold at most 10,000 files.");
            long expanded = 0;
            foreach (var entry in archive.Entries)
            {
                var path = entry.FullName.Replace('\\', '/');
                if (path.EndsWith('/') || path.StartsWith(MacResourceFolder, StringComparison.Ordinal)) continue;
                using var stream = entry.Open();
                using var content = new MemoryStream();
                // The declared length can lie, so the expanded size is counted from what is actually read.
                while ((read = await stream.ReadAsync(buffer, cancellationToken)) != 0)
                {
                    expanded += read;
                    if (expanded > MaximumExpandedBytes) throw Invalid("The project expands to more than 64 MiB.");
                    await content.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
                }
                files.Add(new ModuleProjectEntry(path, content.ToArray()));
            }
        }
        catch (InvalidDataException ex)
        {
            throw Invalid("The file is not a readable .zip archive.", ex);
        }
        catch (NotSupportedException ex)
        {
            // An encrypted entry, or one compressed with a method .NET cannot expand.
            throw Invalid("The archive uses encryption or a compression method that cannot be read. Zip the project again " +
                "without a password, using the standard method.", ex);
        }

        return WithoutCommonFolder(files);
    }

    private static List<ModuleProjectEntry> WithoutCommonFolder(List<ModuleProjectEntry> files)
    {
        if (files.Count == 0 || files.Any(file => file.Path == ModuleProjectFormat.ProjectFileName)) return files;
        var slash = files[0].Path.IndexOf('/', StringComparison.Ordinal);
        if (slash <= 0) return files;
        var folder = files[0].Path[..(slash + 1)];
        return files.All(file => file.Path.StartsWith(folder, StringComparison.Ordinal) && file.Path.Length > folder.Length)
            ? files.Select(file => file with { Path = file.Path[folder.Length..] }).ToList()
            : files;
    }

    /// <summary>The refusal for an archive over <see cref="MaximumArchiveBytes"/>, also used before a body is read.</summary>
    public static WellSiteAutoPilotException TooLarge() =>
        new("MODULE_PROJECT_TOO_LARGE", FailureKind.Validation, "A module project archive must not exceed 16 MiB.");

    private static WellSiteAutoPilotException Invalid(string detail, Exception? inner = null) =>
        new("MODULE_PROJECT_INVALID", FailureKind.Validation, detail, innerException: inner);
}
