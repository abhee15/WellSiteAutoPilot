using WellSiteAutoPilot.Application.Logic;
using WellSiteAutoPilot.ModuleBuild;

/// <summary>The code builder the server uses, shared by the checks so the compiler's one-at-a-time gate is one too.</summary>
internal static class CodeBuild
{
    public static GuidedModuleCodeBuilder Builder { get; } = new(new RoslynModuleCompiler());
}
