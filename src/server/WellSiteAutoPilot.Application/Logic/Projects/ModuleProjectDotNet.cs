using System.Text;
using WellSiteAutoPilot.Application.Logic.Rules;
using WellSiteAutoPilot.Failures;
using WellSiteAutoPilot.ModuleSdk.Rules;

namespace WellSiteAutoPilot.Application.Logic.Projects;

/// <summary>
/// A rules draft written as a .NET code project (ADR-013): the same module, for an author who carries it on in code. The
/// project builds a class library whose module runs the draft's rules through the module SDK's rules host, with each formula
/// written as C#; its manifest is the one the rules package runs under, pointed at that class and at the SDK that hands a
/// code module its declared inputs the way the rules engine gets them. Only a draft that could be submitted can be written:
/// the same checks run first. A code project is not a draft: it is packed with the module SDK's CLI and uploaded as a module.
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

    private static ModuleProjectEntry Text(string path, string content) =>
        new(ModuleProjectFormat.CodeFolder + path, Encoding.UTF8.GetBytes(content));

    private static string Later(string first, string second) =>
        LogicModuleSemanticVersion.TryParse(first, out var one) && LogicModuleSemanticVersion.TryParse(second, out var two) &&
        one!.CompareTo(two) >= 0 ? first : second;

    private static string Readme(string displayName, string projectFile) =>
        $"""
         # {displayName}

         This module was written from its rules in WellSite AutoPilot. `LogicModule.cs` holds the module: its inputs, settings,
         checks, calculations and rules, run by the module SDK's rules host the same way the app runs rules. `Formulas.cs` holds
         every formula as C#. Change either as you like; the app does not read this folder back.

         `sdk/WellSiteAutoPilot.ModuleSdk.dll` is the module SDK the app had when it wrote the project. The project compiles
         against it and leaves it out of the build output, because the worker always runs a module with its own copy.

         ## Build and package

         With the .NET SDK installed, from the project folder (the one that holds `module.manifest.json`):

         ```sh
         dotnet build code/{projectFile}
         dotnet publish code/{projectFile} -c Release -o payload
         ```

         Then pack the payload with the WellSite AutoPilot CLI, from a checkout of the repository:

         ```sh
         dotnet run --project tools/WellSiteAutoPilot.Cli -- module pack <project>/module.manifest.json <project>/payload <module>.wsamodule
         ```

         Upload the `.wsamodule` under Logic modules. A code project cannot be imported as a draft, and there is no offline
         test run. Change the version in `module.manifest.json` before packing a changed module, because a published version
         never changes.

         """;
}
