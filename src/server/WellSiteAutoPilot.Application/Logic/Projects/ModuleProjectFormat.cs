using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using WellSiteAutoPilot.Application.Logic.Rules;
using WellSiteAutoPilot.Domain.Logic;
using WellSiteAutoPilot.Failures;
using WellSiteAutoPilot.Integration.Contracts.Providers;

namespace WellSiteAutoPilot.Application.Logic.Projects;

/// <summary>
/// The one module project format that download, import and the CLI share (ADR-013). A project is a folder:
/// <list type="bullet">
/// <item><c>wsa-project.json</c>: the format version, the adapter the module was written against (key, description
/// version, name, external sources), whether the logic is rules or code, and the draft's external input sources;</item>
/// <item><c>module.manifest.json</c>: the module's manifest, the same V2 manifest a draft and a package use;</item>
/// <item><c>module.rules.json</c> and <c>scenarios.json</c>: a rules project's definition and test cases, both optional
/// while the module is being built, the same files the shipped samples use;</item>
/// <item><c>code/**</c>: a code project's source;</item>
/// <item><c>adapter.json</c>: the generated adapter stub, optional (see <see cref="ModuleProjectAdapterStub"/>);</item>
/// <item>anything else (a README, editor files) is not read, and is listed back.</item>
/// </list>
/// Reading checks a project exactly as the app checks a saved draft, with the same validators, so a project the CLI calls
/// valid is one the app can import. Writing is deterministic: the same content always gives the same bytes, indented with
/// "\n" so a project diffs well in source control. Whether this installation can take a project back is a separate question
/// that <see cref="RequireInstalled"/> answers against the adapters installed here.
/// </summary>
public static class ModuleProjectFormat
{
    public const int CurrentFormat = 1;
    public const string ProjectFileName = "wsa-project.json";
    public const string ManifestFileName = "module.manifest.json";
    public const string RulesFileName = "module.rules.json";
    public const string ScenariosFileName = "scenarios.json";
    public const string CodeFolder = "code/";
    public const string AdapterFileName = "adapter.json";
    public const string SchemaFile = "module-project.v1.schema.json";
    public const string SchemaId = "urn:wellsiteautopilot:module-project:v1";

    public const int MaximumEntries = 10_000;
    public const long MaximumProjectBytes = LogicModulePackageReader.MaximumPackageBytes;
    public const int MaximumProjectFileBytes = 64 * 1024;
    public const int MaximumManifestBytes = 1024 * 1024;
    // Indentation does not count against the definition's own limit: the definition is compacted before it is checked.
    public const int MaximumRulesFileBytes = 8 * RulesDefinition.MaximumDecisionsDefinitionBytes;
    public const int MaximumScenariosFileBytes = 1024 * 1024;
    public const int MaximumAdapterFileBytes = 1024 * 1024;
    public const int MaximumKeyLength = 128;
    public const int MaximumDisplayNameLength = 200;
    public const int MaximumExternalSources = 64;

    private static readonly JsonSerializerOptions FileOptions = new(JsonSerializerDefaults.Web)
    {
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        NumberHandling = JsonNumberHandling.Strict,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter(allowIntegerValues: false) }
    };

    private static readonly JsonSerializerOptions Indented = new()
    {
        WriteIndented = true,
        NewLine = "\n",
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private static readonly JsonSerializerOptions Compact = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    /// <summary>The project's files, in a fixed order, as they should be on disk or in a download.</summary>
    public static IReadOnlyList<ModuleProjectEntry> Write(ModuleProject project)
    {
        ArgumentNullException.ThrowIfNull(project);
        var content = project.Content;
        var file = new ModuleProjectFile(CurrentFormat, project.Adapter, project.Definition,
            content.SourceHints is { Count: > 0 } hints ? hints : null);
        // The adapter stub sits beside the project file it belongs to, ahead of the module's own files.
        var entries = new List<ModuleProjectEntry> { new(ProjectFileName, Text(JsonSerializer.SerializeToNode(file, FileOptions))) };
        if (project.AdapterAssetTypes is { } types) entries.Add(WriteAdapterStub(new(project.Adapter, types)));
        entries.Add(new(ManifestFileName, Text(JsonSerializer.SerializeToNode(content.Manifest, LogicModuleManifestReader.SerializerOptions))));
        if (content.RulesJson is { } rules) entries.Add(new(RulesFileName, Text(JsonNode.Parse(rules))));
        if (content.ScenariosJson is { } scenarios) entries.Add(new(ScenariosFileName, Text(JsonNode.Parse(scenarios))));
        foreach (var code in project.CodeFiles.OrderBy(item => item.Path, StringComparer.Ordinal))
        {
            if (!IsCodePath(code.Path))
                throw new ArgumentException("Code files must have a safe path under " + CodeFolder + ".", nameof(project));
            entries.Add(code);
        }
        return entries;
    }

    /// <summary>
    /// Reads and checks a project. Problems with the project itself are <c>MODULE_PROJECT_INVALID</c> (or
    /// <c>MODULE_PROJECT_FORMAT_UNSUPPORTED</c> for a newer format); problems with its content keep the code the app uses
    /// for the same problem in a draft, with the file named in the message.
    /// </summary>
    public static async Task<ModuleProject> ReadAsync(IReadOnlyList<ModuleProjectEntry> entries,
        CancellationToken cancellationToken = default) => await ReadAsync(entries, readAdapterStub: true, cancellationToken);

    /// <summary>
    /// Reads a project as <see cref="ReadAsync(IReadOnlyList{ModuleProjectEntry}, CancellationToken)"/> does. With
    /// <paramref name="readAdapterStub"/> false the adapter stub is left unread (and not listed as ignored): an import checks
    /// against the adapter installed here, so a stub written by an older version of the app must not stop it.
    /// </summary>
    public static async Task<ModuleProject> ReadAsync(IReadOnlyList<ModuleProjectEntry> entries, bool readAdapterStub,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entries);
        if (entries.Count > MaximumEntries) throw Invalid("A project can hold at most 10,000 files.");
        var files = new Dictionary<string, ReadOnlyMemory<byte>>(StringComparer.Ordinal);
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        long total = 0;
        foreach (var entry in entries)
        {
            if (entry is null || !LogicModulePackageReader.IsSafeName(entry.Path) || entry.Path.EndsWith('/'))
                throw Invalid("The project has a file whose path is not a safe relative path.");
            if (!names.Add(entry.Path))
                throw Invalid("The project has two files named " + entry.Path + " (names are compared without letter case).");
            total += entry.Content.Length;
            if (total > MaximumProjectBytes) throw Invalid("The project is larger than 256 MB.");
            files[entry.Path] = entry.Content;
        }

        var file = ReadProjectFile(Require(files, ProjectFileName, MaximumProjectFileBytes));
        var adapterAssetTypes = readAdapterStub && Optional(files, AdapterFileName, MaximumAdapterFileBytes) is { } stubFile
            ? ReadAdapterStub(stubFile, file.Adapter) : null;
        var manifest = await ReadManifestAsync(Require(files, ManifestFileName, MaximumManifestBytes), file.Definition,
            cancellationToken);
        if (!string.Equals(manifest.RequiredAdapterKey, file.Adapter.Key, StringComparison.OrdinalIgnoreCase))
            throw Invalid($"{ManifestFileName} must name the project's adapter, \"{file.Adapter.Key}\", as its requiredAdapterKey.");

        var rules = Optional(files, RulesFileName, MaximumRulesFileBytes) is { } rulesFile ? Normalize(rulesFile, RulesFileName) : null;
        var scenarios = Optional(files, ScenariosFileName, MaximumScenariosFileBytes) is { } scenariosFile
            ? Normalize(scenariosFile, ScenariosFileName) : null;
        var content = new GuidedModuleDraftContent(manifest, file.SourceHints, rules, scenarios);

        ModuleProjectEntry[] code = [];
        if (file.Definition == ModuleProjectDefinitionKind.Rules)
        {
            // The same checks, in the same order, as saving a draft (GuidedModuleDraftService).
            Checked(ProjectFileName, () => GuidedSourceHints.Validate(content, file.Adapter.ExternalSources));
            Checked(RulesFileName, () => GuidedRulesDraft.Validate(content));
            await CheckedAsync(ManifestFileName, () => GuidedContractDraft.ValidateAsync(manifest, cancellationToken));
        }
        else
        {
            if (string.Equals(manifest.EntryPoint, GuidedContractDraft.UnsetEntryPoint, StringComparison.Ordinal))
                throw Invalid(ManifestFileName + ": a code project's manifest must name the entry point of its code.");
            if (rules is not null || scenarios is not null)
                throw Invalid($"A code project keeps its logic under {CodeFolder}; remove {RulesFileName} and {ScenariosFileName}, or make it a rules project.");
            if (file.SourceHints is { Count: > 0 })
                throw Invalid("External input sources apply to rules projects only.");
            code = files.Where(item => IsCodePath(item.Key)).OrderBy(item => item.Key, StringComparer.Ordinal)
                .Select(item => new ModuleProjectEntry(item.Key, item.Value)).ToArray();
            if (code.Length == 0) throw Invalid($"A code project needs its source files under {CodeFolder}.");
        }

        var used = new HashSet<string>(StringComparer.Ordinal)
            { ProjectFileName, AdapterFileName, ManifestFileName, RulesFileName, ScenariosFileName };
        var ignored = files.Keys
            .Where(path => !used.Contains(path) && !(file.Definition == ModuleProjectDefinitionKind.Code && IsCodePath(path)))
            .OrderBy(path => path, StringComparer.Ordinal).ToArray();
        return new ModuleProject(file.Adapter, file.Definition, content, code, ignored, adapterAssetTypes);
    }

    /// <summary>
    /// The generated adapter stub for an installed provider, as its own file. modules/authoring/adapters holds one per
    /// installed adapter; a download puts the same file in the project.
    /// </summary>
    public static ModuleProjectEntry WriteAdapterStub(ModuleProjectAdapterStub stub)
    {
        ArgumentNullException.ThrowIfNull(stub);
        return new(AdapterFileName, Text(JsonSerializer.SerializeToNode(stub, FileOptions)));
    }

    /// <summary>
    /// The project's inputs that an adapter with these read rules (one per asset type) cannot serve, in manifest order. An input
    /// is served when any asset type serves it: which asset type a role reads from is settled per asset when the module is
    /// configured. Each unserved input carries the reason code a live test in the app gives it on the first asset type. Inputs
    /// read from one of the adapter's external sources are not the adapter's to serve and are skipped, as in the app. Offline, the
    /// CLI passes the rules of the project's adapter stub; an import passes those of the adapter installed there.
    /// </summary>
    public static IReadOnlyList<ModuleProjectUnservedInput> UnservedInputs(ModuleProject project, IReadOnlyList<AdapterReadRule> rules)
    {
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(rules);
        if (rules.Count == 0) throw new ArgumentException("An adapter that can be authored against has at least one asset type.", nameof(rules));
        var manifest = project.Content.Manifest;
        var external = (project.Content.SourceHints ?? []).Select(hint => hint.InputId).ToHashSet(StringComparer.Ordinal);
        string? Reason(LogicDataRequirement input)
        {
            var reasons = rules.Select(rule => GuidedInputSupport.UnsupportedReason(manifest.RequiredAdapterKey, rule.AdapterKey, rule,
                rule.ResourceKind, input)).ToArray();
            return reasons.Any(reason => reason is null) ? null : reasons[0];
        }
        return [.. manifest.DataRequirements.Where(input => !external.Contains(input.Id))
            .Select(input => (input, reason: Reason(input)))
            .Where(item => item.reason is not null)
            .Select(item => new ModuleProjectUnservedInput(item.input.Id, item.input.Quantity, item.reason!))];
    }

    /// <summary>
    /// The installed provider a project can be imported against: the one with the project's adapter key, at a description
    /// version at least as new as the one the project was written against. An import still saves through the draft service,
    /// which checks the content again against what is installed.
    /// </summary>
    public static GuidedProviderOption RequireInstalled(ModuleProjectAdapter adapter, IReadOnlyList<GuidedProviderOption> installed)
    {
        ArgumentNullException.ThrowIfNull(adapter);
        ArgumentNullException.ThrowIfNull(installed);
        var provider = installed.FirstOrDefault(item => string.Equals(item.AdapterKey, adapter.Key, StringComparison.OrdinalIgnoreCase)) ??
            throw new WellSiteAutoPilotException("MODULE_PROJECT_ADAPTER_NOT_INSTALLED", FailureKind.Validation,
                $"This project was written for the {adapter.DisplayName} adapter ({adapter.Key}), which is not installed here.");
        if (adapter.DescriptionVersion > provider.DescriptionVersion)
            throw new WellSiteAutoPilotException("MODULE_PROJECT_ADAPTER_NEWER", FailureKind.Validation,
                $"This project was written against version {adapter.DescriptionVersion} of the {provider.DisplayName} adapter's " +
                $"description, and this installation has version {provider.DescriptionVersion}. Update the adapter, then import it again.");
        return provider;
    }

    /// <summary>The published JSON Schema (2020-12) of wsa-project.json, built from the same limits the reader enforces.</summary>
    public static JsonObject Schema()
    {
        static JsonObject NonEmpty(int maximum) => new() { ["type"] = "string", ["minLength"] = 1, ["maxLength"] = maximum };
        static JsonObject Pair(string first, string second, int maximum) => new()
        {
            ["type"] = "object",
            ["properties"] = new JsonObject { [first] = NonEmpty(maximum), [second] = NonEmpty(maximum) },
            ["required"] = new JsonArray(first, second),
            ["additionalProperties"] = false
        };

        return new JsonObject
        {
            ["$schema"] = "https://json-schema.org/draft/2020-12/schema",
            ["$id"] = SchemaId,
            ["$comment"] = "Generated from ModuleProjectFormat by RulesContract. Do not edit; run: " + RulesContract.RegenerateCommand + ".",
            ["title"] = "Module project",
            ["description"] = "wsa-project.json, the file that makes a folder a module project. Beside it: " + ManifestFileName + " (required), " +
                              RulesFileName + " and " + ScenariosFileName + " for a rules project, and source files under " + CodeFolder +
                              " for a code project. " + AdapterFileName + ", the generated adapter stub, is optional. Other files are not read.",
            ["type"] = "object",
            ["properties"] = new JsonObject
            {
                ["projectFormat"] = new JsonObject { ["type"] = "integer", ["enum"] = new JsonArray(CurrentFormat) },
                ["adapter"] = new JsonObject
                {
                    ["description"] = "The adapter the module was written against, as its descriptor described it then.",
                    ["type"] = "object",
                    ["properties"] = new JsonObject
                    {
                        ["key"] = NonEmpty(MaximumKeyLength),
                        ["descriptionVersion"] = new JsonObject { ["type"] = "integer", ["minimum"] = 1 },
                        ["displayName"] = NonEmpty(MaximumDisplayNameLength),
                        ["externalSources"] = new JsonObject
                        {
                            ["type"] = "array",
                            ["maxItems"] = MaximumExternalSources,
                            ["items"] = Pair("key", "displayName", MaximumDisplayNameLength)
                        }
                    },
                    ["required"] = new JsonArray("key", "descriptionVersion", "displayName", "externalSources"),
                    ["additionalProperties"] = false
                },
                ["definition"] = new JsonObject
                {
                    ["enum"] = new JsonArray(Enum.GetNames<ModuleProjectDefinitionKind>().Select(name => (JsonNode)name).ToArray())
                },
                ["sourceHints"] = new JsonObject
                {
                    ["description"] = "Inputs a rules project reads from one of the adapter's external sources instead of the adapter itself.",
                    ["type"] = "array",
                    ["maxItems"] = GuidedSourceHints.MaximumHints,
                    ["items"] = Pair("inputId", "externalSource", MaximumDisplayNameLength)
                }
            },
            ["required"] = new JsonArray("projectFormat", "adapter", "definition"),
            ["additionalProperties"] = false
        };
    }

    private static ModuleProjectFile ReadProjectFile(ReadOnlyMemory<byte> bytes)
    {
        ModuleProjectFile? file;
        try
        {
            using var document = JsonDocument.Parse(WithoutBom(bytes));
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object) throw Invalid(ProjectFileName + " must be a JSON object.");
            if (!root.TryGetProperty("projectFormat", out var format) || format.ValueKind != JsonValueKind.Number ||
                !format.TryGetInt32(out var version) || version < 1)
                throw Invalid(ProjectFileName + " needs a projectFormat number.");
            if (version > CurrentFormat)
                throw new WellSiteAutoPilotException("MODULE_PROJECT_FORMAT_UNSUPPORTED", FailureKind.Validation,
                    $"This project uses project format {version}, and this version of WellSite AutoPilot reads format {CurrentFormat}. " +
                    "Update the app or the CLI, then try again.");
            Unique(root, ProjectFileName);
            file = root.Deserialize<ModuleProjectFile>(FileOptions);
        }
        catch (JsonException ex)
        {
            throw Invalid(Describe(ProjectFileName, ex), ex);
        }

        if (file is null) throw Invalid(ProjectFileName + " is empty.");
        var adapter = file.Adapter;
        if (!IsName(adapter.Key, MaximumKeyLength) || !IsName(adapter.DisplayName, MaximumDisplayNameLength))
            throw Invalid(ProjectFileName + " must give the adapter's key and name.");
        if (adapter.DescriptionVersion < 1) throw Invalid(ProjectFileName + " must give the adapter's description version, 1 or more.");
        if (adapter.ExternalSources.Count > MaximumExternalSources ||
            adapter.ExternalSources.Any(source => source is null || !IsName(source.Key, MaximumDisplayNameLength) ||
                !IsName(source.DisplayName, MaximumDisplayNameLength)) ||
            adapter.ExternalSources.Select(source => source.Key).Distinct(StringComparer.Ordinal).Count() != adapter.ExternalSources.Count)
            throw Invalid(ProjectFileName + " lists an external source without a key and name, or lists one twice.");
        if (!Enum.IsDefined(file.Definition)) throw Invalid(ProjectFileName + " must say whether the logic is Rules or Code.");
        return file;
    }

    private static void Unique(JsonElement root, string name)
    {
        try
        {
            LogicModuleManifestReader.ValidateUniqueFields(root);
        }
        catch (JsonException ex)
        {
            throw Invalid(name + " repeats a field.", ex);
        }
    }

    private static IReadOnlyList<ModuleProjectAssetType> ReadAdapterStub(ReadOnlyMemory<byte> bytes, ModuleProjectAdapter adapter)
    {
        ModuleProjectAdapterStub? stub;
        try
        {
            using var document = JsonDocument.Parse(WithoutBom(bytes));
            if (document.RootElement.ValueKind != JsonValueKind.Object) throw Invalid(AdapterFileName + " must be a JSON object.");
            Unique(document.RootElement, AdapterFileName);
            stub = document.RootElement.Deserialize<ModuleProjectAdapterStub>(FileOptions);
        }
        catch (JsonException ex)
        {
            throw Invalid(Describe(AdapterFileName, ex), ex);
        }

        if (stub?.Adapter is null) throw Invalid(AdapterFileName + " is empty.");
        // The stub is generated for one adapter description; a stub for another adapter or version would check the wrong reads.
        if (!string.Equals(stub.Adapter.Key, adapter.Key, StringComparison.OrdinalIgnoreCase) ||
            stub.Adapter.DescriptionVersion != adapter.DescriptionVersion)
            throw Invalid($"{AdapterFileName} describes {stub.Adapter.Key} (description version {stub.Adapter.DescriptionVersion}), " +
                          $"but {ProjectFileName} names {adapter.Key} (description version {adapter.DescriptionVersion}). " +
                          "Use the stub generated for the project's adapter.");
        if (stub.AssetTypes is not { Count: > 0 and <= AdapterDescriptionCheck.MaximumAssetTypes } types || types.Any(type => type is null))
            throw Invalid($"{AdapterFileName} must list between 1 and {AdapterDescriptionCheck.MaximumAssetTypes} asset types. " +
                          "Use the stub generated for the project's adapter.");
        static bool Named(string? name) => IsName(name, MaximumDisplayNameLength);
        if (!types.All(StubAssetTypeIsWhole) ||
            types.Select(type => type.ResourceKind).Distinct(StringComparer.Ordinal).Count() != types.Count)
            throw Invalid(AdapterFileName + " lists an asset type, class or read without a name, or an asset type or class twice.");
        return types;

        static bool StubAssetTypeIsWhole(ModuleProjectAssetType type)
        {
            if (!Named(type.ResourceKind) || type.Noun is null || !Named(type.Noun.Singular) || !Named(type.Noun.Plural) ||
                type.Reads is not { } reads) return false;
            var classes = new HashSet<string>(StringComparer.Ordinal);
            if (type.Classification is { } classification)
            {
                if (!Named(classification.AttributeKey) || !Named(classification.Label) || classification.Classes is not { Count: > 0 } known ||
                    !known.All(item => item is not null && Named(item.Key) && Named(item.DisplayName)))
                    return false;
                classes.UnionWith(known.Select(item => item.Key));
                if (classes.Count != known.Count) return false;
            }
            return reads.CurrentQuantities is not null && reads.HistoryQuantities is not null &&
                   reads.WellTestQuantities is not null && reads.StructuredCurrentReads is not null &&
                   reads.DailyQuantities is not null && reads.AlarmQuantities is not null && reads.QuantityNames is not null &&
                   reads.CurrentQuantities.All(Named) && reads.HistoryQuantities.All(Named) && reads.WellTestQuantities.All(Named) &&
                   reads.DailyQuantities.All(Named) && reads.AlarmQuantities.All(Named) &&
                   (reads.AttributeQuantities ?? []).All(Named) &&
                   // A reading family must be a pattern the app itself can check, or the CLI would judge names differently.
                   reads.QuantityNames.All(name => name is not null && Named(name.Capability) && AdapterQuantityNames.IsValidPattern(name.Pattern)) &&
                   reads.StructuredCurrentReads.All(read => read is not null && Named(read.Quantity) && Named(read.Capability) && Named(read.SchemaId)) &&
                   // Applicability names classes of the asset type's own classification, so a type without one lists none.
                   (reads.Applicability ?? []).All(item => item is not null && Named(item.Capability) && Named(item.Quantity) &&
                       item.Classes is { Count: > 0 } && item.Classes.All(classes.Contains));
        }
    }

    private static async Task<LogicModuleManifest> ReadManifestAsync(ReadOnlyMemory<byte> bytes, ModuleProjectDefinitionKind kind,
        CancellationToken cancellationToken)
    {
        try
        {
            using var stream = new MemoryStream(WithoutBom(bytes).ToArray(), writable: false);
            // A rules project is a draft, saved while it is being built; a code project is a module that can be packed.
            return kind == ModuleProjectDefinitionKind.Rules
                ? await LogicModuleManifestReader.ReadDraftAsync(stream, cancellationToken)
                : await LogicModuleManifestReader.ReadAsync(stream, cancellationToken);
        }
        catch (JsonException ex)
        {
            throw Invalid(Describe(ManifestFileName, ex), ex);
        }
        catch (WellSiteAutoPilotException ex)
        {
            throw InFile(ManifestFileName, ex);
        }
    }

    // A definition or scenario list is checked in its compact form, so indentation never decides whether it fits.
    private static string Normalize(ReadOnlyMemory<byte> bytes, string name)
    {
        try
        {
            var node = JsonNode.Parse(WithoutBom(bytes).Span) ?? throw Invalid(name + " is empty.");
            return node.ToJsonString(Compact);
        }
        catch (JsonException ex)
        {
            throw Invalid(Describe(name, ex), ex);
        }
        catch (ArgumentException ex)
        {
            throw Invalid(name + " repeats a property name.", ex);
        }
    }

    private static void Checked(string name, Action check)
    {
        try
        {
            check();
        }
        catch (WellSiteAutoPilotException ex)
        {
            // The rules check also judges the scenario list; name the file the problem is in.
            throw InFile(ex.Code == "GUIDED_SCENARIOS_INVALID" ? ScenariosFileName : name, ex);
        }
    }

    private static async Task CheckedAsync(string name, Func<Task> check)
    {
        try
        {
            await check();
        }
        catch (WellSiteAutoPilotException ex)
        {
            throw InFile(name, ex);
        }
    }

    private static ReadOnlyMemory<byte> Require(Dictionary<string, ReadOnlyMemory<byte>> files, string name, int maximum) =>
        Optional(files, name, maximum) ?? throw Invalid("The project has no " + name + ".");

    private static ReadOnlyMemory<byte>? Optional(Dictionary<string, ReadOnlyMemory<byte>> files, string name, int maximum)
    {
        if (!files.TryGetValue(name, out var bytes)) return null;
        if (bytes.Length > maximum) throw Invalid($"{name} is larger than {maximum / 1024} KB.");
        return bytes;
    }

    private static ReadOnlyMemory<byte> WithoutBom(ReadOnlyMemory<byte> bytes) =>
        bytes.Span.StartsWith("\uFEFF"u8) ? bytes[3..] : bytes;

    private static ReadOnlyMemory<byte> Text(JsonNode? node) =>
        Encoding.UTF8.GetBytes((node ?? throw new ArgumentException("A project file cannot be empty.")).ToJsonString(Indented) + "\n");

    private static bool IsCodePath(string path) =>
        path.StartsWith(CodeFolder, StringComparison.Ordinal) && path.Length > CodeFolder.Length && !path.EndsWith('/') &&
        LogicModulePackageReader.IsSafeName(path);

    private static bool IsName(string? value, int maximum) =>
        !string.IsNullOrWhiteSpace(value) && value.Length <= maximum && !value.Any(char.IsControl);

    // The serializer's own messages name internal types, so only the place is passed on.
    private static string Describe(string name, JsonException ex)
    {
        if (ex.Path is { Length: > 1 } path)
            return $"{name} is not valid at {path[(path.StartsWith("$.", StringComparison.Ordinal) ? 2 : 1)..]}.";
        if (ex.LineNumber is { } line) return $"{name} is not valid JSON (line {line + 1}).";
        return $"{name}: {ex.Message}";
    }

    private static WellSiteAutoPilotException InFile(string name, WellSiteAutoPilotException ex) =>
        new(ex.Code, ex.Kind, name + ": " + ex.SafeDetail, ex.Retryable, ex);

    private static WellSiteAutoPilotException Invalid(string detail, Exception? inner = null) =>
        new("MODULE_PROJECT_INVALID", FailureKind.Validation, detail, innerException: inner);
}
