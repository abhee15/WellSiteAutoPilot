using System.Text;
using WellSiteAutoPilot.Application.Logic.Rules;
using WellSiteAutoPilot.Domain.Logic;
using WellSiteAutoPilot.Failures;
using WellSiteAutoPilot.ModuleSdk.Rules;

namespace WellSiteAutoPilot.Application.Logic.Projects;

/// <summary>
/// A rules draft written as a Python code project (ADR-013): the same module, for an author who carries it on in Python. The
/// project's module runs the draft's rules through the rules host of the offline kit's runtime (<c>wsa_rules.py</c>, which the
/// project carries), with each formula written as Python; its manifest is the one the rules package runs under, pointed at
/// <c>logic_module:execute</c>. Only a draft that could be submitted can be written: the same checks run first. Importing the
/// project makes a code draft like any other Python project; a code draft downloads as its project again
/// (<see cref="ModuleProjectDotNet.FromCodeDraft"/>).
/// </summary>
public static class ModuleProjectPython
{
    public const string ReadmeFileName = "README.md";

    /// <summary>The draft as a Python code project for its pinned provider, with the provider's generated adapter stub.</summary>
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
        var manifest = executable with
        {
            Runtime = LogicRuntimeKind.Python,
            EntryPoint = RulesPythonModule.EntryPoint,
            MinimumSdkVersion = ModuleProjectDotNet.Later(executable.MinimumSdkVersion, RulesPythonModule.RuntimeSdkVersion)
        };
        LogicModuleManifestValidator.Validate(manifest);

        var code = RulesPythonModule.Write(executable, definition)
            .Select(file => Text(file.Path, file.Content))
            .Append(Text(ReadmeFileName, Readme(manifest.DisplayName)))
            .ToArray();
        return new(ModuleProjectAdapter.From(provider), ModuleProjectDefinitionKind.Code, new GuidedModuleDraftContent(manifest), code, [],
            ModuleProjectAdapterStub.From(provider).AssetTypes);
    }

    private static ModuleProjectEntry Text(string path, string content) =>
        new(ModuleProjectFormat.CodeFolder + path, Encoding.UTF8.GetBytes(content));

    private static string Readme(string displayName) =>
        $"""
         # {displayName}

         This module was written from its rules in WellSite AutoPilot. `logic_module.py` holds the module: its inputs, settings,
         checks, calculations and rules, run by the rules host in `wsa_rules.py` the same way the app runs rules.
         `logic_formulas.py` holds every formula as Python. Change either as you like.

         `wsa_rules.py` is the rules runtime the app had when it wrote the project: a port of the module SDK's rules runtime,
         standard library only. Its numbers are `Num`, decimals that work every operation out the way the app does, so a result
         matches the app's to the last digit. Write a number as `Num("1.5")`, never as a float.

         ## Run it

         With Python 3.10 or later, from the `code` folder:

         ```python
         import logic_module, wsa_rules

         context = wsa_rules.loads(open("context.json", encoding="utf-8").read())
         print(wsa_rules.dumps(logic_module.execute(context), indent=2))
         ```

         The context is the execution context of the module contract (`moduleIdentity`, `evaluationTimeUtc`, `parametersJson`,
         `assets`, `inputs`, `previousState`). There is no offline test run against a well; testing stays in the app for rules.

         ## Bring it back

         Zip the project folder and import it under Authoring. That makes a code draft, private to you, which you can submit
         for review. Keep `wsa_rules.py` in the `code` folder: the module imports it.

         A published version never changes, so before bringing back a changed module, raise the version in both
         `module.manifest.json` and the module identity at the start of `SHAPE` in `logic_module.py`.

         """;
}
