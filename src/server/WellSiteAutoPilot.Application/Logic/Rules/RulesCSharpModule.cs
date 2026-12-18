using System.Collections;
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

    private const int LineWidth = 120;
    private const string Indent = "    ";

    // Members every class has: a formula is never given one of these names, nor the name of the class that holds it.
    private static readonly HashSet<string> ReservedMembers = new(StringComparer.Ordinal)
    {
        FormulasClass, "Equals", "GetHashCode", "GetType", "ToString", "ReferenceEquals", "MemberwiseClone", "Finalize"
    };

    /// <summary>The C# namespace for a module id: each dotted part in Pascal case, with a letter in front of one that starts with a digit.</summary>
    public static string NamespaceOf(string moduleId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(moduleId);
        var parts = moduleId.Split('.', StringSplitOptions.RemoveEmptyEntries).Select(part => Identifier(part, "M")).ToArray();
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
        var writer = new ShapeWriter(kinds, NotesOf(definition));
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

    private static string Module(string @namespace, LogicModuleManifest manifest, Node shape)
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
        builder.Append('\n').Append(Indent).Append(Indent).Append(shape.Layout(2, 2 * Indent.Length)).Append(";\n\n");
        return builder
            .Append(Indent).Append("public LogicModuleIdentity Identity => Shape.Identity;\n\n")
            .Append(Indent).Append("public ValueTask<LogicModuleExecutionResult> ExecuteAsync(LogicModuleExecutionContext context,\n")
            .Append(Indent).Append(Indent).Append("CancellationToken cancellationToken = default) => RulesModuleHost.ExecuteAsync(Shape, context, cancellationToken);\n")
            .Append("}\n")
            .ToString();
    }

    private static string Formulas(string @namespace, IReadOnlyList<WrittenFormula> formulas)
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
            var signature = $"public static {formula.Expression.Type} {formula.Name}(RuleValues {RuleCSharp.ValuesParameter}) =>";
            var code = formula.Expression.Code;
            if (Indent.Length + signature.Length + 1 + code.Length + 1 <= LineWidth)
                builder.Append(Indent).Append(signature).Append(' ').Append(code).Append(";\n");
            else if (2 * Indent.Length + code.Length + 1 <= LineWidth || formula.Expression.Chain.Count == 1)
                builder.Append(Indent).Append(signature).Append('\n').Append(Indent).Append(Indent).Append(code).Append(";\n");
            else
            {
                // Too long for one line: one operand of the outermost operator to a line, each led by its operator.
                builder.Append(Indent).Append(signature).Append('\n');
                foreach (var part in formula.Expression.Chain) builder.Append(Indent).Append(Indent).Append(part).Append('\n');
                builder.Length--;
                builder.Append(";\n");
            }
        }
        return builder.Append("}\n").ToString();
    }

    /// <summary>The author's note on each calculation, rule and audit, by kind and id, for the formulas written from it.</summary>
    private static Dictionary<(Type, string), string> NotesOf(RulesDefinition definition)
    {
        var notes = new Dictionary<(Type, string), string>();
        foreach (var item in definition.Calculations)
            if (item.Note is { } note) notes.TryAdd((typeof(RulesProgramCalculation), item.Id), note);
        foreach (var item in definition.Rules)
            if (item.Note is { } note) notes.TryAdd((typeof(RulesProgramRule), item.Id), note);
        foreach (var item in definition.Audits ?? [])
            if (item.Note is { } note) notes.TryAdd((typeof(RulesProgramAudit), item.Id), note);
        return notes;
    }

    // A name made of letters, digits and underscores, starting with a capital letter (or the prefix when it would start with a digit).
    private static string Identifier(string text, string prefix)
    {
        var builder = new StringBuilder(text.Length);
        var upper = true;
        foreach (var character in text)
        {
            if (!char.IsAsciiLetterOrDigit(character))
            {
                upper = true;
                continue;
            }
            builder.Append(upper ? char.ToUpperInvariant(character) : character);
            upper = false;
        }
        if (builder.Length == 0) return prefix;
        return char.IsAsciiDigit(builder[0]) ? prefix + builder : builder.ToString();
    }

    private static string Xml(string text) => SecurityElement.Escape(text) ?? string.Empty;

    private sealed record WrittenFormula(string Name, string Text, RuleCSharpExpression Expression, string? Note);

    /// <summary>
    /// Writes a value of the shape as a C# expression: a record through its constructor, naming each argument that differs from
    /// the parameter's default; a list as a collection expression (an empty list stays empty, a missing one stays null); a
    /// formula as a call to its method in <c>Formulas</c>. A type it does not know stops the writing instead of being dropped.
    /// </summary>
    private sealed class ShapeWriter(RuleNameKinds kinds, IReadOnlyDictionary<(Type, string), string> notes)
    {
        private readonly List<WrittenFormula> formulas = [];
        private readonly HashSet<string> names = new(StringComparer.Ordinal);
        private readonly List<string> keys = [];
        private string? note;

        public IReadOnlyList<WrittenFormula> Formulas => formulas;

        public Node Write(object value, Type declared) => Write(value, declared, string.Empty);

        // parameter is the constructor parameter the value is passed as, which names a formula written there.
        private Node Write(object? value, Type declared, string parameter)
        {
            switch (value)
            {
                case null:
                    return new Atom("null");
                case string text:
                    return new Atom(RuleCSharp.Literal(text));
                case bool flag:
                    return new Atom(flag ? "true" : "false");
                case decimal number:
                    return new Atom(RuleCSharp.Literal(number));
                case int count:
                    return new Atom(count.ToString(CultureInfo.InvariantCulture));
                case RuleFormula formula:
                    // A calculation's formula is named for the calculation; any other for where it sits: LowFillageWhen.
                    return Formula(formula, parameter == nameof(RulesProgramCalculation.Formula) ? string.Empty : parameter);
                case IReadOnlyDictionary<string, string> map:
                    return new Group("new Dictionary<string, string>(StringComparer.Ordinal) {", "}",
                        map.Select(item => (Node)new Atom($"[{RuleCSharp.Literal(item.Key)}] = {RuleCSharp.Literal(item.Value)}")).ToArray(),
                        Spaced: true);
                case IEnumerable items when IsList(declared):
                    return List(items, declared.GetGenericArguments()[0], parameter);
                default:
                    if (value.GetType().Namespace is { } owner && owner.StartsWith(typeof(ILogicModuleV1).Namespace!, StringComparison.Ordinal))
                        return Record(value);
                    throw new InvalidOperationException($"A rules module holds a {value.GetType().Name}, which cannot be written as C# yet.");
            }
        }

        private Group List(IEnumerable items, Type element, string parameter)
        {
            var written = new List<Node>();
            var place = 0;
            foreach (var item in items)
            {
                place++;
                // A list of bare formulas, the constraints, names each by its place: Constraint1, Constraint2.
                written.Add(item is RuleFormula formula
                    ? Formula(formula, Singular(parameter) + place.ToString(CultureInfo.InvariantCulture))
                    : Write(item, element, parameter));
            }
            return new Group("[", "]", written);
        }

        private Group Record(object value)
        {
            var type = value.GetType();
            var constructor = type.GetConstructors().OrderByDescending(item => item.GetParameters().Length).First();
            var key = Key(value, type);
            var outer = note;
            if (key is not null)
            {
                keys.Add(key);
                if (notes.TryGetValue((type, key), out var own)) note = own;
            }
            try
            {
                var arguments = new List<Node>();
                foreach (var parameter in constructor.GetParameters())
                {
                    var property = type.GetProperty(parameter.Name!, BindingFlags.Public | BindingFlags.Instance)
                        ?? throw new InvalidOperationException($"{type.Name} has no property for its parameter {parameter.Name}.");
                    var argument = property.GetValue(value);
                    if (parameter.HasDefaultValue && Equals(argument, parameter.DefaultValue)) continue;
                    arguments.Add(new Named(parameter.Name!, Write(argument, parameter.ParameterType, parameter.Name!)));
                }
                return new Group($"new {type.Name}(", ")", arguments);
            }
            finally
            {
                if (key is not null) keys.RemoveAt(keys.Count - 1);
                note = outer;
            }
        }

        // The name that tells a record apart from its siblings, which the names of its formulas start with.
        private static string? Key(object value, Type type)
        {
            foreach (var name in new[] { "Id", "Name", "Setpoint" })
                if (type.GetProperty(name)?.GetValue(value) is string { Length: > 0 } text) return text;
            return null;
        }

        private Group Formula(RuleFormula formula, string suffix)
        {
            var expression = RuleCSharp.Expression(formula.Text, kinds);
            var name = Unique(Identifier(string.Concat(keys.Select(key => Identifier(key, "F"))) + suffix, "F"));
            formulas.Add(new(name, formula.Text, expression, note));
            return new Group(expression.Factory + "(", ")",
                [new Atom(RuleCSharp.Literal(formula.Text)), new Atom($"{FormulasClass}.{name}")]);
        }

        private string Unique(string name)
        {
            var candidate = ReservedMembers.Contains(name) ? name + "Formula" : name;
            var stem = candidate;
            for (var number = 2; !names.Add(candidate); number++)
                candidate = stem + number.ToString(CultureInfo.InvariantCulture);
            return candidate;
        }

        private static string Singular(string name) => name.EndsWith('s') ? name[..^1] : name;

        private static bool IsList(Type type) =>
            type.IsGenericType && type.GetGenericTypeDefinition() == typeof(IReadOnlyList<>);
    }

    /// <summary>A piece of written C# that fits on its line or breaks into one item per line.</summary>
    private abstract record Node
    {
        public abstract string Flat();

        /// <summary>The code, starting at <paramref name="column"/> on a line indented <paramref name="depth"/> times.</summary>
        public abstract string Layout(int depth, int column);
    }

    private sealed record Atom(string Code) : Node
    {
        public override string Flat() => Code;

        public override string Layout(int depth, int column) => Code;
    }

    private sealed record Named(string Name, Node Value) : Node
    {
        public override string Flat() => $"{Name}: {Value.Flat()}";

        public override string Layout(int depth, int column) => $"{Name}: {Value.Layout(depth, column + Name.Length + 2)}";
    }

    private sealed record Group(string Open, string Close, IReadOnlyList<Node> Items, bool Spaced = false) : Node
    {
        public override string Flat() => Items.Count == 0
            ? Open + Close
            : Spaced ? $"{Open} {string.Join(", ", Items.Select(item => item.Flat()))} {Close}"
                : $"{Open}{string.Join(", ", Items.Select(item => item.Flat()))}{Close}";

        // One more character is kept for the comma or semicolon that may follow.
        public override string Layout(int depth, int column)
        {
            var flat = Flat();
            if (column + flat.Length + 1 <= LineWidth || Items.Count == 0) return flat;
            var inner = string.Concat(Enumerable.Repeat(Indent, depth + 1));
            var builder = new StringBuilder(Open).Append('\n');
            for (var index = 0; index < Items.Count; index++)
                builder.Append(inner).Append(Items[index].Layout(depth + 1, inner.Length)).Append(index + 1 < Items.Count ? ",\n" : "\n");
            return builder.Append(string.Concat(Enumerable.Repeat(Indent, depth))).Append(Close).ToString();
        }
    }
}
