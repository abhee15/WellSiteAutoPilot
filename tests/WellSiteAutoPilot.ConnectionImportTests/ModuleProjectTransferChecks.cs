using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using WellSiteAutoPilot.Application.Logic;
using WellSiteAutoPilot.Application.Logic.Projects;
using WellSiteAutoPilot.Application.Logic.Rules;
using WellSiteAutoPilot.Application.Security;
using WellSiteAutoPilot.Domain.Logic;
using WellSiteAutoPilot.Failures;
using WellSiteAutoPilot.IntegrationGateway.Adapters;
using WellSiteAutoPilot.Integration.CygNet;
using WellSiteAutoPilot.ModuleSdk;

/// <summary>
/// Download and import of drafts as module projects (ADR-013), through the real provider catalogue: every sample survives a
/// round trip with nothing lost and downloads to the same bytes again, a download is as private as its draft, an import
/// always makes a new draft for the importer, and each refusal names its reason.
/// </summary>
internal static class ModuleProjectTransferChecks
{
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    private static readonly string[] DownloadedFiles =
    [
        ModuleProjectFormat.ProjectFileName, ModuleProjectFormat.AdapterFileName, ModuleProjectFormat.ManifestFileName,
        ModuleProjectFormat.RulesFileName, ModuleProjectFormat.ScenariosFileName
    ];

    private static readonly byte[] ResourceFork = [0, 5, 22, 7];

    public static async Task RunAsync()
    {
        var providers = new GuidedProviderCatalogue(new AdapterCatalogueChecks.Gateway(new AdapterCatalog(new CygNetApiClient()).List()));
        var repository = new OwnedDrafts();
        var drafts = new GuidedModuleDraftService(repository, null!, null!, null!, providers, CodeBuild.Builder);
        var transfers = new ModuleProjectTransferService(drafts, providers);
        var author = new AccessSubject(Guid.NewGuid());
        var other = new AccessSubject(Guid.NewGuid());
        var authorActor = new SecurityActorContext(author.UserId, "transfer-check", null);
        var otherActor = new SecurityActorContext(other.UserId, "transfer-check", null);

        foreach (var sample in GuidedModuleSamples.List())
        {
            var id = sample.Info.Id;
            var original = await drafts.StartSampleAsync(id, author, authorActor);
            var download = await transfers.DownloadAsync(original.Id, author);
            var manifest = original.Content.Manifest;
            Expect(download.FileName == $"{manifest.ModuleId}-{manifest.Version}.zip", id + ": the download is named after the module.");
            Expect(EntryNames(download.Content).SequenceEqual(DownloadedFiles),
                id + ": a download holds the project file, the adapter stub, the manifest, the rules and the scenarios.");
            Expect((await transfers.DownloadAsync(original.Id, author)).Content.AsSpan().SequenceEqual(download.Content),
                id + ": downloading the same draft twice gives the same bytes.");

            // Another author can import the project, and gets a new draft of their own; the original is untouched.
            var imported = await transfers.ImportAsync(new MemoryStream(download.Content), other, otherActor);
            Expect(imported.Draft.Id != original.Id && repository.OwnerOf(imported.Draft.Id) == other.UserId &&
                   imported.Draft.Revision == 1 && repository.OwnerOf(original.Id) == author.UserId,
                id + ": an import makes a new draft owned by the importer and leaves the original alone.");
            Expect(imported.Ignored.Count == 0 && imported.UnservedInputs.Count == 0,
                id + ": a downloaded sample imports with no ignored files and every input served. Ignored: " +
                string.Join(", ", imported.Ignored) + "; unserved: " +
                string.Join(", ", imported.UnservedInputs.Select(input => input.InputId + " (" + input.Reason + ")")));
            ExpectSameContent(original.Content, imported.Draft.Content, id);
            Expect((await transfers.DownloadAsync(imported.Draft.Id, other)).Content.AsSpan().SequenceEqual(download.Content),
                id + ": the imported draft downloads to exactly the project it came from.");

            await RejectAsync(() => transfers.DownloadAsync(original.Id, other), "GUIDED_DRAFT_NOT_FOUND",
                id + ": a draft cannot be downloaded by anyone but its author.");
            await DotNetDownloadAsync(transfers, original, author, other, otherActor);
            await PythonDownloadAsync(transfers, original, author, other, otherActor);
        }

        await DotNetRefusalsAsync(transfers, drafts, author, authorActor);
        await FoldersAndExtrasAsync(transfers, drafts, author, authorActor);
        await UnservedInputsAsync(transfers, drafts, author, authorActor);
        await RefusalsAsync(transfers, drafts, providers, author, authorActor);
        Expect(ModuleProjectTransferService.FileNameOf("lm.well check", "1.0.0/2") == "lm.well_check-1.0.0_2.zip" &&
               ModuleProjectTransferService.FileNameOf("..", "") == "module.zip",
            "A download's file name keeps only characters every file system takes.");
        Console.WriteLine("Module project transfer checks passed.");
    }

    /// <summary>
    /// A draft downloads as a .NET code project written from its rules: named apart from the rules project, the same bytes
    /// each time, as private as the draft, reading back as a code project for the draft's adapter whose manifest names the
    /// written module, and imported back as a code draft of the importer's. That the code does what the rules do is held by
    /// the rules-to-code parity checks, which build it.
    /// </summary>
    private static async Task DotNetDownloadAsync(ModuleProjectTransferService transfers, GuidedModuleDraft original,
        AccessSubject author, AccessSubject other, SecurityActorContext otherActor)
    {
        var manifest = original.Content.Manifest;
        var id = manifest.ModuleId;
        var download = await transfers.DownloadAsync(original.Id, author, ModuleProjectDownloadFormat.DotNet);
        Expect(download.FileName == $"{manifest.ModuleId}-{manifest.Version}-dotnet.zip",
            id + ": a .NET download is named apart from the rules project.");
        Expect((await transfers.DownloadAsync(original.Id, author, ModuleProjectDownloadFormat.DotNet)).Content.AsSpan()
                .SequenceEqual(download.Content),
            id + ": downloading the same draft as .NET twice gives the same bytes.");
        var project = await ModuleProjectFormat.ReadAsync(Entries(download.Content));
        var @namespace = RulesCSharpModule.NamespaceOf(manifest.ModuleId);
        Expect(project.Definition == ModuleProjectDefinitionKind.Code && project.Adapter.Key == manifest.RequiredAdapterKey &&
               project.Ignored.Count == 0 && project.Content.RulesJson is null && project.Content.ScenariosJson is null,
            id + ": a .NET download reads back as a code project for the draft's adapter, with nothing left unread.");
        Expect(project.Content.Manifest.EntryPoint == @namespace + "." + RulesCSharpModule.ModuleClass &&
               project.Content.Manifest.ModuleId == manifest.ModuleId && project.Content.Manifest.Version == manifest.Version &&
               OptionalInputs.ReceivesDeclaredInputs(project.Content.Manifest),
            id + ": the .NET project's manifest names the written module and gets inputs the way the rules module does.");
        Expect(project.CodeFiles.Select(file => file.Path).Order(StringComparer.Ordinal).SequenceEqual(
                new[]
                {
                    "code/" + RulesCSharpModule.FormulasClass + ".cs", "code/" + RulesCSharpModule.ModuleClass + ".cs",
                    "code/" + RulesCSharpModule.ProjectFileOf(manifest.ModuleId), "code/README.md",
                    "code/" + RulesCSharpModule.SdkReferencePath
                }.Order(StringComparer.Ordinal), StringComparer.Ordinal),
            id + ": the .NET project holds the project file, the module, its formulas, a README and the SDK it builds against.");

        // Imported, it becomes a code draft of the importer's: built on arrival, kept as source without the SDK, and
        // downloaded again as exactly the project it came from.
        var imported = await transfers.ImportAsync(new MemoryStream(download.Content), other, otherActor);
        var code = imported.Draft.Content.Code;
        Expect(code is not null && imported.Draft.Content.RulesJson is null && imported.Draft.Content.ScenariosJson is null &&
               imported.Ignored.Count == 0 && imported.Draft.Id != original.Id,
            id + ": a .NET download imports as a new code draft with nothing left unread.");
        Expect(code!.Files.Select(file => "code/" + file.Path).SequenceEqual(project.CodeFiles.Select(file => file.Path)
                .Where(path => path != "code/" + RulesCSharpModule.SdkReferencePath).Order(StringComparer.Ordinal), StringComparer.Ordinal),
            id + ": a code draft keeps every source file of the project and leaves the SDK out.");
        var again = await transfers.DownloadAsync(imported.Draft.Id, other);
        Expect(again.FileName == $"{manifest.ModuleId}-{manifest.Version}.zip" && again.Content.AsSpan().SequenceEqual(download.Content),
            id + ": a code draft downloads as exactly the project it was imported from, SDK included.");
        await RejectAsync(() => transfers.DownloadAsync(original.Id, other, ModuleProjectDownloadFormat.DotNet),
            "GUIDED_DRAFT_NOT_FOUND", id + ": a draft cannot be downloaded as .NET by anyone but its author.");
    }

    /// <summary>
    /// A draft downloads as a Python code project written from its rules: named apart from the others, the same bytes each
    /// time, as private as the draft, reading back as a code project whose manifest names the written module and carrying the
    /// rules runtime it imports, and imported back as a code draft of the importer's. That the code does what the rules do is
    /// held by the rules-to-Python parity checks, which run it.
    /// </summary>
    private static async Task PythonDownloadAsync(ModuleProjectTransferService transfers, GuidedModuleDraft original,
        AccessSubject author, AccessSubject other, SecurityActorContext otherActor)
    {
        var manifest = original.Content.Manifest;
        var id = manifest.ModuleId;
        var download = await transfers.DownloadAsync(original.Id, author, ModuleProjectDownloadFormat.Python);
        Expect(download.FileName == $"{manifest.ModuleId}-{manifest.Version}-python.zip",
            id + ": a Python download is named apart from the rules and .NET projects.");
        Expect((await transfers.DownloadAsync(original.Id, author, ModuleProjectDownloadFormat.Python)).Content.AsSpan()
                .SequenceEqual(download.Content),
            id + ": downloading the same draft as Python twice gives the same bytes.");
        var project = await ModuleProjectFormat.ReadAsync(Entries(download.Content));
        Expect(project.Definition == ModuleProjectDefinitionKind.Code && project.Adapter.Key == manifest.RequiredAdapterKey &&
               project.Ignored.Count == 0 && project.Content.RulesJson is null && project.Content.ScenariosJson is null,
            id + ": a Python download reads back as a code project for the draft's adapter, with nothing left unread.");
        var written = project.Content.Manifest;
        Expect(written.Runtime == LogicRuntimeKind.Python && written.EntryPoint == RulesPythonModule.EntryPoint &&
               written.ModuleId == manifest.ModuleId && written.Version == manifest.Version &&
               written.DataRequirements.Select(input => input.Id).SequenceEqual(manifest.DataRequirements.Select(input => input.Id)),
            id + ": the Python project's manifest names the written module and keeps the draft's inputs.");
        Expect(project.CodeFiles.Select(file => file.Path).Order(StringComparer.Ordinal).SequenceEqual(
                new[]
                {
                    "code/" + RulesPythonModule.FormulasModule + ".py", "code/" + RulesPythonModule.ModuleName + ".py",
                    "code/" + RulesPythonModule.RuntimeModule + ".py", "code/README.md"
                }.Order(StringComparer.Ordinal), StringComparer.Ordinal),
            id + ": the Python project holds the module, its formulas, the rules runtime and a README.");
        Expect(Encoding.UTF8.GetString(project.CodeFiles.Single(file => file.Path == "code/" + RulesPythonModule.RuntimeModule + ".py")
                .Content.Span) == RulesPythonModule.RuntimeSource,
            id + ": the Python project carries the rules runtime the app ships.");

        // Imported, it becomes a code draft of the importer's, kept as source, runtime included, and downloaded again as
        // exactly the project it came from.
        var imported = await transfers.ImportAsync(new MemoryStream(download.Content), other, otherActor);
        var code = imported.Draft.Content.Code;
        Expect(code is not null && imported.Draft.Content.RulesJson is null && imported.Ignored.Count == 0 &&
               imported.Draft.Id != original.Id && imported.Draft.Content.Manifest.Runtime == LogicRuntimeKind.Python,
            id + ": a Python download imports as a new Python code draft with nothing left unread.");
        Expect(code!.Files.Select(file => "code/" + file.Path).SequenceEqual(project.CodeFiles.Select(file => file.Path)
                .Order(StringComparer.Ordinal), StringComparer.Ordinal),
            id + ": a Python code draft keeps every source file of the project, the rules runtime included.");
        var again = await transfers.DownloadAsync(imported.Draft.Id, other);
        Expect(again.Content.AsSpan().SequenceEqual(download.Content),
            id + ": a Python code draft downloads as exactly the project it was imported from.");
        await RejectAsync(() => transfers.DownloadAsync(original.Id, other, ModuleProjectDownloadFormat.Python),
            "GUIDED_DRAFT_NOT_FOUND", id + ": a draft cannot be downloaded as Python by anyone but its author.");
    }

    /// <summary>A code download needs rules that pass the checks a submitted draft passes; a request names a known format.</summary>
    private static async Task DotNetRefusalsAsync(ModuleProjectTransferService transfers, GuidedModuleDraftService drafts,
        AccessSubject author, SecurityActorContext actor)
    {
        var sample = await drafts.StartSampleAsync("vsd-target-fillage", author, actor);
        var noRules = await drafts.CreateAsync(sample.Content with { RulesJson = null, ScenariosJson = null }, author, actor);
        await RejectAsync(() => transfers.DownloadAsync(noRules.Id, author, ModuleProjectDownloadFormat.DotNet),
            "GUIDED_RULES_MISSING", "A draft with no rules has nothing to write as .NET code.");
        await RejectAsync(() => transfers.DownloadAsync(noRules.Id, author, ModuleProjectDownloadFormat.Python),
            "GUIDED_RULES_MISSING", "A draft with no rules has nothing to write as Python code.");
        Expect((await transfers.DownloadAsync(noRules.Id, author)).FileName.EndsWith(".zip", StringComparison.Ordinal),
            "A draft with no rules still downloads as a rules project, to carry on offline.");

        Expect(ModuleProjectDownloadFormats.Parse(null) == ModuleProjectDownloadFormat.Rules &&
               ModuleProjectDownloadFormats.Parse("") == ModuleProjectDownloadFormat.Rules &&
               ModuleProjectDownloadFormats.Parse("rules") == ModuleProjectDownloadFormat.Rules &&
               ModuleProjectDownloadFormats.Parse("dotnet") == ModuleProjectDownloadFormat.DotNet &&
               ModuleProjectDownloadFormats.Parse("python") == ModuleProjectDownloadFormat.Python,
            "A download is a rules project unless the request names .NET or Python.");
        foreach (var unknown in new[] { "DotNet", "Python", "py", "csharp" })
            await RejectAsync(() => Task.FromResult(ModuleProjectDownloadFormats.Parse(unknown)), "MODULE_PROJECT_FORMAT_UNKNOWN",
                $"An unknown download format '{unknown}' is refused rather than guessed at.");
    }

    /// <summary>A project zipped with its folder, with a README and macOS resource forks, imports the same way.</summary>
    private static async Task FoldersAndExtrasAsync(ModuleProjectTransferService transfers, GuidedModuleDraftService drafts,
        AccessSubject author, SecurityActorContext actor)
    {
        var draft = await drafts.StartSampleAsync("vsd-target-fillage", author, actor);
        var entries = Entries((await transfers.DownloadAsync(draft.Id, author)).Content);
        var wrapped = entries.Select(entry => entry with { Path = "my-module/" + entry.Path })
            .Append(new ModuleProjectEntry("my-module/README.md", "# Notes\n"u8.ToArray()))
            .Append(new ModuleProjectEntry("__MACOSX/my-module/._wsa-project.json", ResourceFork))
            .ToArray();
        var imported = await transfers.ImportAsync(new MemoryStream(Zip(wrapped)), author, actor);
        Expect(imported.Ignored.SequenceEqual(["README.md"]),
            "A project zipped inside its folder is read from that folder, macOS resource forks are skipped, and unread files are listed.");
        ExpectSameContent(draft.Content, imported.Draft.Content, "folder import");

        var backslashes = entries.Select(entry => entry with { Path = "my-module\\" + entry.Path }).ToArray();
        ExpectSameContent(draft.Content,
            (await transfers.ImportAsync(new MemoryStream(Zip(backslashes)), author, actor)).Draft.Content, "backslash import");
    }

    /// <summary>An input the installed adapter cannot read is reported with the import, not refused: a draft can hold one.</summary>
    private static async Task UnservedInputsAsync(ModuleProjectTransferService transfers, GuidedModuleDraftService drafts,
        AccessSubject author, SecurityActorContext actor)
    {
        var draft = await drafts.StartSampleAsync("vsd-target-fillage", author, actor);
        var inputId = draft.Content.Manifest.DataRequirements.First().Id;
        var entries = Edit(Entries((await transfers.DownloadAsync(draft.Id, author)).Content), ModuleProjectFormat.ManifestFileName,
            manifest => manifest["dataRequirements"]![0]!["quantity"] = "NotAReadingForeSiteServes");
        var imported = await transfers.ImportAsync(new MemoryStream(Zip(entries)), author, actor);
        Expect(imported.UnservedInputs.Count == 1 && imported.UnservedInputs[0].InputId == inputId &&
               imported.UnservedInputs[0].Quantity == "NotAReadingForeSiteServes" &&
               imported.UnservedInputs[0].Reason == GuidedInputSupport.QuantityUnregistered &&
               imported.UnservedInputs[0].Explanation.Length > 0,
            "An import names each input the installed adapter cannot serve, with the live preview's reason.");

        // An import checks against the installed adapter and never reads the stub, so a stub an older version of the app wrote
        // (or any other) does not stop it, and is not reported as ignored.
        var oldStub = Entries((await transfers.DownloadAsync(draft.Id, author)).Content)
            .Select(entry => entry.Path == ModuleProjectFormat.AdapterFileName
                ? entry with { Content = """{"adapter":{"key":"foresite","descriptionVersion":1},"reads":{"resourceKind":"Well"}}"""u8.ToArray() }
                : entry).ToArray();
        var fromOldStub = await transfers.ImportAsync(new MemoryStream(Zip(oldStub)), author, actor);
        Expect(fromOldStub.Ignored.Count == 0 && fromOldStub.UnservedInputs.Count == 0,
            "A project carrying a stub in an older shape must import against the installed adapter.");
    }

    private static async Task RefusalsAsync(ModuleProjectTransferService transfers, GuidedModuleDraftService drafts,
        GuidedProviderCatalogue providers, AccessSubject author, SecurityActorContext actor)
    {
        var draft = await drafts.StartSampleAsync("vsd-target-fillage", author, actor);
        var entries = Entries((await transfers.DownloadAsync(draft.Id, author)).Content);
        var before = (await drafts.ListAsync(author, 0, 100)).Count;

        await RejectAsync(() => transfers.ImportAsync(new MemoryStream(), author, actor), "MODULE_PROJECT_INVALID", "An empty file is refused.");
        await RejectAsync(() => transfers.ImportAsync(new MemoryStream("not a zip"u8.ToArray()), author, actor), "MODULE_PROJECT_INVALID",
            "A file that is not a zip archive is refused.");
        await RejectAsync(() => transfers.ImportAsync(new MemoryStream(new byte[ModuleProjectArchive.MaximumArchiveBytes + 1]), author, actor),
            "MODULE_PROJECT_TOO_LARGE", "An archive over the upload limit is refused before it is opened.");
        await RejectAsync(() => transfers.ImportAsync(new MemoryStream(Zip(entries.Where(entry =>
                entry.Path != ModuleProjectFormat.ProjectFileName).ToArray())), author, actor), "MODULE_PROJECT_INVALID",
            "A zip without wsa-project.json is not a project.");
        // The stub is left out of these two: it must match the project's adapter, and these change the adapter.
        var withoutStub = entries.Where(entry => entry.Path != ModuleProjectFormat.AdapterFileName).ToArray();
        var elsewhere = Edit(Edit(withoutStub, ModuleProjectFormat.ProjectFileName, project => project["adapter"]!["key"] = "not-installed"),
            ModuleProjectFormat.ManifestFileName, manifest => manifest["requiredAdapterKey"] = "not-installed");
        await RejectAsync(() => transfers.ImportAsync(new MemoryStream(Zip(elsewhere)), author, actor),
            "MODULE_PROJECT_ADAPTER_NOT_INSTALLED", "A project for an adapter that is not installed is refused.");
        var newer = Edit(withoutStub, ModuleProjectFormat.ProjectFileName, project => project["adapter"]!["descriptionVersion"] = 99);
        await RejectAsync(() => transfers.ImportAsync(new MemoryStream(Zip(newer)), author, actor),
            "MODULE_PROJECT_ADAPTER_NEWER", "A project written against a newer adapter description is refused.");

        LogicModuleManifest code;
        await using (var source = File.OpenRead(Path.Combine(AppContext.BaseDirectory, "module-project-code", "dotnet.manifest.json")))
            code = await LogicModuleManifestReader.ReadAsync(source);
        var adapter = ModuleProjectAdapter.From((await providers.FindAsync("foresite"))!);
        var codeProject = ModuleProjectFormat.Write(new ModuleProject(adapter, ModuleProjectDefinitionKind.Code,
            new GuidedModuleDraftContent(code), [new("code/WellInputCheck/EntryPoint.cs", "// entry point\n"u8.ToArray())], []));
        await RejectAsync(() => transfers.ImportAsync(new MemoryStream(Zip(codeProject)), author, actor),
            "GUIDED_CODE_INVALID", "A .NET code project without its project file is refused before anything is built.");

        Expect((await drafts.ListAsync(author, 0, 100)).Count == before, "A refused import saves nothing.");
    }

    private static void ExpectSameContent(GuidedModuleDraftContent expected, GuidedModuleDraftContent actual, string label)
    {
        Expect(JsonSerializer.Serialize(expected.Manifest, Web) == JsonSerializer.Serialize(actual.Manifest, Web),
            label + ": the manifest comes back unchanged.");
        Expect(JsonSerializer.Serialize(expected.SourceHints ?? [], Web) == JsonSerializer.Serialize(actual.SourceHints ?? [], Web),
            label + ": external input sources come back unchanged.");
        Expect(SameJson(expected.RulesJson, actual.RulesJson) && SameJson(expected.ScenariosJson, actual.ScenariosJson),
            label + ": the rules and scenarios come back unchanged.");
    }

    private static bool SameJson(string? expected, string? actual) =>
        expected is null ? actual is null : actual is not null && JsonNode.DeepEquals(JsonNode.Parse(expected), JsonNode.Parse(actual));

    private static string[] EntryNames(byte[] archive)
    {
        using var zip = new ZipArchive(new MemoryStream(archive), ZipArchiveMode.Read);
        return zip.Entries.Select(entry => entry.FullName).ToArray();
    }

    internal static ModuleProjectEntry[] Entries(byte[] archive)
    {
        using var zip = new ZipArchive(new MemoryStream(archive), ZipArchiveMode.Read);
        return zip.Entries.Select(entry =>
        {
            using var stream = entry.Open();
            using var copy = new MemoryStream();
            stream.CopyTo(copy);
            return new ModuleProjectEntry(entry.FullName, copy.ToArray());
        }).ToArray();
    }

    internal static byte[] Zip(IReadOnlyList<ModuleProjectEntry> entries)
    {
        using var buffer = new MemoryStream();
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var entry in entries)
            {
                using var stream = zip.CreateEntry(entry.Path).Open();
                stream.Write(entry.Content.Span);
            }
        }
        return buffer.ToArray();
    }

    private static ModuleProjectEntry[] Edit(IReadOnlyList<ModuleProjectEntry> entries, string path, Action<JsonNode> change) =>
        entries.Select(entry =>
        {
            if (entry.Path != path) return entry;
            var node = JsonNode.Parse(entry.Content.Span)!;
            change(node);
            return entry with { Content = Encoding.UTF8.GetBytes(node.ToJsonString()) };
        }).ToArray();

    internal static async Task RejectAsync(Func<Task> action, string code, string message)
    {
        try
        {
            await action();
        }
        catch (WellSiteAutoPilotException ex)
        {
            Expect(ex.Code == code, $"{message} Expected {code}, got {ex.Code}: {ex.SafeDetail}");
            return;
        }
        throw new InvalidOperationException(message + " It was accepted.");
    }

    internal static void Expect(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    /// <summary>
    /// Drafts kept per owner, as the real repository keeps them: nobody finds or lists another author's draft. A submission is
    /// kept as it was handed over, for the checks to read.
    /// </summary>
    internal sealed class OwnedDrafts : IGuidedModuleDraftRepository
    {
        private readonly Dictionary<Guid, (Guid Owner, GuidedModuleDraft Draft)> items = [];
        private readonly HashSet<Guid> inReview = [];

        public List<GuidedModuleSubmission> Submissions { get; } = [];

        public Guid OwnerOf(Guid id) => items[id].Owner;

        public Task AddOwnedAsync(GuidedModuleDraft draft, AccessSubject subject, SecurityActorContext actor,
            CancellationToken cancellationToken = default)
        {
            items.Add(draft.Id, (subject.UserId, draft));
            return Task.CompletedTask;
        }

        public Task<GuidedModuleDraft?> FindOwnedAsync(Guid id, AccessSubject subject, CancellationToken cancellationToken = default) =>
            Task.FromResult(items.TryGetValue(id, out var item) && item.Owner == subject.UserId ? item.Draft : null);

        public Task<IReadOnlyList<GuidedModuleDraft>> ListOwnedAsync(AccessSubject subject, int offset, int limit, string? adapterKey = null,
            CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<GuidedModuleDraft>>(items.Values.Where(item => item.Owner == subject.UserId)
                .Select(item => item.Draft).OrderBy(draft => draft.Id).Skip(offset).Take(limit).ToArray());

        /// <summary>Mirrors the repository's guards: the owner's draft at the expected revision, and not while a revision is in review.</summary>
        public Task UpdateOwnedAsync(GuidedModuleDraft draft, int expectedRevision, AccessSubject subject, SecurityActorContext actor,
            CancellationToken cancellationToken = default)
        {
            if (!items.TryGetValue(draft.Id, out var item) || item.Owner != subject.UserId || item.Draft.Revision != expectedRevision
                || draft.Revision != expectedRevision + 1)
                throw new WellSiteAutoPilotException("GUIDED_DRAFT_REVISION_CONFLICT", FailureKind.Conflict, "The guided draft changed.");
            if (inReview.Contains(draft.Id))
                throw new WellSiteAutoPilotException("GUIDED_DRAFT_IN_REVIEW", FailureKind.Conflict, "This draft is in review.");
            items[draft.Id] = (item.Owner, draft);
            return Task.CompletedTask;
        }

        public Task DeleteOwnedAsync(GuidedModuleDraft draft, int expectedRevision, AccessSubject subject, SecurityActorContext actor,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<GuidedModuleReviewItem>> ListPendingSubmissionsAsync(AccessSubject subject, int offset, int limit,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<GuidedModuleReviewSnapshot?> FindSubmissionAsync(Guid id, int revision, AccessSubject subject,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<GuidedModuleReviewSummary> RequestChangesAsync(Guid id, int revision, string reason, AccessSubject subject,
            SecurityActorContext actor, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<GuidedModuleReviewSummary> WithdrawOwnedAsync(Guid id, int revision, AccessSubject subject,
            SecurityActorContext actor, CancellationToken cancellationToken = default)
        {
            if (!items.TryGetValue(id, out var item) || item.Owner != subject.UserId || !inReview.Remove(id))
                throw new InvalidOperationException("Nothing in review to withdraw.");
            var summary = new GuidedModuleReviewSummary(revision, GuidedModuleReviewStatus.Withdrawn, DateTimeOffset.UnixEpoch);
            items[id] = (item.Owner, item.Draft with { LatestReview = summary });
            return Task.FromResult(summary);
        }
        public Task<GuidedModuleSubmissionReceipt> SubmitOwnedAsync(GuidedModuleDraft draft, GuidedModuleSubmission submission,
            AccessSubject subject, SecurityActorContext actor, CancellationToken cancellationToken = default)
        {
            if (!items.TryGetValue(draft.Id, out var item) || item.Owner != subject.UserId) throw new InvalidOperationException("Not the owner.");
            if (!inReview.Add(draft.Id)) throw new InvalidOperationException("Already in review.");
            if (Submissions.Any(item => item.DraftId == draft.Id && item.DraftRevision == submission.DraftRevision))
                throw new InvalidOperationException("A revision is submitted once.");
            Submissions.Add(submission);
            return Task.FromResult(new GuidedModuleSubmissionReceipt(draft.Id, submission.DraftRevision,
                submission.Artifact.Package.Sha256, DateTimeOffset.UnixEpoch));
        }
    }
}
