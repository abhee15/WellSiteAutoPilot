using System.IO.Compression;
using System.Text;
using WellSiteAutoPilot.Application.Logic;
using WellSiteAutoPilot.Application.Logic.Projects;
using WellSiteAutoPilot.Application.Logic.Rules;
using WellSiteAutoPilot.Application.Security;
using WellSiteAutoPilot.Domain.Logic;
using WellSiteAutoPilot.IntegrationGateway.Adapters;
using WellSiteAutoPilot.Integration.CygNet;
using WellSiteAutoPilot.ModuleSdk;
using WellSiteAutoPilot.ModuleSdk.Rules;
using static ModuleProjectTransferChecks;

/// <summary>
/// Code drafts (ADR-013): a .NET or Python project written offline comes back as a draft of the importer's, built by the
/// app on arrival and again on submission, and submitted as a package that carries the source it was built from. Every
/// sample's .NET download goes round; each project the app will not build is refused by name with nothing saved; and the
/// rules-only operations refuse a code draft rather than treating it as an empty rules draft.
/// </summary>
internal static class CodeDraftChecks
{
    private const string CodeFolder = ModuleProjectFormat.CodeFolder;

    public static async Task RunAsync()
    {
        var providers = new GuidedProviderCatalogue(new AdapterCatalogueChecks.Gateway(new AdapterCatalog(new CygNetApiClient()).List()));
        var repository = new OwnedDrafts();
        var drafts = new GuidedModuleDraftService(repository, null!, null!, new GuidedRulesUnsavedPreviewChecks.Catalog(), providers,
            CodeBuild.Builder);
        var transfers = new ModuleProjectTransferService(drafts, providers);
        var author = new AccessSubject(Guid.NewGuid());
        var importer = new AccessSubject(Guid.NewGuid());
        var authorActor = new SecurityActorContext(author.UserId, "code-draft-check", null);
        var importerActor = new SecurityActorContext(importer.UserId, "code-draft-check", null);

        var submitted = 0;
        foreach (var sample in GuidedModuleSamples.List())
        {
            var original = await drafts.StartSampleAsync(sample.Info.Id, author, authorActor);
            var download = (await transfers.DownloadAsync(original.Id, author, ModuleProjectDownloadFormat.DotNet)).Content;
            var draft = (await transfers.ImportAsync(new MemoryStream(download), importer, importerActor)).Draft;
            await SubmitsBuiltSourceAsync(drafts, repository, draft, importer, importerActor, sample.Info.Id);
            submitted++;
        }

        var codeDraft = (await transfers.ImportAsync(new MemoryStream(await DotNetDownloadAsync(transfers, drafts, author, authorActor)),
            author, authorActor)).Draft;
        await RulesOperationsRefuseAsync(drafts, transfers, codeDraft, author, authorActor);
        await ImportRefusalsAsync(transfers, drafts, author, authorActor);
        await ProjectOptionsAsync(transfers, drafts, repository, author, authorActor);
        await UpdateFromProjectAsync(transfers, drafts, repository, author, authorActor, importer);
        await PythonAsync(transfers, drafts, providers, repository, author, authorActor);
        Console.WriteLine($"Code draft checks passed: {submitted} samples imported as .NET code drafts, built by the app and " +
                          "submitted with their source; a code draft updated from its project and resubmitted; Python imported and submitted; every unbuildable project refused by name.");
    }

    /// <summary>
    /// Submitting builds the draft's revision: the package is the manifest, the assembly named after the project and the
    /// source under payload/source/, exactly the draft's files; the reviewer reads that source back from the package; a
    /// code draft submits with no scenario evidence; and the same revision always builds the same bytes.
    /// </summary>
    private static async Task SubmitsBuiltSourceAsync(GuidedModuleDraftService drafts, OwnedDrafts repository, GuidedModuleDraft draft,
        AccessSubject subject, SecurityActorContext actor, string label)
    {
        var code = draft.Content.Code!;
        var receipt = await drafts.SubmitCodeAsync(draft.Id, draft.Revision, subject, actor);
        var submission = repository.Submissions[^1];
        var artifact = submission.Artifact;
        var assembly = RulesCSharpModule.NamespaceOf(draft.Content.Manifest.ModuleId) + ".dll";
        var expected = new[] { "manifest.json", "payload/" + assembly }
            .Concat(code.Files.Select(file => GuidedModuleCodeBuilder.SourceFolder + file.Path)).Order(StringComparer.Ordinal);
        Expect(EntryNamesOf(artifact.Bytes).SequenceEqual(expected, StringComparer.Ordinal),
            label + ": a .NET code package holds the manifest, the built assembly and the source it was built from.");
        var source = GuidedModuleCodeBuilder.SourceOf(artifact.Package, artifact.Bytes);
        Expect(source is not null && source.SequenceEqual(code.Files),
            label + ": the reviewer reads back exactly the draft's files from the submitted package.");
        Expect(submission.EvidenceJson == "[]" && submission.DraftRevision == draft.Revision &&
               receipt.PackageSha256 == artifact.Package.Sha256 && artifact.Package.RulesModule is null,
            label + ": a code draft submits its revision as a code package, with no scenario evidence.");
        var again = await CodeBuild.Builder.BuildAsync(draft.Content);
        Expect(again.Package.Sha256 == artifact.Package.Sha256 && again.Bytes.Span.SequenceEqual(artifact.Bytes.Span),
            label + ": the same revision builds the same bytes every time.");
    }

    /// <summary>A code draft holds no rules, so everything that edits, tries or writes rules refuses it by name.</summary>
    private static async Task RulesOperationsRefuseAsync(GuidedModuleDraftService drafts, ModuleProjectTransferService transfers,
        GuidedModuleDraft draft, AccessSubject subject, SecurityActorContext actor)
    {
        const string IsCode = "GUIDED_DRAFT_IS_CODE";
        var none = new Dictionary<string, decimal>();
        await RejectAsync(() => drafts.EditAsync(draft.Id, draft.Revision, draft.Content, subject, actor), IsCode,
            "A code draft is changed offline, not saved from the rules editor.");
        await RejectAsync(() => drafts.PreviewRulesAsync(draft.Id, draft.Revision, none, none, subject), IsCode,
            "A code draft has no rules to try.");
        await RejectAsync(() => drafts.CheckRulesCasesAsync(draft.Id, draft.Revision, [], subject), IsCode,
            "A code draft has no rules cases to check.");
        await RejectAsync(() => drafts.ValidateRulesAsync(draft.Id, null, [], subject), IsCode,
            "A code draft has no rules to validate.");
        await RejectAsync(() => drafts.SubmitRulesAsync(draft.Id, draft.Revision, [], subject, actor), IsCode,
            "A code draft is submitted as code, not as rules.");
        await RejectAsync(() => drafts.CreateNewVersionAsync(draft.Id, subject, actor), IsCode,
            "A code module's next version is written offline, where its version lives in the code too.");
        await RejectAsync(() => transfers.DownloadAsync(draft.Id, subject, ModuleProjectDownloadFormat.DotNet), IsCode,
            "A code draft downloads as the project it is; there are no rules to write as .NET.");
        await RejectAsync(() => transfers.DownloadAsync(draft.Id, subject, ModuleProjectDownloadFormat.Python), IsCode,
            "A code draft downloads as the project it is; there are no rules to write as Python.");
    }

    /// <summary>Each project the app will not build is refused with its reason, and a refused import saves nothing.</summary>
    private static async Task ImportRefusalsAsync(ModuleProjectTransferService transfers, GuidedModuleDraftService drafts,
        AccessSubject subject, SecurityActorContext actor)
    {
        var entries = Entries(await DotNetDownloadAsync(transfers, drafts, subject, actor));
        var before = (await drafts.ListAsync(subject, 0, 100)).Count;
        const string Unsupported = "MODULE_CODE_PROJECT_UNSUPPORTED";

        foreach (var (change, reason) in new (Func<string, string> Change, string Reason)[]
                 {
                     (text => Before(text, "</Project>", """<ItemGroup><PackageReference Include="Newtonsoft.Json" Version="13.0.3" /></ItemGroup>"""),
                         "a package reference, which would download and run a package's build steps"),
                     (text => Before(text, "</Project>", """<Target Name="Run" BeforeTargets="Build"><Exec Command="echo hi" /></Target>"""),
                         "a build target, which runs commands"),
                     (text => text.Replace("<PropertyGroup>", """<PropertyGroup Condition="'$(Configuration)' == 'Release'">""", StringComparison.Ordinal),
                         "a condition, which only MSBuild evaluates"),
                     (text => Before(text, "</PropertyGroup>", "<DefineConstants>$(DefineConstants);EXTRA</DefineConstants>"),
                         "an MSBuild property expression"),
                     (text => text.Replace("<TargetFramework>net10.0</TargetFramework>", "<TargetFramework>net8.0</TargetFramework>", StringComparison.Ordinal),
                         "a target framework other than the one modules run on"),
                     (text => text.Replace("<Project Sdk=\"Microsoft.NET.Sdk\">", "<Project Sdk=\"Microsoft.NET.Sdk.Web\">", StringComparison.Ordinal),
                         "an SDK other than the plain .NET one"),
                     (text => """<!DOCTYPE Project [<!ENTITY name "x">]>""" + "\n" + text, "a document type, which XML parsing never reads"),
                     (text => Before(text, "</PropertyGroup>", "<OutputType>Exe</OutputType>"), "an executable output")
                 })
        {
            Expect(change(ProjectText(entries)) != ProjectText(entries), "The refusal case for " + reason + " changes the project file.");
            await RejectAsync(() => transfers.ImportAsync(new MemoryStream(Zip(EditProject(entries, change))), subject, actor), Unsupported,
                "A project file with " + reason + " is refused.");
        }

        var broken = Edit(entries, CodeFolder + RulesCSharpModule.FormulasClass + ".cs", text => text + "\nthis is not C#\n");
        var failure = await FailureAsync(() => transfers.ImportAsync(new MemoryStream(Zip(broken)), subject, actor));
        Expect(failure.Code == "MODULE_CODE_BUILD_FAILED" && failure.SafeDetail.Contains("error CS", StringComparison.Ordinal) &&
               failure.SafeDetail.Contains(RulesCSharpModule.FormulasClass + ".cs(", StringComparison.Ordinal),
            "Code that doesn't compile is refused with the compiler's first errors, naming the file and line. Got: " + failure.SafeDetail);

        var warning = Add(entries, CodeFolder + "Unused.cs", UnusedFieldSource(NamespaceOf(entries)));
        failure = await FailureAsync(() => transfers.ImportAsync(new MemoryStream(Zip(warning)), subject, actor));
        Expect(failure.Code == "MODULE_CODE_BUILD_FAILED" && failure.SafeDetail.Contains("CS0169", StringComparison.Ordinal),
            "A warning fails the build when the project treats warnings as errors, as the offline build does. Got: " + failure.SafeDetail);

        await RejectAsync(() => transfers.ImportAsync(new MemoryStream(Zip(Add(entries, CodeFolder + "logo.png", [0x89, 0x50, 0x4E, 0x47, 0, 0xFF]))),
                subject, actor), "GUIDED_CODE_INVALID", "A file that isn't text is refused: a draft keeps source, not binaries.");
        await RejectAsync(() => transfers.ImportAsync(new MemoryStream(Zip(Add(entries, CodeFolder + "Second/Second.csproj",
                Encoding.UTF8.GetBytes(ProjectText(entries))))), subject, actor), "GUIDED_CODE_INVALID",
            "A .NET code draft is one project, so two project files are refused.");

        Expect((await drafts.ListAsync(subject, 0, 100)).Count == before, "A refused code import saves nothing.");

        // What a build or an editor writes is left behind and named, never kept or built.
        var leftovers = Add(Add(entries, CodeFolder + "bin/Release/net10.0/Module.dll", [0x4D, 0x5A, 0, 0]),
            CodeFolder + "obj/project.assets.json", "{}"u8.ToArray());
        var imported = await transfers.ImportAsync(new MemoryStream(Zip(leftovers)), subject, actor);
        Expect(imported.Ignored.Count == 2 && imported.Ignored.All(path => path.Contains("/bin/", StringComparison.Ordinal) ||
                                                                           path.Contains("/obj/", StringComparison.Ordinal)) &&
               imported.Draft.Content.Code!.Files.All(file => !file.Path.StartsWith("bin/", StringComparison.Ordinal) &&
                                                             !file.Path.StartsWith("obj/", StringComparison.Ordinal)),
            "Build output under bin/ and obj/ is listed as ignored and not kept. Ignored: " + string.Join(", ", imported.Ignored));
    }

    /// <summary>
    /// The project file settings the app understands build the way the offline build would: global usings with an alias
    /// and a static, a language version, suppressed warnings, and descriptive properties that change nothing.
    /// </summary>
    private static async Task ProjectOptionsAsync(ModuleProjectTransferService transfers, GuidedModuleDraftService drafts,
        OwnedDrafts repository, AccessSubject subject, SecurityActorContext actor)
    {
        var entries = Entries(await DotNetDownloadAsync(transfers, drafts, subject, actor));
        var @namespace = NamespaceOf(entries);
        var options = EditProject(entries, text => Before(Before(text, "</PropertyGroup>",
                """
                <LangVersion>latest</LangVersion>
                    <NoWarn>CS1591;0169</NoWarn>
                    <WarningLevel>9999</WarningLevel>
                    <Description>Checks one well.</Description>
                    <Version>1.2.3</Version>
                    <Deterministic>true</Deterministic>
                """), "</Project>",
            """
            <ItemGroup>
                <Using Include="System.Text.StringBuilder" Alias="TextBuilder" />
                <Using Include="System.Math" Static="true" />
              </ItemGroup>
            """));
        var withUsings = Add(options, CodeFolder + "Text/Describe.cs", Encoding.UTF8.GetBytes(
            $$"""
              namespace {{@namespace}}.Text;

              internal static class Describe
              {
                  private static int unused;

                  public static string Of(decimal value) => new TextBuilder().Append(Abs(value)).ToString();
              }
              """));
        var imported = await transfers.ImportAsync(new MemoryStream(Zip(withUsings)), subject, actor);
        Expect(imported.Draft.Content.Code!.Files.Any(file => file.Path == "Text/Describe.cs"),
            "A project using global usings, an alias, a static using, a language version and suppressed warnings imports.");
        await SubmitsBuiltSourceAsync(drafts, repository, imported.Draft, subject, actor, "project options");
    }

    /// <summary>
    /// A code draft is changed by importing its project again into the same draft: the new code becomes the next revision,
    /// built before it is saved, and can be submitted again after a withdrawal or a request for changes. The project must be
    /// code, the same module at the same version and runtime, and the draft must be its owner's, not in review and current;
    /// anything refused leaves the draft as it was.
    /// </summary>
    private static async Task UpdateFromProjectAsync(ModuleProjectTransferService transfers, GuidedModuleDraftService drafts,
        OwnedDrafts repository, AccessSubject subject, SecurityActorContext actor, AccessSubject other)
    {
        var entries = Entries(await DotNetDownloadAsync(transfers, drafts, subject, actor));
        var draft = (await transfers.ImportAsync(new MemoryStream(Zip(entries)), subject, actor)).Draft;
        await drafts.SubmitCodeAsync(draft.Id, draft.Revision, subject, actor);

        var changed = Add(entries, CodeFolder + "Extra.cs", Encoding.UTF8.GetBytes(
            $$"""
              namespace {{NamespaceOf(entries)}};

              internal static class Extra
              {
                  public static decimal Twice(decimal value) => value * 2;
              }
              """));
        await RejectAsync(() => transfers.UpdateCodeAsync(draft.Id, draft.Revision, new MemoryStream(Zip(changed)), subject, actor),
            "GUIDED_DRAFT_IN_REVIEW", "A code draft in review is not changed until the reviewer decides or the author withdraws it.");
        await drafts.WithdrawAsync(draft.Id, draft.Revision, subject, actor);

        await RejectAsync(() => transfers.UpdateCodeAsync(draft.Id, draft.Revision, new MemoryStream(Zip(changed)), other,
                new SecurityActorContext(other.UserId, "code-draft-check", null)), "GUIDED_DRAFT_NOT_FOUND",
            "Only the draft's owner can update it; to anyone else it does not exist.");
        await RejectAsync(() => transfers.UpdateCodeAsync(draft.Id, draft.Revision - 1, new MemoryStream(Zip(changed)), subject, actor),
            "GUIDED_DRAFT_REVISION_CONFLICT", "An update made against an older revision is refused.");
        var rulesProject = (await transfers.DownloadAsync((await drafts.StartSampleAsync("vsd-target-fillage", subject, actor)).Id, subject,
            ModuleProjectDownloadFormat.Rules)).Content;
        await RejectAsync(() => transfers.UpdateCodeAsync(draft.Id, draft.Revision, new MemoryStream(rulesProject), subject, actor),
            "MODULE_PROJECT_NOT_CODE", "A rules project does not update a code draft.");
        var anotherModule = await DotNetDownloadAsync(transfers, drafts, subject, actor);
        await RejectAsync(() => transfers.UpdateCodeAsync(draft.Id, draft.Revision, new MemoryStream(anotherModule), subject, actor),
            "GUIDED_DRAFT_IDENTITY_IMMUTABLE", "Another module's project does not update this draft.");
        var rulesDraft = await drafts.StartSampleAsync("vsd-target-fillage", subject, actor);
        await RejectAsync(() => transfers.UpdateCodeAsync(rulesDraft.Id, rulesDraft.Revision, new MemoryStream(Zip(changed)), subject, actor),
            "GUIDED_DRAFT_IS_RULES", "A draft built in the app is not replaced by a code project.");
        var broken = Edit(changed, CodeFolder + "Extra.cs", text => text + "\nthis is not C#\n");
        await RejectAsync(() => transfers.UpdateCodeAsync(draft.Id, draft.Revision, new MemoryStream(Zip(broken)), subject, actor),
            "MODULE_CODE_BUILD_FAILED", "An update whose code does not build is refused.");
        var unchanged = await drafts.GetAsync(draft.Id, subject);
        Expect(unchanged.Revision == draft.Revision && unchanged.Content.Code!.Files.SequenceEqual(draft.Content.Code!.Files),
            "Every refused update leaves the draft at its revision with its code.");

        var updated = await transfers.UpdateCodeAsync(draft.Id, draft.Revision, new MemoryStream(Zip(changed)), subject, actor);
        Expect(updated.Draft.Revision == draft.Revision + 1 && updated.Draft.Content.Code!.Files.Any(file => file.Path == "Extra.cs") &&
               (await drafts.GetAsync(draft.Id, subject)).Revision == draft.Revision + 1,
            "Importing the changed project into the draft saves its code as the next revision.");
        await SubmitsBuiltSourceAsync(drafts, repository, updated.Draft, subject, actor, "updated from project");
        Expect(repository.Submissions[^1].DraftRevision == draft.Revision + 1, "The updated revision is submitted for review.");

        // A withdrawn revision is never submitted twice: submitting it again sends its unchanged code as the next revision.
        await drafts.WithdrawAsync(draft.Id, draft.Revision + 1, subject, actor);
        var resubmitted = await drafts.SubmitCodeAsync(draft.Id, draft.Revision + 1, subject, actor);
        var latest = await drafts.GetAsync(draft.Id, subject);
        Expect(resubmitted.Revision == draft.Revision + 2 && repository.Submissions[^1].DraftRevision == draft.Revision + 2 &&
               latest.Revision == draft.Revision + 2 && latest.Content == updated.Draft.Content,
            "Submitting a withdrawn code revision again submits its unchanged code as the next revision.");
    }

    /// <summary>A Python project needs no build: it imports as a code draft and submits as its source.</summary>
    private static async Task PythonAsync(ModuleProjectTransferService transfers, GuidedModuleDraftService drafts,
        GuidedProviderCatalogue providers, OwnedDrafts repository, AccessSubject subject, SecurityActorContext actor)
    {
        var folder = Path.Combine(AppContext.BaseDirectory, "module-project-code");
        LogicModuleManifest manifest;
        await using (var source = File.OpenRead(Path.Combine(folder, "python.manifest.json")))
            manifest = await LogicModuleManifestReader.ReadAsync(source);
        var adapter = ModuleProjectAdapter.From((await providers.FindAsync(manifest.RequiredAdapterKey!))!);
        var module = await File.ReadAllBytesAsync(Path.Combine(folder, "well_input_check.py"));
        var project = ModuleProjectFormat.Write(new ModuleProject(adapter, ModuleProjectDefinitionKind.Code,
            new GuidedModuleDraftContent(manifest),
            [new(CodeFolder + "well_input_check.py", module), new(CodeFolder + "__pycache__/well_input_check.cpython-312.pyc", new byte[] { 0x55, 0x0D })],
            []));
        var imported = await transfers.ImportAsync(new MemoryStream(Zip(project)), subject, actor);
        var code = imported.Draft.Content.Code;
        Expect(code is not null && code.Files.Select(file => file.Path).SequenceEqual(["well_input_check.py"]) &&
               imported.Ignored.Count == 1,
            "A Python project imports as a code draft holding its module, with compiled caches left behind.");

        await drafts.SubmitCodeAsync(imported.Draft.Id, imported.Draft.Revision, subject, actor);
        var artifact = repository.Submissions[^1].Artifact;
        Expect(EntryNamesOf(artifact.Bytes).SequenceEqual(["manifest.json", "payload/well_input_check.py"]) &&
               GuidedModuleCodeBuilder.SourceOf(artifact.Package, artifact.Bytes)!.SequenceEqual(code!.Files),
            "A Python code package is the manifest and the module's source, which the reviewer reads back.");
        var download = await transfers.DownloadAsync(imported.Draft.Id, subject);
        var again = (await transfers.ImportAsync(new MemoryStream(download.Content), subject, actor)).Draft;
        Expect(again.Content.Code!.Files.SequenceEqual(code!.Files) &&
               again.Content.Manifest.ModuleId == imported.Draft.Content.Manifest.ModuleId,
            "A Python code draft downloads as its project, which imports back with the same module and source.");

        var noModule = ModuleProjectFormat.Write(new ModuleProject(adapter, ModuleProjectDefinitionKind.Code,
            new GuidedModuleDraftContent(manifest), [new(CodeFolder + "other.py", "x = 1\n"u8.ToArray())], []));
        await RejectAsync(() => transfers.ImportAsync(new MemoryStream(Zip(noModule)), subject, actor), "GUIDED_CODE_INVALID",
            "A Python project without the module its entry point names is refused.");
    }

    private static async Task<byte[]> DotNetDownloadAsync(ModuleProjectTransferService transfers, GuidedModuleDraftService drafts,
        AccessSubject subject, SecurityActorContext actor)
    {
        var draft = await drafts.StartSampleAsync("vsd-target-fillage", subject, actor);
        return (await transfers.DownloadAsync(draft.Id, subject, ModuleProjectDownloadFormat.DotNet)).Content;
    }

    private static string ProjectPath(IEnumerable<ModuleProjectEntry> entries) =>
        entries.Single(entry => entry.Path.StartsWith(CodeFolder, StringComparison.Ordinal) &&
                                entry.Path.EndsWith(".csproj", StringComparison.Ordinal)).Path;

    private static string ProjectText(IEnumerable<ModuleProjectEntry> entries)
    {
        var path = ProjectPath(entries);
        return Encoding.UTF8.GetString(entries.Single(entry => entry.Path == path).Content.Span);
    }

    private static string NamespaceOf(IEnumerable<ModuleProjectEntry> entries) =>
        Path.GetFileNameWithoutExtension(ProjectPath(entries));

    private static ModuleProjectEntry[] EditProject(ModuleProjectEntry[] entries, Func<string, string> change) =>
        Edit(entries, ProjectPath(entries), change);

    private static ModuleProjectEntry[] Edit(ModuleProjectEntry[] entries, string path, Func<string, string> change)
    {
        Expect(entries.Any(entry => entry.Path == path), "The project has " + path + ".");
        return entries.Select(entry => entry.Path == path
            ? entry with { Content = Encoding.UTF8.GetBytes(change(Encoding.UTF8.GetString(entry.Content.Span))) }
            : entry).ToArray();
    }

    private static ModuleProjectEntry[] Add(ModuleProjectEntry[] entries, string path, byte[] content) =>
        [.. entries, new ModuleProjectEntry(path, content)];

    private static string Before(string text, string marker, string inserted)
    {
        var at = text.IndexOf(marker, StringComparison.Ordinal);
        Expect(at >= 0, "The project file has " + marker + ".");
        return text[..at] + inserted + "\n" + text[at..];
    }

    private static byte[] UnusedFieldSource(string @namespace) => Encoding.UTF8.GetBytes(
        $$"""
          namespace {{@namespace}};

          internal static class Unused
          {
              private static int field;
          }
          """);

    private static void Expect(bool condition, string message) => ModuleProjectTransferChecks.Expect(condition, message);

    private static string[] EntryNamesOf(ReadOnlyMemory<byte> package)
    {
        using var zip = new ZipArchive(new MemoryStream(package.ToArray()), ZipArchiveMode.Read);
        return zip.Entries.Select(entry => entry.FullName).ToArray();
    }

    private static async Task<WellSiteAutoPilot.Failures.WellSiteAutoPilotException> FailureAsync(Func<Task> action)
    {
        try
        {
            await action();
        }
        catch (WellSiteAutoPilot.Failures.WellSiteAutoPilotException ex)
        {
            return ex;
        }
        throw new InvalidOperationException("The import was accepted.");
    }
}
