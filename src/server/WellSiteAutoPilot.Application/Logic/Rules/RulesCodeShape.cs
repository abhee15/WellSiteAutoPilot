using System.Collections;
using System.Globalization;
using System.Reflection;
using System.Text;
using WellSiteAutoPilot.ModuleSdk;
using WellSiteAutoPilot.ModuleSdk.Rules;

namespace WellSiteAutoPilot.Application.Logic.Rules;

/// <summary>
/// A formula written as one expression of a programming language over the run's <see cref="RuleValues"/>, and the kind it
/// produces. <paramref name="Chain"/> is the same expression cut where its outermost operator repeats (a or b or c, a + b - c):
/// the first operand, then each operator with the operand after it, so a long expression can be laid out one operand to a
/// line. An expression with no such operator is a chain of one.
/// </summary>
public abstract record RuleCodeExpression(string Code, RuleValueKind Kind, IReadOnlyList<string> Chain);

/// <summary>
/// What a language a rules module is written in says about the module's shape: how its values, records, lists and maps read,
/// how a formula is named, written and passed. <see cref="RulesShapeWriter"/> walks the shape the same way for every language,
/// so every language receives every setting the engine passes to the runtime.
/// </summary>
internal abstract class RulesCodeLanguage
{
    public abstract string Null { get; }

    public abstract string Boolean(bool value);

    public abstract string Text(string value);

    public abstract string Number(decimal value);

    public abstract string Integer(int value);

    /// <summary>What comes before a named argument: "Name: " in C#, "name=" in Python.</summary>
    public abstract string Argument(string parameter);

    /// <summary>What opens a record's constructor call: "new RulesProgram(" in C#, "RulesProgram(" in Python.</summary>
    public abstract string Record(Type type);

    public abstract RulesCodeNode Map(IReadOnlyDictionary<string, string> map);

    /// <summary>A formula's name in the language, from the Pascal-case name made from where it sits.</summary>
    public abstract string FormulaName(string pascal);

    /// <summary>The name, or a variant of it, when it cannot be used as a formula's name.</summary>
    public abstract string Allowed(string name);

    /// <summary>The <paramref name="number"/>th name made from a name that is already taken (2 for the second).</summary>
    public abstract string Numbered(string name, int number);

    public abstract RuleCodeExpression Expression(string formula, RuleNameKinds kinds);

    /// <summary>The value that stands for the formula in the shape: its text and the function written for it.</summary>
    public abstract RulesCodeNode FormulaValue(RuleCodeExpression expression, string text, string name);
}

/// <summary>A formula of a module written as code: its function's name, its rules text, the code and the author's note.</summary>
internal sealed record RulesWrittenFormula(string Name, string Text, RuleCodeExpression Expression, string? Note);

/// <summary>
/// Writes a value of a rules module's shape (<see cref="DeclarativeRulesModule.ShapeOf"/>) as an expression of a language: a
/// record through its constructor, naming each argument that differs from the parameter's default; a list as a list (an empty
/// list stays empty, a missing one stays null); a formula as a reference to its function. A type it does not know stops the
/// writing instead of being dropped.
/// </summary>
internal sealed class RulesShapeWriter(RulesCodeLanguage language, RuleNameKinds kinds,
    IReadOnlyDictionary<(Type, string), string> notes)
{
    private readonly List<RulesWrittenFormula> formulas = [];
    private readonly HashSet<string> names = new(StringComparer.Ordinal);
    private readonly HashSet<Type> records = [];
    private readonly List<string> keys = [];
    private string? note;

    /// <summary>Every formula written so far, in the order the shape holds them.</summary>
    public IReadOnlyList<RulesWrittenFormula> Formulas => formulas;

    /// <summary>Every record type the written shape constructs.</summary>
    public IReadOnlyCollection<Type> Records => records;

    /// <summary>Whether the written shape holds a number, such as a setting's default or a limit.</summary>
    public bool WroteNumbers { get; private set; }

    /// <summary>The author's note on each calculation, rule and audit, by kind and id, for the formulas written from it.</summary>
    public static Dictionary<(Type, string), string> NotesOf(RulesDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        var notes = new Dictionary<(Type, string), string>();
        foreach (var item in definition.Calculations)
            if (item.Note is { } note) notes.TryAdd((typeof(RulesProgramCalculation), item.Id), note);
        foreach (var item in definition.Rules)
            if (item.Note is { } note) notes.TryAdd((typeof(RulesProgramRule), item.Id), note);
        foreach (var item in definition.Audits ?? [])
            if (item.Note is { } note) notes.TryAdd((typeof(RulesProgramAudit), item.Id), note);
        return notes;
    }

    public RulesCodeNode Write(object value, Type declared) => Write(value, declared, string.Empty);

    // parameter is the constructor parameter the value is passed as, which names a formula written there.
    private RulesCodeNode Write(object? value, Type declared, string parameter)
    {
        switch (value)
        {
            case null:
                return new RulesCodeAtom(language.Null);
            case string text:
                return new RulesCodeAtom(language.Text(text));
            case bool flag:
                return new RulesCodeAtom(language.Boolean(flag));
            case decimal number:
                WroteNumbers = true;
                return new RulesCodeAtom(language.Number(number));
            case int count:
                return new RulesCodeAtom(language.Integer(count));
            case RuleFormula formula:
                // A calculation's formula is named for the calculation; any other for where it sits: LowFillageWhen.
                return Formula(formula, parameter == nameof(RulesProgramCalculation.Formula) ? string.Empty : parameter);
            case IReadOnlyDictionary<string, string> map:
                return language.Map(map);
            case IEnumerable items when IsList(declared):
                return List(items, declared.GetGenericArguments()[0], parameter);
            default:
                if (value.GetType().Namespace is { } owner && owner.StartsWith(typeof(ILogicModuleV1).Namespace!, StringComparison.Ordinal))
                    return Record(value);
                throw new InvalidOperationException($"A rules module holds a {value.GetType().Name}, which cannot be written as code yet.");
        }
    }

    private RulesCodeGroup List(IEnumerable items, Type element, string parameter)
    {
        var written = new List<RulesCodeNode>();
        var place = 0;
        foreach (var item in items)
        {
            place++;
            // A list of bare formulas, the constraints, names each by its place: Constraint1, Constraint2.
            written.Add(item is RuleFormula formula
                ? Formula(formula, Singular(parameter) + place.ToString(CultureInfo.InvariantCulture))
                : Write(item, element, parameter));
        }
        return new RulesCodeGroup("[", "]", written);
    }

    private RulesCodeGroup Record(object value)
    {
        var type = value.GetType();
        records.Add(type);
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
            var arguments = new List<RulesCodeNode>();
            foreach (var parameter in constructor.GetParameters())
            {
                var property = type.GetProperty(parameter.Name!, BindingFlags.Public | BindingFlags.Instance)
                    ?? throw new InvalidOperationException($"{type.Name} has no property for its parameter {parameter.Name}.");
                var argument = property.GetValue(value);
                if (parameter.HasDefaultValue && Equals(argument, parameter.DefaultValue)) continue;
                arguments.Add(new RulesCodeNamed(language.Argument(parameter.Name!), Write(argument, parameter.ParameterType, parameter.Name!)));
            }
            return new RulesCodeGroup(language.Record(type), ")", arguments);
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

    private RulesCodeNode Formula(RuleFormula formula, string suffix)
    {
        var expression = language.Expression(formula.Text, kinds);
        var pascal = RulesCodeNames.Pascal(string.Concat(keys.Select(key => RulesCodeNames.Pascal(key, "F"))) + suffix, "F");
        var name = Unique(language.Allowed(language.FormulaName(pascal)));
        formulas.Add(new(name, formula.Text, expression, note));
        return language.FormulaValue(expression, formula.Text, name);
    }

    private string Unique(string name)
    {
        var candidate = name;
        for (var number = 2; !names.Add(candidate); number++) candidate = language.Numbered(name, number);
        return candidate;
    }

    private static string Singular(string name) => name.EndsWith('s') ? name[..^1] : name;

    private static bool IsList(Type type) =>
        type.IsGenericType && type.GetGenericTypeDefinition() == typeof(IReadOnlyList<>);
}

/// <summary>The names a module written as code is made of.</summary>
internal static class RulesCodeNames
{
    /// <summary>
    /// A name made of ASCII letters and digits in Pascal case: each run of letters and digits starts with a capital letter,
    /// and the prefix goes in front of one that would start with a digit or have nothing in it.
    /// </summary>
    public static string Pascal(string text, string prefix)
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

    /// <summary>
    /// A Pascal-case name in snake case: LowFillageWhen gives low_fillage_when and PIPLimit pip_limit. A digit stays with
    /// the word before it.
    /// </summary>
    public static string Snake(string pascal)
    {
        var builder = new StringBuilder(pascal.Length + 8);
        for (var index = 0; index < pascal.Length; index++)
        {
            var character = pascal[index];
            if (char.IsAsciiLetterUpper(character) && index > 0)
            {
                var before = pascal[index - 1];
                var lowerAfter = index + 1 < pascal.Length && char.IsAsciiLetterLower(pascal[index + 1]);
                if (char.IsAsciiLetterLower(before) || char.IsAsciiDigit(before) || (char.IsAsciiLetterUpper(before) && lowerAfter))
                    builder.Append('_');
            }
            builder.Append(char.ToLowerInvariant(character));
        }
        return builder.ToString();
    }
}

/// <summary>Where a module written as code is laid out: the widest a line may be and one step of indentation.</summary>
internal sealed record RulesCodeLayout(int Width, string Indent)
{
    public static RulesCodeLayout Standard { get; } = new(120, "    ");
}

/// <summary>A piece of written code that fits on its line or breaks into one item per line.</summary>
internal abstract record RulesCodeNode
{
    public abstract string Flat();

    /// <summary>The code, starting at <paramref name="column"/> on a line indented <paramref name="depth"/> times.</summary>
    public abstract string Layout(RulesCodeLayout layout, int depth, int column);
}

internal sealed record RulesCodeAtom(string Code) : RulesCodeNode
{
    public override string Flat() => Code;

    public override string Layout(RulesCodeLayout layout, int depth, int column) => Code;
}

/// <summary>A named argument; <paramref name="Prefix"/> is the name and what joins it to the value.</summary>
internal sealed record RulesCodeNamed(string Prefix, RulesCodeNode Value) : RulesCodeNode
{
    public override string Flat() => Prefix + Value.Flat();

    public override string Layout(RulesCodeLayout layout, int depth, int column) =>
        Prefix + Value.Layout(layout, depth, column + Prefix.Length);
}

internal sealed record RulesCodeGroup(string Open, string Close, IReadOnlyList<RulesCodeNode> Items, bool Spaced = false) : RulesCodeNode
{
    public override string Flat() => Items.Count == 0
        ? Open + Close
        : Spaced ? $"{Open} {string.Join(", ", Items.Select(item => item.Flat()))} {Close}"
            : $"{Open}{string.Join(", ", Items.Select(item => item.Flat()))}{Close}";

    // One more character is kept for the comma or semicolon that may follow.
    public override string Layout(RulesCodeLayout layout, int depth, int column)
    {
        var flat = Flat();
        if (column + flat.Length + 1 <= layout.Width || Items.Count == 0) return flat;
        var inner = string.Concat(Enumerable.Repeat(layout.Indent, depth + 1));
        var builder = new StringBuilder(Open).Append('\n');
        for (var index = 0; index < Items.Count; index++)
            builder.Append(inner).Append(Items[index].Layout(layout, depth + 1, inner.Length)).Append(index + 1 < Items.Count ? ",\n" : "\n");
        return builder.Append(string.Concat(Enumerable.Repeat(layout.Indent, depth))).Append(Close).ToString();
    }
}
