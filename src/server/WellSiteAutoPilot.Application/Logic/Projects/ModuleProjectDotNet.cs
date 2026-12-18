using System.Text;
using WellSiteAutoPilot.Application.Logic.Rules;
using WellSiteAutoPilot.Domain.Logic;
using WellSiteAutoPilot.Failures;
using WellSiteAutoPilot.ModuleSdk.Rules;

namespace WellSiteAutoPilot.Application.Logic.Projects;

/// <summary>
/// A rules draft written as a .NET code project (ADR-013): the same module, for an author who carries it on in code. The
/// project builds a class library whose module runs the draft's rules through the module SDK's rules host, with each formula
/// written as C#; its manifest is the one the rules package runs under, pointed at that class and at the SDK that hands a
/// code module its declared inputs the way the rules engine gets them. Only a draft that could be submitted can be written:
/// the same checks run first. Importing the project makes a code draft, which the app builds from its source
/// (<see cref="GuidedModuleCodeBuilder"/>); a code draft downloads as its project again (<see cref="FromCodeDraft"/>).
/// </summary>
public static class ModuleProjectDotNet
{
    public const string ReadmeFileName = "README.md";

    private static readonly Lazy<byte[]> SdkAssembly = new(() =>
    {
        var location = typeof(RulesRuntime).Assembly.Location;
        if (string.IsNullOrEmpty(location))
            throw new InvalidOperationException("The module SDK assembly has no file to copy into a .NET project.");
        return File.ReadAllBytes(location);
    });

    /// <summary>The draft as a code project for its pinned provider, with the provider's generated adapter stub.</summary>
    public static async Task<ModuleProject> FromDraftAsync(GuidedModuleDraftContent content, GuidedProviderOption provider,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(content);
        ArgumentNullException.ThrowIfNull(provider);
        if (content.RulesJson is not { } json)
            throw new WellSiteAutoPilotException("GUIDED_RULES_MISSING", FailureKind.Validation, "This draft has no rules to write as code.");
        RulesDefinition definition;
        try
        {
            definition = RulesDefinition.Parse(json);
        }
        catch (RuleExpressionException ex)
        {
            throw new WellSiteAutoPilotException(ex.Code, FailureKind.Validation, ex.Message);
        }

        var executable = await RulesPackageBuilder.ExecutableManifestAsync(content.Manifest, definition, cancellationToken);
        var @namespace = RulesCSharpModule.NamespaceOf(executable.ModuleId);
        var manifest = executable with
        {
            EntryPoint = @namespace + "." + RulesCSharpModule.ModuleClass,
            MinimumSdkVersion = Later(executable.MinimumSdkVersion, OptionalInputs.DeclaredInputsSdkVersion)
        };

        var code = RulesCSharpModule.Write(executable, definition)
            .Select(file => Text(file.Path, file.Content))
            .Append(Text(ReadmeFileName, Readme(manifest.DisplayName, RulesCSharpModule.ProjectFileOf(manifest.ModuleId))))
            .Append(new ModuleProjectEntry(ModuleProjectFormat.CodeFolder + RulesCSharpModule.SdkReferencePath, SdkAssembly.Value))
            .ToArray();
        return new(ModuleProjectAdapter.From(provider), ModuleProjectDefinitionKind.Code, new GuidedModuleDraftContent(manifest), code, [],
            ModuleProjectAdapterStub.From(provider).AssetTypes);
    }

    /// <summary>
    /// The project a code draft downloads as: its manifest and source as imported, and, for a .NET project whose project file
    /// references it, the module SDK the app builds against, where the project expects it.
    /// </summary>
    public static ModuleProject FromCodeDraft(GuidedModuleDraftContent content, GuidedModuleCode code, GuidedProviderOption provider)
    {
        ArgumentNullException.ThrowIfNull(content);
        ArgumentNullException.ThrowIfNull(code);
        ArgumentNullException.ThrowIfNull(provider);
        var files = code.ToProject(ModuleProjectFormat.CodeFolder).Select(file => new ModuleProjectEntry(file.Path, file.Content));
        // The SDK was left out on import; it goes back where the project file's reference looks for it.
        var project = content.Manifest.Runtime == LogicRuntimeKind.DotNet
            ? code.Files.FirstOrDefault(file => file.Path.EndsWith(GuidedModuleCode.ProjectFileExtension, StringComparison.OrdinalIgnoreCase) &&
                                                file.Text.Contains(RulesCSharpModule.SdkReferencePath, StringComparison.Ordinal))
            : null;
        if (project is not null)
        {
            var folder = project.Path.Contains('/') ? project.Path[..(project.Path.LastIndexOf('/') + 1)] : "";
            files = files.Append(new ModuleProjectEntry(ModuleProjectFormat.CodeFolder + folder + RulesCSharpModule.SdkReferencePath,
                SdkAssembly.Value));
        }
        return new(ModuleProjectAdapter.From(provider), ModuleProjectDefinitionKind.Code, content with { Code = null },
            files.ToArray(), [], ModuleProjectAdapterStub.From(provider).AssetTypes);
    }

    private static ModuleProjectEntry Text(string path, string content) =>
        new(ModuleProjectFormat.CodeFolder + path, Encoding.UTF8.GetBytes(content));

    /// <summary>The later of two SDK versions, or the second when the first is not a version.</summary>
    internal static string Later(string first, string second) =>
        LogicModuleSemanticVersion.TryParse(first, out var one) && LogicModuleSemanticVersion.TryParse(second, out var two) &&
        one!.CompareTo(two) >= 0 ? first : second;

    private static string Readme(string displayName, string projectFile) =>
        $"""
         # {displayName}

         This module was written from its rules in WellSite AutoPilot. `LogicModule.cs` holds the module: its inputs, settings,
         checks, calculations and rules, run by the module SDK's rules host the same way the app runs rules. `Formulas.cs` holds
         every formula as C#. Change either as you like.

         `sdk/WellSiteAutoPilot.ModuleSdk.dll` is the module SDK the app had when it wrote the project. The project compiles
         against it and leaves it out of the build output, because the worker always runs a module with its own copy.

         ## Check that it builds

         With the .NET SDK installed, from the project folder (the one that holds `module.manifest.json`):

         ```sh
         dotnet build code/{projectFile}
         ```

         There is no offline test run; testing against a well stays in the app for rules.

         ## Bring it back

         Zip the project folder and import it under Authoring. That makes a code draft, private to you, which the app builds
         from this source with the C# compiler and submits for review. The project builds against .NET and the module SDK only:
         a package or project reference, targets, or unsafe code are refused on import. A module that needs more is published
         and packed with the WellSite AutoPilot CLI (`module pack`) and uploaded under Logic modules instead.

         A published version never changes, so before bringing back a changed module, raise the version in both
         `module.manifest.json` and the module identity at the start of `Shape` in `LogicModule.cs`.

         """;
}
