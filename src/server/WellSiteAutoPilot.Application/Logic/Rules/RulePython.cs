using System.Globalization;
using System.Text;
using WellSiteAutoPilot.ModuleSdk.Rules;

namespace WellSiteAutoPilot.Application.Logic.Rules;

/// <summary>
/// A formula written as one Python expression over the run's <c>RuleValues</c> (a or b or c chains on or).
/// <paramref name="UsesNumbers"/> and <paramref name="UsesMath"/> say whether the code writes a <c>Num</c> literal or calls
/// <c>RuleMath</c>, which the file that holds it imports.
/// </summary>
public sealed record RulePythonExpression(string Code, RuleValueKind Kind, IReadOnlyList<string> Chain, bool UsesNumbers, bool UsesMath)
    : RuleCodeExpression(Code, Kind, Chain)
{
    /// <summary>The Python type the expression produces, as a return annotation.</summary>
    public string Type => Kind switch
    {
        RuleValueKind.Boolean => "bool",
        RuleValueKind.Text => "str",
        _ => "Num"
    };

    /// <summary>The <c>RuleFormula</c> factory for the expression's kind.</summary>
    public string Factory => Kind switch
    {
        RuleValueKind.Boolean => "RuleFormula.for_bool",
        RuleValueKind.Text => "RuleFormula.for_text",
        _ => "RuleFormula.for_number"
    };
}

/// <summary>
/// Writes a checked rules formula as Python that works it out exactly as <see cref="RuleEvaluator"/> does, against the offline
/// kit's port of the module SDK's rules runtime (<c>wsa_rules.py</c>): the same values read in the same order, and/or and if
/// that stop as soon as the answer is known, the functions and division of <c>RuleMath</c>, <c>Num</c> numbers whose
/// arithmetic is .NET's decimal arithmetic and whose overflow fails the run with the engine's code, and text compared
/// ordinally. The code reads names through a <c>RuleValues</c> parameter called <c>values</c>.
/// </summary>
public static class RulePython
{
    public const string ValuesParameter = "values";

    // Python operator precedence, loosest first. Comparisons share one level and would chain (a < b == c), so each operand of
    // a comparison is an arithmetic expression or bracketed; not binds looser than a comparison, so its operand is bracketed.
    private const int Conditional = 1;
    private const int Or = 2;
    private const int And = 3;
    private const int Not = 4;
    private const int Comparison = 5;
    private const int Additive = 6;
    private const int Multiplicative = 7;
    private const int Unary = 8;
    private const int Primary = 9;

    // Chain is set only when the outermost node is a left-associative operator: its operands and operators, outermost first.
    private readonly record struct Written(string Code, RuleValueKind Kind, int Precedence, IReadOnlyList<string>? Chain = null);

    private sealed class Uses
    {
        public bool Numbers;
        public bool Math;
    }

    /// <summary>Writes the formula. The definition it belongs to must already have been checked.</summary>
    public static RulePythonExpression Expression(string formula, RuleNameKinds kinds)
    {
        ArgumentNullException.ThrowIfNull(formula);
        ArgumentNullException.ThrowIfNull(kinds);
        var uses = new Uses();
        var written = Write(RuleExpressionParser.Parse(formula), kinds, uses);
        return new(written.Code, written.Kind, written.Chain ?? [written.Code], uses.Numbers, uses.Math);
    }

    /// <summary>
    /// A Python string literal for the text, with every character outside printable ASCII escaped: \uXXXX for one UTF-16
    /// unit, \UXXXXXXXX for a pair that makes one character, so the string Python reads is the text exactly.
    /// </summary>
    public static string Literal(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var builder = new StringBuilder(text.Length + 2).Append('"');
        for (var index = 0; index < text.Length; index++)
        {
            var character = text[index];
            switch (character)
            {
                case '"': builder.Append("\\\""); break;
                case '\\': builder.Append("\\\\"); break;
                case >= ' ' and <= '~': builder.Append(character); break;
                default:
                    if (char.IsHighSurrogate(character) && index + 1 < text.Length && char.IsLowSurrogate(text[index + 1]))
                    {
                        builder.Append("\\U").Append(char.ConvertToUtf32(character, text[index + 1]).ToString("x8", CultureInfo.InvariantCulture));
                        index++;
                    }
                    else builder.Append("\\u").Append(((int)character).ToString("x4", CultureInfo.InvariantCulture));
                    break;
            }
        }
        return builder.Append('"').ToString();
    }

    /// <summary>A Python Num literal that keeps the number's scale, so 70.0 stays 70.0 wherever it is reported.</summary>
    public static string Literal(decimal value) => "Num(\"" + value.ToString(CultureInfo.InvariantCulture) + "\")";

    private static Written Write(RuleNode node, RuleNameKinds kinds, Uses uses)
    {
        switch (node)
        {
            case RuleLiteral literal:
                switch (literal.Value.Kind)
                {
                    case RuleValueKind.Number:
                        uses.Numbers = true;
                        return new(Literal(literal.Value.Number), RuleValueKind.Number, Primary);
                    case RuleValueKind.Boolean:
                        return new(literal.Value.Boolean ? "True" : "False", RuleValueKind.Boolean, Primary);
                    default:
                        return new(Literal(literal.Value.Text), RuleValueKind.Text, Primary);
                }
            case RuleReference reference:
                return Read(reference.Name, kinds);
            case RuleUnary unary:
                return WriteUnary(unary, kinds, uses);
            case RuleBinary binary:
                return WriteBinary(binary, kinds, uses);
            case RuleCall call:
                return WriteCall(call, kinds, uses);
            default:
                throw Unsupported(node.GetType().Name);
        }
    }

    private static Written Read(string name, RuleNameKinds kinds)
    {
        if (!kinds.Values.TryGetValue(name, out var kind))
            throw new InvalidOperationException($"'{name}' is not a value of the module; check the definition before writing it as code.");
        return new($"{ValuesParameter}.{Accessor(kind)}({Literal(name)})", kind, Primary);
    }

    private static string Accessor(RuleValueKind kind) => kind switch
    {
        RuleValueKind.Boolean => "boolean",
        RuleValueKind.Text => "text",
        _ => "number"
    };

    private static Written WriteUnary(RuleUnary unary, RuleNameKinds kinds, Uses uses)
    {
        var operand = Write(unary.Operand, kinds, uses);
        // A unary operand is bracketed unless it is a plain value, so the reader never has to know how far not reaches.
        var inner = operand.Precedence == Primary ? operand.Code : $"({operand.Code})";
        return unary.Operator == "not"
            ? new("not " + inner, RuleValueKind.Boolean, Not)
            : new("-" + inner, RuleValueKind.Number, Unary);
    }

    private static Written WriteBinary(RuleBinary binary, RuleNameKinds kinds, Uses uses)
    {
        var left = Write(binary.Left, kinds, uses);
        var right = Write(binary.Right, kinds, uses);
        switch (binary.Operator)
        {
            case "/":
                uses.Math = true;
                return new($"RuleMath.divide({left.Code}, {right.Code})", RuleValueKind.Number, Primary);
            case "+" or "-":
                return Infix(left, binary.Operator, right, Additive, RuleValueKind.Number);
            case "*":
                return Infix(left, binary.Operator, right, Multiplicative, RuleValueKind.Number);
            case "<" or "<=" or ">" or ">=" or "==" or "!=":
                // Numbers compare by value, yes or no by value, and text ordinally, as RuleValue equality does.
                return new($"{Operand(left, Additive)} {binary.Operator} {Operand(right, Additive)}", RuleValueKind.Boolean, Comparison);
            case "and":
                return Infix(left, "and", right, And, RuleValueKind.Boolean);
            case "or":
                // An and inside an or is bracketed for the reader, though Python would read it the same without.
                return Chained(left.Precedence == Or ? left : left with { Code = Operand(left, Not), Chain = null }, "or",
                    Operand(right, Not), RuleValueKind.Boolean, Or);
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

    private static Written WriteCall(RuleCall call, RuleNameKinds kinds, Uses uses)
    {
        switch (call.Name)
        {
            case "hasvalue":
                return new($"{ValuesParameter}.has({Literal(Named(call))})", RuleValueKind.Boolean, Primary);
            case "hasprevious":
                return new($"{ValuesParameter}.has_previous({Literal(Named(call))})", RuleValueKind.Boolean, Primary);
            case "previous":
            {
                var name = Named(call);
                if (!kinds.State.TryGetValue(name, out var kind))
                    throw new InvalidOperationException($"'{name}' is not a state item of the module; check the definition before writing it as code.");
                return new($"{ValuesParameter}.previous({Literal(name)}).{Accessor(kind)}", kind, Primary);
            }
            case "lookup":
                return new($"{ValuesParameter}.lookup({Literal(RuleCSharp.TableOf(call))}, {Literal(RuleCSharp.ColumnOf(call))}, " +
                    $"{Write(call.Arguments[2], kinds, uses).Code})", RuleValueKind.Number, Primary);
            case "intable":
                return new($"{ValuesParameter}.in_table({Literal(RuleCSharp.TableOf(call))}, {Write(call.Arguments[1], kinds, uses).Code})",
                    RuleValueKind.Boolean, Primary);
            case "if":
            {
                // Python works out the condition first, then only the branch it picks, as the engine does.
                var condition = Write(call.Arguments[0], kinds, uses);
                var then = Write(call.Arguments[1], kinds, uses);
                var otherwise = Write(call.Arguments[2], kinds, uses);
                return new($"{Operand(then, Or)} if {Operand(condition, Or)} else {Operand(otherwise, Or)}", then.Kind, Conditional);
            }
        }

        var method = call.Name switch
        {
            "min" or "max" or "avg" or "abs" or "round" or "ceil" or "floor" or "clamp" => call.Name,
            _ => throw Unsupported("function " + call.Name)
        };
        uses.Math = true;
        // Python works the arguments out left to right before the call, as the engine does.
        var arguments = call.Arguments.Select(argument => Write(argument, kinds, uses).Code).ToArray();
        return new($"RuleMath.{method}({string.Join(", ", arguments)})", RuleValueKind.Number, Primary);
    }

    private static string Named(RuleCall call) =>
        call.Arguments is [RuleReference reference] ? reference.Name : throw Unsupported(call.Name + " without a name");

    private static InvalidOperationException Unsupported(string what) =>
        new($"The rules formula uses {what}, which cannot be written as Python yet.");
}
