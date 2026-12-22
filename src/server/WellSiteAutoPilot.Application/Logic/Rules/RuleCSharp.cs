using System.Globalization;
using System.Text;
using WellSiteAutoPilot.ModuleSdk.Rules;

namespace WellSiteAutoPilot.Application.Logic.Rules;

/// <summary>The kind of every name a module's formulas read, and of every state item previous() reads.</summary>
public sealed record RuleNameKinds(IReadOnlyDictionary<string, RuleValueKind> Values, IReadOnlyDictionary<string, RuleValueKind> State)
{
    /// <summary>
    /// The kinds a checked definition gives its names: inputs are numbers or, for an enum, text; settings are numbers, yes or
    /// no, or text; a calculation is yes or no when it is a condition and a number otherwise; the setpoints of a group are
    /// numbers its invariants read. A checked definition never gives one name two kinds.
    /// </summary>
    public static RuleNameKinds Of(RulesDefinition definition, IReadOnlyCollection<RulesInput> inputs)
    {
        ArgumentNullException.ThrowIfNull(definition);
        ArgumentNullException.ThrowIfNull(inputs);
        var values = new Dictionary<string, RuleValueKind>(StringComparer.Ordinal);
        foreach (var input in inputs) values[input.Name] = input.Kind == RulesInput.EnumKind ? RuleValueKind.Text : RuleValueKind.Number;
        foreach (var setting in definition.Parameters)
            values[setting.Id] = setting.EffectiveKind switch
            {
                RulesParameter.BoolKind => RuleValueKind.Boolean,
                RulesParameter.EnumKind => RuleValueKind.Text,
                _ => RuleValueKind.Number
            };
        foreach (var calculation in definition.Calculations)
            values[calculation.Id] = calculation.IsCondition ? RuleValueKind.Boolean : RuleValueKind.Number;
        foreach (var member in definition.Rules.SelectMany(rule => rule.Group?.Members ?? []))
            values.TryAdd(member.Setpoint.Trim(), RuleValueKind.Number);
        var state = new Dictionary<string, RuleValueKind>(StringComparer.Ordinal);
        foreach (var item in definition.State ?? [])
            state[item.Name] = item.Kind switch
            {
                RulesStateItem.BoolKind => RuleValueKind.Boolean,
                RulesStateItem.TextKind => RuleValueKind.Text,
                _ => RuleValueKind.Number
            };
        return new(values, state);
    }
}

/// <summary>A formula written as one C# expression over the run's <see cref="RuleValues"/> (a || b || c chains on ||).</summary>
public sealed record RuleCSharpExpression(string Code, RuleValueKind Kind, IReadOnlyList<string> Chain)
    : RuleCodeExpression(Code, Kind, Chain)
{
    /// <summary>The C# type the expression produces.</summary>
    public string Type => Kind switch
    {
        RuleValueKind.Boolean => "bool",
        RuleValueKind.Text => "string",
        _ => "decimal"
    };

    /// <summary>The <see cref="RuleFormula"/> factory for the expression's kind.</summary>
    public string Factory => Kind switch
    {
        RuleValueKind.Boolean => "RuleFormula.ForBool",
        RuleValueKind.Text => "RuleFormula.ForText",
        _ => "RuleFormula.ForNumber"
    };
}

/// <summary>
/// Writes a checked rules formula as C# that works it out exactly as <see cref="RuleEvaluator"/> does: the same values read in
/// the same order, and/or and if that stop as soon as the answer is known, the functions and division of
/// <see cref="RuleMath"/>, decimal arithmetic whose overflow fails the run with the engine's code, and text compared
/// ordinally. The code reads names through a <see cref="RuleValues"/> parameter called <c>values</c>.
/// </summary>
public static class RuleCSharp
{
    public const string ValuesParameter = "values";

    // C# operator precedence, loosest first; every operand is placed so the tree it was parsed into is the one C# reads.
    private const int Conditional = 1;
    private const int Or = 2;
    private const int And = 3;
    private const int Equality = 4;
    private const int Relational = 5;
    private const int Additive = 6;
    private const int Multiplicative = 7;
    private const int Unary = 8;
    private const int Primary = 9;

    // Chain is set only when the outermost node is a left-associative operator: its operands and operators, outermost first.
    private readonly record struct Written(string Code, RuleValueKind Kind, int Precedence, IReadOnlyList<string>? Chain = null);

    /// <summary>Writes the formula. The definition it belongs to must already have been checked.</summary>
    public static RuleCSharpExpression Expression(string formula, RuleNameKinds kinds)
    {
        ArgumentNullException.ThrowIfNull(formula);
        ArgumentNullException.ThrowIfNull(kinds);
        var written = Write(RuleExpressionParser.Parse(formula), kinds);
        return new(written.Code, written.Kind, written.Chain ?? [written.Code]);
    }

    /// <summary>A C# string literal for the text, with every character outside printable ASCII escaped.</summary>
    public static string Literal(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var builder = new StringBuilder(text.Length + 2).Append('"');
        foreach (var character in text)
        {
            switch (character)
            {
                case '"': builder.Append("\\\""); break;
                case '\\': builder.Append("\\\\"); break;
                case >= ' ' and <= '~': builder.Append(character); break;
                default: builder.Append("\\u").Append(((int)character).ToString("x4", CultureInfo.InvariantCulture)); break;
            }
        }
        return builder.Append('"').ToString();
    }

    /// <summary>A C# decimal literal that keeps the number's scale, so 70.0 stays 70.0 wherever it is reported.</summary>
    public static string Literal(decimal value) => value.ToString(CultureInfo.InvariantCulture) + "m";

    private static Written Write(RuleNode node, RuleNameKinds kinds) => node switch
    {
        RuleLiteral literal => literal.Value.Kind switch
        {
            RuleValueKind.Number => new(Literal(literal.Value.Number), RuleValueKind.Number, Primary),
            RuleValueKind.Boolean => new(literal.Value.Boolean ? "true" : "false", RuleValueKind.Boolean, Primary),
            _ => new(Literal(literal.Value.Text), RuleValueKind.Text, Primary)
        },
        RuleReference reference => Read(reference.Name, kinds),
        RuleUnary unary => WriteUnary(unary, kinds),
        RuleBinary binary => WriteBinary(binary, kinds),
        RuleCall call => WriteCall(call, kinds),
        _ => throw Unsupported(node.GetType().Name)
    };

    private static Written Read(string name, RuleNameKinds kinds)
    {
        if (!kinds.Values.TryGetValue(name, out var kind))
            throw new InvalidOperationException($"'{name}' is not a value of the module; check the definition before writing it as code.");
        var accessor = kind switch
        {
            RuleValueKind.Boolean => "Bool",
            RuleValueKind.Text => "Text",
            _ => "Number"
        };
        return new($"{ValuesParameter}.{accessor}({Literal(name)})", kind, Primary);
    }

    private static Written WriteUnary(RuleUnary unary, RuleNameKinds kinds)
    {
        var operand = Write(unary.Operand, kinds);
        // A unary operand is bracketed unless it is a plain value, so "- -x" never reads as a decrement.
        var inner = operand.Precedence == Primary ? operand.Code : $"({operand.Code})";
        return unary.Operator == "not"
            ? new("!" + inner, RuleValueKind.Boolean, Unary)
            : new("-" + inner, RuleValueKind.Number, Unary);
    }

    private static Written WriteBinary(RuleBinary binary, RuleNameKinds kinds)
    {
        var left = Write(binary.Left, kinds);
        var right = Write(binary.Right, kinds);
        switch (binary.Operator)
        {
            case "/":
                return new($"RuleMath.Divide({left.Code}, {right.Code})", RuleValueKind.Number, Primary);
            case "+" or "-":
                return Infix(left, binary.Operator, right, Additive, RuleValueKind.Number);
            case "*":
                return Infix(left, binary.Operator, right, Multiplicative, RuleValueKind.Number);
            case "<" or "<=" or ">" or ">=":
                return new($"{Operand(left, Additive)} {binary.Operator} {Operand(right, Additive)}", RuleValueKind.Boolean, Relational);
            case "==" or "!=":
                // Numbers compare by value, yes or no by value, and text ordinally, as RuleValue equality does.
                return new($"{Operand(left, Additive)} {binary.Operator} {Operand(right, Additive)}", RuleValueKind.Boolean, Equality);
            case "and":
                return Infix(left, "&&", right, And, RuleValueKind.Boolean);
            case "or":
                // An and inside an or is bracketed for the reader, though C# would read it the same without.
                return Chained(left.Precedence == Or ? left : left with { Code = Operand(left, Equality), Chain = null }, "||",
                    Operand(right, Equality), RuleValueKind.Boolean, Or);
            default:
                throw Unsupported("operator " + binary.Operator);
        }
    }

    // A left-associative operator: the left operand may share its precedence, the right one is bracketed when it does.
    private static Written Infix(Written left, string symbol, Written right, int precedence, RuleValueKind kind) =>
        Chained(left.Precedence == precedence ? left : left with { Code = Operand(left, precedence), Chain = null }, symbol,
            Operand(right, precedence + 1), kind, precedence);

    // The left operand is already placed; when it is the same operator's chain, the right operand extends that chain.
    private static Written Chained(Written left, string symbol, string right, RuleValueKind kind, int precedence) =>
        new($"{left.Code} {symbol} {right}", kind, precedence,
            [.. left.Precedence == precedence && left.Chain is { } chain ? chain : [left.Code], $"{symbol} {right}"]);

    private static string Operand(Written operand, int least) => operand.Precedence >= least ? operand.Code : $"({operand.Code})";

    private static Written WriteCall(RuleCall call, RuleNameKinds kinds)
    {
        switch (call.Name)
        {
            case "hasvalue":
                return new($"{ValuesParameter}.Has({Literal(Named(call))})", RuleValueKind.Boolean, Primary);
            case "hasprevious":
                return new($"{ValuesParameter}.HasPrevious({Literal(Named(call))})", RuleValueKind.Boolean, Primary);
            case "previous":
            {
                var name = Named(call);
                if (!kinds.State.TryGetValue(name, out var kind))
                    throw new InvalidOperationException($"'{name}' is not a state item of the module; check the definition before writing it as code.");
                var accessor = kind switch
                {
                    RuleValueKind.Boolean => "Boolean",
                    RuleValueKind.Text => "Text",
                    _ => "Number"
                };
                return new($"{ValuesParameter}.Previous({Literal(name)}).{accessor}", kind, Primary);
            }
            case "lookup":
                return new($"{ValuesParameter}.Lookup({Literal(TableOf(call))}, {Literal(ColumnOf(call))}, {Write(call.Arguments[2], kinds).Code})",
                    RuleValueKind.Number, Primary);
            case "intable":
                return new($"{ValuesParameter}.InTable({Literal(TableOf(call))}, {Write(call.Arguments[1], kinds).Code})",
                    RuleValueKind.Boolean, Primary);
            case "if":
            {
                var condition = Write(call.Arguments[0], kinds);
                var then = Write(call.Arguments[1], kinds);
                var otherwise = Write(call.Arguments[2], kinds);
                return new($"{Operand(condition, Or)} ? {Operand(then, Or)} : {Operand(otherwise, Or)}", then.Kind, Conditional);
            }
        }

        var method = call.Name switch
        {
            "min" => "Min",
            "max" => "Max",
            "avg" => "Avg",
            "abs" => "Abs",
            "round" => "Round",
            "ceil" => "Ceil",
            "floor" => "Floor",
            "clamp" => "Clamp",
            _ => throw Unsupported("function " + call.Name)
        };
        // C# works the arguments out left to right before the call, as the engine does.
        var arguments = call.Arguments.Select(argument => Write(argument, kinds).Code);
        return new($"RuleMath.{method}({string.Join(", ", arguments)})", RuleValueKind.Number, Primary);
    }

    // The table lookup and inTable read, and the column lookup reads: names, never expressions, in a checked definition.
    internal static string TableOf(RuleCall call) =>
        call.Arguments is [RuleReference table, ..] ? table.Name : throw Unsupported(call.Name + " without a table");

    internal static string ColumnOf(RuleCall call) =>
        call.Arguments is [_, RuleReference column, _] ? column.Name : throw Unsupported("lookup without a column");

    private static string Named(RuleCall call) =>
        call.Arguments is [RuleReference reference] ? reference.Name : throw Unsupported(call.Name + " without a name");

    private static InvalidOperationException Unsupported(string what) =>
        new($"The rules formula uses {what}, which cannot be written as C# yet.");
}
