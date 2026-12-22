using System.Globalization;
using System.Text;
using WellSiteAutoPilot.Domain.Logic;
using WellSiteAutoPilot.ModuleSdk.Rules;

namespace WellSiteAutoPilot.Application.Logic.Rules;

/// <summary>One source file of a module written from rules, by its path inside the code folder.</summary>
public sealed record RulesPythonFile(string Path, string Content);

/// <summary>
/// Writes a checked rules module as a Python code module: <c>logic_module.execute</c> runs, through the rules host of the offline
/// kit's runtime (<c>wsa_rules.py</c>, a port of the module SDK's rules runtime, standard library only), the same program the
/// app's rules engine runs, with every formula written as Python in <c>logic_formulas</c>. The program is written from the one
/// the engine binds (<see cref="DeclarativeRulesModule.ShapeOf"/>), record by record through each record's constructor, the way
/// <see cref="RulesCSharpModule"/> writes it, so a setting the engine passes to the runtime reaches the code too. The runtime,
/// the code and the engine are held together by the parity checks in CI.
/// </summary>
public static class RulesPythonModule
{
    public const string ModuleName = "logic_module";
    public const string FormulasModule = "logic_formulas";
    public const string RuntimeModule = "wsa_rules";
    public const string ExecuteFunction = "execute";
    public const string ShapeName = "SHAPE";
    /// <summary>The entry point a manifest names for a module written from rules.</summary>
    public const string EntryPoint = ModuleName + ":" + ExecuteFunction;
    /// <summary>The version of the module SDK's rules runtime that <c>wsa_rules.py</c> ports.</summary>
    public const string RuntimeSdkVersion = "1.4.0";

    private const string FormulasAlias = "formulas";
    private static readonly RulesCodeLayout Layout = RulesCodeLayout.Standard;
    private static readonly string Indent = Layout.Indent;

    private static readonly Lazy<string> Runtime = new(() =>
    {
        using var stream = typeof(RulesPythonModule).Assembly.GetManifestResourceStream("Rules/" + RuntimeModule + ".py")
            ?? throw new InvalidOperationException("The Python rules runtime is not embedded in the application.");
        using var reader = new StreamReader(stream, new UTF8Encoding(false, true));
        return reader.ReadToEnd().ReplaceLineEndings("\n");
    });

    /// <summary>The offline kit's Python rules runtime, as the app ships it.</summary>
    public static string RuntimeSource => Runtime.Value;

    /// <summary>
    /// The module's source files: the module with its shape, the formulas, and the rules runtime they run on.
    /// <paramref name="manifest"/> is the manifest the module runs under and <paramref name="definition"/> its checked rules; both
    /// must have passed <see cref="RulesPackageBuilder.ExecutableManifestAsync"/>.
    /// </summary>
    public static IReadOnlyList<RulesPythonFile> Write(LogicModuleManifest manifest, RulesDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        ArgumentNullException.ThrowIfNull(definition);
        var kinds = RuleNameKinds.Of(definition, manifest.DataRequirements.Select(RulesInput.From).ToArray());
        var writer = new RulesShapeWriter(PythonLanguage.Instance, kinds, RulesShapeWriter.NotesOf(definition));
        var shape = writer.Write(DeclarativeRulesModule.ShapeOf(manifest, definition), typeof(RulesModuleShape));
        var formulas = writer.Formulas;
        return
        [
            new(ModuleName + ".py", Module(manifest, shape, writer.Records, formulas.Count > 0, writer.WroteNumbers)),
            new(FormulasModule + ".py", Formulas(manifest, formulas)),
            new(RuntimeModule + ".py", RuntimeSource)
        ];
    }

    private static string Module(LogicModuleManifest manifest, RulesCodeNode shape, IReadOnlyCollection<Type> records, bool hasFormulas,
        bool hasNumbers)
    {
        var imported = records.Select(type => type.Name).Append(nameof(RulesModuleHost));
        if (hasFormulas) imported = imported.Append(nameof(RuleFormula));
        if (hasNumbers) imported = imported.Append("Num");
        var builder = new StringBuilder()
            .Append(Docstring(
                $"{manifest.DisplayName}, written from its rules ({manifest.ModuleId} {manifest.Version}).\n\n" +
                $"The rules host of {RuntimeModule} reads the run's inputs and settings and runs {ShapeName}, the way the app runs the\n" +
                $"rules; the formulas are in {FormulasModule}.", string.Empty))
            .Append('\n');
        if (hasFormulas) builder.Append("import ").Append(FormulasModule).Append(" as ").Append(FormulasAlias).Append('\n');
        builder.Append(Imports(imported)).Append("\n\n")
            .Append(ShapeName).Append(" = ").Append(shape.Layout(Layout, 0, ShapeName.Length + 3)).Append("\n\n\n")
            .Append("def ").Append(ExecuteFunction).Append("(context: dict) -> dict:\n")
            .Append(Indent).Append("\"\"\"Runs the module on one execution context, read with wsa_rules.loads, and returns its result.\"\"\"\n")
            .Append(Indent).Append("return RulesModuleHost.execute(").Append(ShapeName).Append(", context)\n");
        return builder.ToString();
    }

    private static string Formulas(LogicModuleManifest manifest, IReadOnlyList<RulesWrittenFormula> formulas)
    {
        var expressions = formulas.Select(formula => (RulePythonExpression)formula.Expression).ToArray();
        var imported = new List<string>();
        if (expressions.Any(expression => expression.UsesNumbers)) imported.Add("Num");
        if (expressions.Any(expression => expression.UsesMath)) imported.Add("RuleMath");
        imported.Add("RuleValues");
        var builder = new StringBuilder()
            .Append(Docstring(
                $"The formulas of {manifest.DisplayName} as code.\n\n" +
                "Each reads the run's named values through RuleValues and works its answer out as the rules engine does: Num numbers\n" +
                "with .NET's decimal arithmetic, and and or that stop once the answer is known, and the functions of RuleMath.",
                string.Empty))
            .Append('\n')
            .Append(Imports(imported));
        for (var index = 0; index < formulas.Count; index++)
        {
            var formula = formulas[index];
            var expression = expressions[index];
            builder.Append("\n\n")
                .Append("def ").Append(formula.Name).Append('(').Append(RulePython.ValuesParameter).Append(": RuleValues) -> ")
                .Append(expression.Type).Append(":\n");
            var summary = "`" + formula.Text + "`";
            builder.Append(Docstring(string.IsNullOrWhiteSpace(formula.Note) ? summary : summary + "\n\n" + formula.Note.Trim(), Indent));
            var code = expression.Code;
            if (Indent.Length + "return ".Length + code.Length <= Layout.Width)
                builder.Append(Indent).Append("return ").Append(code).Append('\n');
            else
            {
                // Too long for one line: inside brackets, one operand of the outermost operator to a line, each led by its operator.
                builder.Append(Indent).Append("return (\n");
                foreach (var part in expression.Chain) builder.Append(Indent).Append(Indent).Append(part).Append('\n');
                builder.Append(Indent).Append(")\n");
            }
        }
        return builder.ToString();
    }

    private static string Imports(IEnumerable<string> names)
    {
        var sorted = names.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
        var flat = $"from {RuntimeModule} import {string.Join(", ", sorted)}";
        if (flat.Length <= Layout.Width) return flat + "\n";
        var builder = new StringBuilder($"from {RuntimeModule} import (\n");
        foreach (var name in sorted) builder.Append(Indent).Append(name).Append(",\n");
        return builder.Append(")\n").ToString();
    }

    // A docstring whose text reads in Python as written: backslashes and quotes escaped, and any character Python source
    // cannot hold as it is (a control character or half of a surrogate pair) written as an escape.
    private static string Docstring(string text, string indent)
    {
        var lines = text.ReplaceLineEndings("\n").Split('\n').Select(line => Escape(line.TrimEnd())).ToArray();
        var builder = new StringBuilder(indent).Append("\"\"\"").Append(lines[0]);
        if (lines.Length == 1) return builder.Append("\"\"\"\n").ToString();
        builder.Append('\n');
        foreach (var line in lines.Skip(1)) builder.Append(line.Length == 0 ? string.Empty : indent).Append(line).Append('\n');
        return builder.Append(indent).Append("\"\"\"\n").ToString();
    }

    private static string Escape(string line)
    {
        var builder = new StringBuilder(line.Length);
        for (var index = 0; index < line.Length; index++)
        {
            var character = line[index];
            if (character is '\\' or '"') builder.Append('\\').Append(character);
            else if (char.IsHighSurrogate(character) && index + 1 < line.Length && char.IsLowSurrogate(line[index + 1]))
            {
                builder.Append(character).Append(line[index + 1]);
                index++;
            }
            else if (char.IsControl(character) || char.IsSurrogate(character))
                builder.Append("\\u").Append(((int)character).ToString("x4", CultureInfo.InvariantCulture));
            else builder.Append(character);
        }
        return builder.ToString();
    }

    /// <summary>How the shape reads in Python: dataclasses called with keyword arguments, Num numbers, formulas.name.</summary>
    private sealed class PythonLanguage : RulesCodeLanguage
    {
        public static PythonLanguage Instance { get; } = new();

        // Python's keywords, which no function may be named, and the names the formulas file imports.
        private static readonly HashSet<string> Reserved = new(StringComparer.Ordinal)
        {
            "and", "as", "assert", "async", "await", "break", "class", "continue", "def", "del", "elif", "else", "except",
            "finally", "for", "from", "global", "if", "import", "in", "is", "lambda", "nonlocal", "not", "or", "pass", "raise",
            "return", "try", "while", "with", "yield", "match", "case", "type"
        };

        public override string Null => "None";

        public override string Boolean(bool value) => value ? "True" : "False";

        public override string Text(string value) => RulePython.Literal(value);

        public override string Number(decimal value) => RulePython.Literal(value);

        public override string Integer(int value) => value.ToString(CultureInfo.InvariantCulture);

        public override string Argument(string parameter) => RulesCodeNames.Snake(parameter) + "=";

        public override string Record(Type type) => type.Name + "(";

        public override RulesCodeNode Map(IReadOnlyDictionary<string, string> map) =>
            new RulesCodeGroup("{", "}",
                map.Select(item => (RulesCodeNode)new RulesCodeAtom($"{RulePython.Literal(item.Key)}: {RulePython.Literal(item.Value)}")).ToArray());

        public override string FormulaName(string pascal) => RulesCodeNames.Snake(pascal);

        public override string Allowed(string name) => Reserved.Contains(name) ? name + "_formula" : name;

        public override string Numbered(string name, int number) => name + "_" + number.ToString(CultureInfo.InvariantCulture);

        public override RuleCodeExpression Expression(string formula, RuleNameKinds kinds) => RulePython.Expression(formula, kinds);

        public override RulesCodeNode FormulaValue(RuleCodeExpression expression, string text, string name) =>
            new RulesCodeGroup(((RulePythonExpression)expression).Factory + "(", ")",
                [new RulesCodeAtom(RulePython.Literal(text)), new RulesCodeAtom($"{FormulasAlias}.{name}")]);
    }
}
