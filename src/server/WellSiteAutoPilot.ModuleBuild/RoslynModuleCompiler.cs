using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using Basic.Reference.Assemblies;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Text;
using WellSiteAutoPilot.Application.Logic;
using WellSiteAutoPilot.Application.Logic.Rules;
using WellSiteAutoPilot.Failures;
using WellSiteAutoPilot.ModuleSdk;

namespace WellSiteAutoPilot.ModuleBuild;

/// <summary>
/// Compiles a .NET code draft with the C# compiler, in process, as the project file describes it. Nothing the draft holds
/// runs: the project file is read rather than evaluated (<see cref="ModuleCodeProject"/>), no analyzer, source generator or
/// package is loaded, and the compilation references the framework's reference assemblies and the module SDK only. The
/// output is deterministic, so the same source always gives the same bytes. Builds run one at a time and stop after
/// <see cref="TimeLimit"/>, so one draft can't hold the server.
/// </summary>
public sealed class RoslynModuleCompiler : IModuleCodeCompiler, IDisposable
{
    /// <summary>The framework the reference assemblies describe. It must be the one the module SDK targets.</summary>
    public const string ReferenceFramework = "net10.0";

    public static readonly TimeSpan TimeLimit = TimeSpan.FromSeconds(30);

    private const int ReportedErrors = 5;

    /// <summary>The usings an SDK project with ImplicitUsings gets.</summary>
    private static readonly string[] ImplicitNamespaces =
    [
        "System", "System.Collections.Generic", "System.IO", "System.Linq", "System.Net.Http", "System.Threading",
        "System.Threading.Tasks"
    ];

    /// <summary>The symbols MSBuild defines for a Release build of a net10.0 library.</summary>
    private static readonly string[] PreprocessorSymbols =
    [
        "TRACE", "RELEASE", "NET", "NET10_0", "NETCOREAPP", "NET5_0_OR_GREATER", "NET6_0_OR_GREATER", "NET7_0_OR_GREATER",
        "NET8_0_OR_GREATER", "NET9_0_OR_GREATER", "NET10_0_OR_GREATER", "NETCOREAPP1_0_OR_GREATER", "NETCOREAPP1_1_OR_GREATER",
        "NETCOREAPP2_0_OR_GREATER", "NETCOREAPP2_1_OR_GREATER", "NETCOREAPP2_2_OR_GREATER", "NETCOREAPP3_0_OR_GREATER",
        "NETCOREAPP3_1_OR_GREATER"
    ];

    /// <summary>Warnings MSBuild turns off for every C# project.</summary>
    private static readonly string[] DefaultNoWarn = ["CS1701", "CS1702"];

    private static readonly Lazy<ImmutableArray<MetadataReference>> References = new(LoadReferences);

    private readonly SemaphoreSlim gate = new(1, 1);

    public async Task<CompiledModuleAssembly> CompileAsync(IReadOnlyList<GuidedModuleCodeFile> files,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(files);
        var projectFile = files.SingleOrDefault(file => file.Path.EndsWith(GuidedModuleCode.ProjectFileExtension, StringComparison.OrdinalIgnoreCase))
            ?? throw new WellSiteAutoPilotException("MODULE_CODE_PROJECT_UNSUPPORTED", FailureKind.Validation,
                $"A .NET module needs exactly one {GuidedModuleCode.ProjectFileExtension} file.");
        var project = ModuleCodeProject.Read(projectFile.Path, projectFile.Text, ReferenceFramework);
        var folder = projectFile.Path.Contains('/') ? projectFile.Path[..(projectFile.Path.LastIndexOf('/') + 1)] : "";
        // Like an SDK project, compile every .cs file beside the project file and below it.
        var sources = files
            .Where(file => file.Path.StartsWith(folder, StringComparison.Ordinal) && file.Path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
            .OrderBy(file => file.Path, StringComparer.Ordinal)
            .ToArray();
        if (sources.Length == 0)
            throw Failed($"{projectFile.Path} has no C# files beside it or below it to build.");

        await gate.WaitAsync(cancellationToken);
        try
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            limit.CancelAfter(TimeLimit);
            try
            {
                var bytes = await Task.Run(() => Emit(project, sources, limit.Token), limit.Token);
                return new CompiledModuleAssembly(project.AssemblyName + ".dll", bytes);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                throw Failed($"The build took longer than {TimeLimit.TotalSeconds:0} seconds and was stopped.");
            }
        }
        finally
        {
            gate.Release();
        }
    }

    public void Dispose() => gate.Dispose();

    private static byte[] Emit(ModuleCodeProject project, GuidedModuleCodeFile[] sources, CancellationToken cancellationToken)
    {
        var parseOptions = new CSharpParseOptions(project.LanguageVersion, DocumentationMode.None, SourceCodeKind.Regular, PreprocessorSymbols);
        var trees = sources
            .Select(file => CSharpSyntaxTree.ParseText(SourceText.From(file.Text, Encoding.UTF8), parseOptions, file.Path, cancellationToken))
            .Append(CSharpSyntaxTree.ParseText(SourceText.From(Generated(project), Encoding.UTF8), parseOptions, "obj/" + project.AssemblyName + ".g.cs",
                cancellationToken))
            .ToArray();
        var diagnostics = DefaultNoWarn.Concat(project.NoWarn)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToDictionary(id => id, _ => ReportDiagnostic.Suppress, StringComparer.OrdinalIgnoreCase);
        var options = new CSharpCompilationOptions(
            OutputKind.DynamicallyLinkedLibrary,
            optimizationLevel: OptimizationLevel.Release,
            deterministic: true,
            nullableContextOptions: project.Nullable,
            generalDiagnosticOption: project.TreatWarningsAsErrors ? ReportDiagnostic.Error : ReportDiagnostic.Default,
            warningLevel: project.WarningLevel,
            specificDiagnosticOptions: diagnostics);
        var compilation = CSharpCompilation.Create(project.AssemblyName, trees, References.Value, options);

        using var output = new MemoryStream();
        var result = compilation.Emit(output, cancellationToken: cancellationToken);
        if (result.Success) return output.ToArray();

        var errors = result.Diagnostics
            .Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error)
            .OrderBy(diagnostic => diagnostic.Location.SourceTree?.FilePath, StringComparer.Ordinal)
            .ThenBy(diagnostic => diagnostic.Location.SourceSpan.Start)
            .ToArray();
        var shown = string.Join("; ", errors.Take(ReportedErrors).Select(Describe));
        var more = errors.Length > ReportedErrors ? $"; and {errors.Length - ReportedErrors} more" : "";
        throw Failed($"The project doesn't build: {shown}{more}.");
    }

    /// <summary>What MSBuild would generate for the project: its global usings and the framework attribute.</summary>
    private static string Generated(ModuleCodeProject project)
    {
        var builder = new StringBuilder();
        var usings = (project.ImplicitUsings ? ImplicitNamespaces.Select(name => new ModuleCodeUsing(name, null, false)) : [])
            .Concat(project.Usings);
        foreach (var item in usings)
        {
            var target = item.Namespace.StartsWith("global::", StringComparison.Ordinal) ? item.Namespace : "global::" + item.Namespace;
            builder.Append("global using ")
                .Append(item.Static ? "static " : "")
                .Append(item.Alias is null ? "" : item.Alias + " = ")
                .Append(target)
                .Append(";\n");
        }
        return builder
            .Append("[assembly: global::System.Runtime.Versioning.TargetFrameworkAttribute(\".NETCoreApp,Version=v10.0\", ")
            .Append("FrameworkDisplayName = \".NET 10.0\")]\n")
            .ToString();
    }

    private static string Describe(Diagnostic diagnostic)
    {
        var span = diagnostic.Location.GetLineSpan();
        var where = diagnostic.Location.IsInSource ? $"{span.Path}({span.StartLinePosition.Line + 1},{span.StartLinePosition.Character + 1}): " : "";
        return $"{where}error {diagnostic.Id}: {diagnostic.GetMessage(CultureInfo.InvariantCulture)}";
    }

    private static ImmutableArray<MetadataReference> LoadReferences()
    {
        if (!string.Equals(RulesCSharpModule.TargetFramework, ReferenceFramework, StringComparison.Ordinal))
            throw new InvalidOperationException(
                $"The module SDK targets {RulesCSharpModule.TargetFramework}, but the compiler has {ReferenceFramework} reference assemblies.");
        var sdk = typeof(ILogicModuleV1).Assembly.Location;
        if (string.IsNullOrEmpty(sdk)) throw new InvalidOperationException("The module SDK assembly has no file to reference.");
        return [.. Net100.References.All, MetadataReference.CreateFromFile(sdk)];
    }

    private static WellSiteAutoPilotException Failed(string detail) =>
        new("MODULE_CODE_BUILD_FAILED", FailureKind.Validation, detail);
}
