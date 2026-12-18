using System.Globalization;
using System.Reflection;
using System.Runtime.Versioning;
using System.Security;
using System.Text;
using WellSiteAutoPilot.Domain.Logic;
using WellSiteAutoPilot.ModuleSdk;
using WellSiteAutoPilot.ModuleSdk.Rules;

namespace WellSiteAutoPilot.Application.Logic.Rules;

/// <summary>One source file of a module written from rules, by its path inside the code folder.</summary>
public sealed record RulesCSharpFile(string Path, string Content);

/// <summary>
/// Writes a checked rules module as a .NET code module: a class library whose <c>LogicModule</c> runs, through the module SDK's
/// rules host, the same program the app's rules engine runs, with every formula written as C# in <c>Formulas</c>. The program
/// is written from the one the engine binds (<see cref="DeclarativeRulesModule.ShapeOf"/>), record by record through each
/// record's constructor, so a setting the engine passes to the runtime reaches the code too. The code is held to the engine by
/// the parity checks in CI.
/// </summary>
public static class RulesCSharpModule
{
    public const string ModuleClass = "LogicModule";
    public const string FormulasClass = "Formulas";
    public const string SdkAssemblyName = "WellSiteAutoPilot.ModuleSdk";
    /// <summary>Where the project expects the module SDK assembly it compiles against, beside the project file.</summary>
    public const string SdkReferencePath = "sdk/" + SdkAssemblyName + ".dll";

    private static readonly RulesCodeLayout Layout = RulesCodeLayout.Standard;
    private static readonly string Indent = Layout.Indent;

    // Members every class has: a formula is never given one of these names, nor the name of the class that holds it.
    private static readonly HashSet<string> ReservedMembers = new(StringComparer.Ordinal)
    {
        FormulasClass, "Equals", "GetHashCode", "GetType", "ToString", "ReferenceEquals", "MemberwiseClone", "Finalize"
    };

    /// <summary>The C# namespace for a module id: each dotted part in Pascal case, with a letter in front of one that starts with a digit.</summary>
    public static string NamespaceOf(string moduleId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(moduleId);
        var parts = moduleId.Split('.', StringSplitOptions.RemoveEmptyEntries).Select(part => RulesCodeNames.Pascal(part, "M")).ToArray();
        return parts.Length == 0 ? "Module" : string.Join('.', parts);
    }

    /// <summary>The project file name for a module id.</summary>
    public static string ProjectFileOf(string moduleId) => NamespaceOf(moduleId) + ".csproj";

    /// <summary>The target framework the module SDK was built for, such as net10.0, which the module must target too.</summary>
    public static string TargetFramework
    {
        get
        {
            var attribute = typeof(RulesRuntime).Assembly.GetCustomAttribute<TargetFrameworkAttribute>()
                ?? throw new InvalidOperationException("The module SDK does not say which framework it targets.");
            var name = new FrameworkName(attribute.FrameworkName);
            return $"net{name.Version.Major}.{name.Version.Minor}";
        }
    }

    /// <summary>
    /// The module's source files: the project, the module class and the formulas. <paramref name="manifest"/> is the manifest
    /// the module runs under and <paramref name="definition"/> its checked rules; both must have passed
    /// <see cref="RulesPackageBuilder.ExecutableManifestAsync"/>.
    /// </summary>
    public static IReadOnlyList<RulesCSharpFile> Write(LogicModuleManifest manifest, RulesDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        ArgumentNullException.ThrowIfNull(definition);
        var @namespace = NamespaceOf(manifest.ModuleId);
        var kinds = RuleNameKinds.Of(definition, manifest.DataRequirements.Select(RulesInput.From).ToArray());
        var writer = new RulesShapeWriter(CSharpLanguage.Instance, kinds, RulesShapeWriter.NotesOf(definition));
        var shape = writer.Write(DeclarativeRulesModule.ShapeOf(manifest, definition), typeof(RulesModuleShape));
        return
        [
            new(ProjectFileOf(manifest.ModuleId), Project(@namespace)),
            new(ModuleClass + ".cs", Module(@namespace, manifest, shape)),
            new(FormulasClass + ".cs", Formulas(@namespace, writer.Formulas))
        ];
    }

    private static string Project(string @namespace) =>
        $"""
         <Project Sdk="Microsoft.NET.Sdk">
           <PropertyGroup>
             <TargetFramework>{TargetFramework}</TargetFramework>
             <Nullable>enable</Nullable>
             <ImplicitUsings>enable</ImplicitUsings>
             <TreatWarningsAsErrors>true</TreatWarningsAsErrors>
             <AssemblyName>{@namespace}</AssemblyName>
             <RootNamespace>{@namespace}</RootNamespace>
           </PropertyGroup>
           <ItemGroup>
             <!-- The worker brings its own copy of the module SDK, so the package must not carry one. -->
             <Reference Include="{SdkAssemblyName}">
               <HintPath>{SdkReferencePath}</HintPath>
               <Private>false</Private>
             </Reference>
           </ItemGroup>
         </Project>

         """;

    private static string Module(string @namespace, LogicModuleManifest manifest, RulesCodeNode shape)
    {
        var builder = new StringBuilder()
            .Append("using WellSiteAutoPilot.ModuleSdk;\n")
            .Append("using WellSiteAutoPilot.ModuleSdk.Rules;\n\n")
            .Append("namespace ").Append(@namespace).Append(";\n\n")
            .Append("/// <summary>\n")
            .Append("/// ").Append(Xml(manifest.DisplayName)).Append(", written from its rules (").Append(Xml(manifest.ModuleId)).Append(' ')
            .Append(Xml(manifest.Version)).Append(").\n")
            .Append("/// The module SDK's rules host reads the run's inputs and settings and runs <see cref=\"Shape\"/>, the way the app\n")
            .Append("/// runs the rules; the formulas are in <see cref=\"Formulas\"/>.\n")
            .Append("/// </summary>\n")
            .Append("public sealed class ").Append(ModuleClass).Append(" : ILogicModuleV1\n{\n")
            .Append(Indent).Append("/// <summary>The module's identity, the asset role it runs on, its inputs and its program.</summary>\n")
            .Append(Indent).Append("public static RulesModuleShape Shape { get; } =");
        builder.Append('\n').Append(Indent).Append(Indent).Append(shape.Layout(Layout, 2, 2 * Indent.Length)).Append(";\n\n");
        return builder
            .Append(Indent).Append("public LogicModuleIdentity Identity => Shape.Identity;\n\n")
            .Append(Indent).Append("public ValueTask<LogicModuleExecutionResult> ExecuteAsync(LogicModuleExecutionContext context,\n")
            .Append(Indent).Append(Indent).Append("CancellationToken cancellationToken = default) => RulesModuleHost.ExecuteAsync(Shape, context, cancellationToken);\n")
            .Append("}\n")
            .ToString();
    }

    private static string Formulas(string @namespace, IReadOnlyList<RulesWrittenFormula> formulas)
    {
        var builder = new StringBuilder()
            .Append("using WellSiteAutoPilot.ModuleSdk.Rules;\n\n")
            .Append("namespace ").Append(@namespace).Append(";\n\n")
            .Append("/// <summary>\n")
            .Append("/// The module's formulas as code. Each reads the run's named values through <see cref=\"RuleValues\"/> and works its\n")
            .Append("/// answer out as the rules engine does: decimal numbers, and and or that stop once the answer is known, and the\n")
            .Append("/// functions of <see cref=\"RuleMath\"/>.\n")
            .Append("/// </summary>\n")
            .Append("internal static class ").Append(FormulasClass).Append("\n{\n");
        for (var index = 0; index < formulas.Count; index++)
        {
            var formula = formulas[index];
            if (index > 0) builder.Append('\n');
            builder.Append(Indent).Append("/// <summary><c>").Append(Xml(formula.Text)).Append("</c></summary>\n");
            if (!string.IsNullOrWhiteSpace(formula.Note))
            {
                builder.Append(Indent).Append("/// <remarks>\n");
                foreach (var line in formula.Note.Trim().ReplaceLineEndings("\n").Split('\n'))
                    builder.Append(Indent).Append("/// ").Append(Xml(line.TrimEnd())).Append('\n');
                builder.Append(Indent).Append("/// </remarks>\n");
            }
            var expression = (RuleCSharpExpression)formula.Expression;
            var signature = $"public static {expression.Type} {formula.Name}(RuleValues {RuleCSharp.ValuesParameter}) =>";
            var code = expression.Code;
            if (Indent.Length + signature.Length + 1 + code.Length + 1 <= Layout.Width)
                builder.Append(Indent).Append(signature).Append(' ').Append(code).Append(";\n");
            else if (2 * Indent.Length + code.Length + 1 <= Layout.Width || expression.Chain.Count == 1)
                builder.Append(Indent).Append(signature).Append('\n').Append(Indent).Append(Indent).Append(code).Append(";\n");
            else
            {
                // Too long for one line: one operand of the outermost operator to a line, each led by its operator.
                builder.Append(Indent).Append(signature).Append('\n');
                foreach (var part in expression.Chain) builder.Append(Indent).Append(Indent).Append(part).Append('\n');
                builder.Length--;
                builder.Append(";\n");
            }
        }
        return builder.Append("}\n").ToString();
    }

    private static string Xml(string text) => SecurityElement.Escape(text) ?? string.Empty;

    /// <summary>How the shape reads in C#: records through their constructors, decimals that keep their scale, Formulas.Name.</summary>
    private sealed class CSharpLanguage : RulesCodeLanguage
    {
        public static CSharpLanguage Instance { get; } = new();

        // Members every class has: a formula is never given one of these names, nor the name of the class that holds it.
        private static readonly HashSet<string> ReservedMembers = new(StringComparer.Ordinal)
        {
            FormulasClass, "Equals", "GetHashCode", "GetType", "ToString", "ReferenceEquals", "MemberwiseClone", "Finalize"
        };

        public override string Null => "null";

        public override string Boolean(bool value) => value ? "true" : "false";

        public override string Text(string value) => RuleCSharp.Literal(value);

        public override string Number(decimal value) => RuleCSharp.Literal(value);

        public override string Integer(int value) => value.ToString(CultureInfo.InvariantCulture);

        public override string Argument(string parameter) => parameter + ": ";

        public override string Record(Type type) => $"new {type.Name}(";

        public override RulesCodeNode Map(IReadOnlyDictionary<string, string> map) =>
            new RulesCodeGroup("new Dictionary<string, string>(StringComparer.Ordinal) {", "}",
                map.Select(item => (RulesCodeNode)new RulesCodeAtom($"[{RuleCSharp.Literal(item.Key)}] = {RuleCSharp.Literal(item.Value)}")).ToArray(),
                Spaced: true);

        public override string FormulaName(string pascal) => pascal;

        public override string Allowed(string name) => ReservedMembers.Contains(name) ? name + "Formula" : name;

        public override string Numbered(string name, int number) => name + number.ToString(CultureInfo.InvariantCulture);

        public override RuleCodeExpression Expression(string formula, RuleNameKinds kinds) => RuleCSharp.Expression(formula, kinds);

        public override RulesCodeNode FormulaValue(RuleCodeExpression expression, string text, string name) =>
            new RulesCodeGroup(((RuleCSharpExpression)expression).Factory + "(", ")",
                [new RulesCodeAtom(RuleCSharp.Literal(text)), new RulesCodeAtom($"{FormulasClass}.{name}")]);
    }
}
