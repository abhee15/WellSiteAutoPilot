using System.Reflection;
using System.Runtime.Loader;
using System.Text.Json;
using System.Xml.Linq;
using Weatherford.ForeSiteWellInputCheck;
using WellSiteAutoPilot.Application.Logic;
using WellSiteAutoPilot.Application.Logic.Rules;
using WellSiteAutoPilot.Domain.Logic;
using WellSiteAutoPilot.Failures;
using WellSiteAutoPilot.ModuleSdk;

// With no project, the kit's .NET starter runs. With --project, the module of a built project folder runs, such as one
// downloaded from Authoring: its manifest's entry type is loaded from the project's build output, with this runner's copy of
// the module SDK, the way the worker runs a module with its own copy.
var arguments = args.ToList();
string? project = null;
var projectAt = arguments.IndexOf("--project");
if (projectAt >= 0)
{
    project = projectAt + 1 < arguments.Count ? arguments[projectAt + 1] : null;
    arguments.RemoveRange(projectAt, project is null ? 1 : 2);
    if (project is null) arguments.Clear();
}
if (arguments.Count is < 1 or > 2)
{
    Console.Error.WriteLine("Usage: dotnet run --project OfflineRunner -- <fixture.json> [reviewed-manifest.json] [--project <project-folder>]");
    return 2;
}

try
{
    if (new FileInfo(arguments[0]).Length > 262144) throw new InvalidDataException("Fixture exceeds 256 KiB.");
    var options = new JsonSerializerOptions(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = false,
        NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.Strict,
        RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true
    };
    using var document = JsonDocument.Parse(await File.ReadAllTextAsync(arguments[0]));
    var envelope = document.RootElement;
    if (envelope.GetProperty("contractVersion").GetInt32() != 1)
        throw new InvalidDataException("Only contractVersion 1 is supported.");
    var rawContext = envelope.GetProperty("context");
    var context = rawContext.Deserialize<LogicModuleExecutionContext>(options)
        ?? throw new InvalidDataException("Context is required.");
    var manifestPath = arguments.Count == 2 ? arguments[1]
        : project is not null ? Path.Combine(project, "module.manifest.json")
        : Path.Combine(AppContext.BaseDirectory, "manifest.json");
    LogicModuleManifest manifest;
    await using (var manifestStream = File.OpenRead(manifestPath))
        manifest = await LogicModuleManifestReader.ReadAsync(manifestStream);
    var module = project is null ? new EntryPoint() : ProjectModule.Load(project, manifest);
    var result = await module.ExecuteAsync(context);
    // A trusted offline module has no side effects. Admit outputs only after the same reviewed input policy used by the
    // production worker succeeds.
    if (result.FailureCode is null)
    {
        if (manifest.ModuleId != context.ModuleIdentity.ModuleId || manifest.Version != context.ModuleIdentity.Version)
            throw new InvalidDataException("The reviewed manifest does not match the context identity.");
        try
        {
            foreach (var input in context.Inputs)
            {
                var requirement = manifest.DataRequirements.Single(r => r.Id == input.RequirementId);
                LogicModuleInputValidation.Validate(input, requirement, context.EvaluationTimeUtc);
            }
        }
        catch (WellSiteAutoPilotException failure)
        {
            result = new LogicModuleExecutionResult(failure.Code, [], [], [], new Dictionary<string, string>()) { FailureCode = failure.Code };
        }
    }
    // Keep original observations: SDK engineering results intentionally omit time/quality.
    Console.WriteLine(JsonSerializer.Serialize(new
    {
        contractVersion = 1, mode = "OfflineShadow", context = rawContext, result
    }, options));
    return result.FailureCode is null ? 0 : 2;
}
catch (Exception error) when (error is InvalidDataException or IOException or UnauthorizedAccessException or
    JsonException or WellSiteAutoPilotException or KeyNotFoundException or InvalidOperationException or FormatException or
    BadImageFormatException or System.Xml.XmlException)
{
    Console.Error.WriteLine($"Invalid offline fixture or project: {error.GetType().Name}");
    return 2;
}

/// <summary>The module a built project folder holds: the manifest's entry type from the project's build output.</summary>
internal static class ProjectModule
{
    private static readonly string[] Configurations = ["Release", "Debug"];

    public static ILogicModuleV1 Load(string project, LogicModuleManifest manifest)
    {
        if (manifest.Runtime != LogicRuntimeKind.DotNet) throw new InvalidDataException("The project is not a .NET module.");
        var code = Path.Combine(project, "code");
        var projectFiles = Directory.GetFiles(code, "*.csproj", SearchOption.AllDirectories)
            .Where(path => !Path.GetRelativePath(code, path).Split(Path.DirectorySeparatorChar).Any(part => part is "bin" or "obj"))
            .ToArray();
        if (projectFiles.Length != 1) throw new InvalidDataException("A .NET project folder has exactly one .csproj under code.");
        var projectFile = projectFiles[0];
        var assemblyName = XDocument.Load(projectFile).Descendants("AssemblyName").LastOrDefault()?.Value.Trim() is { Length: > 0 } named
            ? named
            : Path.GetFileNameWithoutExtension(projectFile);
        // The build the author made last, Release or Debug, for the framework the module SDK targets.
        var assembly = Configurations
            .Select(configuration => new FileInfo(Path.Combine(Path.GetDirectoryName(projectFile)!, "bin", configuration,
                RulesCSharpModule.TargetFramework, assemblyName + ".dll")))
            .Where(file => file.Exists).OrderByDescending(file => file.LastWriteTimeUtc).FirstOrDefault()
            ?? throw new InvalidDataException($"Build the project first: dotnet build {Path.GetRelativePath(project, projectFile)}.");
        var loaded = new ModuleLoadContext(assembly.FullName).LoadFromAssemblyPath(assembly.FullName);
        var type = loaded.GetType(manifest.EntryPoint)
            ?? throw new InvalidDataException($"The build has no {manifest.EntryPoint}, which the manifest names.");
        return Activator.CreateInstance(type) as ILogicModuleV1
            ?? throw new InvalidDataException($"{manifest.EntryPoint} is not a logic module.");
    }

    // The module's own dependencies from its build output; the module SDK and the framework from this runner.
    private sealed class ModuleLoadContext(string path) : AssemblyLoadContext(isCollectible: false)
    {
        private readonly AssemblyDependencyResolver resolver = new(path);

        protected override Assembly? Load(AssemblyName name)
        {
            if (name.Name == typeof(ILogicModuleV1).Assembly.GetName().Name) return null;
            return resolver.ResolveAssemblyToPath(name) is { } resolved ? LoadFromAssemblyPath(resolved) : null;
        }
    }
}
