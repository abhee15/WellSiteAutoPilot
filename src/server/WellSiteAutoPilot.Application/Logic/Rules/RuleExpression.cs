using System.Globalization;
using WellSiteAutoPilot.ModuleSdk.Rules;

namespace WellSiteAutoPilot.Application.Logic.Rules;

public abstract record RuleNode;

/// <summary>An operator an expression may use, with a plain-words explanation.</summary>
public sealed record RuleOperator(string Symbol, string Summary);

public sealed record RuleLiteral(RuleValue Value) : RuleNode;

public sealed record RuleReference(string Name, int Position) : RuleNode;

public sealed record RuleUnary(string Operator, RuleNode Operand, int Position = -1) : RuleNode;

public sealed record RuleBinary(string Operator, RuleNode Left, RuleNode Right, int Position = -1) : RuleNode;

public sealed record RuleCall(string Name, IReadOnlyList<RuleNode> Arguments, int Position) : RuleNode;

/// <summary>
/// The expression language of a rules module. Deliberately small: numbers, true/false and text; arithmetic,
/// comparison and logic; a fixed set of functions. There is no loop, no assignment and no way to reach anything
/// outside the values the module declares, so an expression is always safe to evaluate and always ends.
/// </summary>
public static class RuleExpressionParser
{
    public const int MaximumLength = 512;
    public const int MaximumNodes = 128;

    /// <summary>How deep brackets and function calls may nest, such as round(max(min(a, b), c), 1), which is three deep.</summary>
    public const int MaximumDepth = 32;

    public static RuleNode Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            throw new RuleExpressionException("RULE_EXPRESSION_EMPTY", "The expression is empty.");
        if (text.Length > MaximumLength)
            throw new RuleExpressionException("RULE_EXPRESSION_TOO_LONG", "The expression is too long.");

        var parser = new Parser(Tokenize(text));
        var node = parser.ParseOr();
        parser.ExpectEnd();
        return node;
    }

    /// <summary>The operators the parser accepts, tightest binding last, for editors to offer and explain.</summary>
    public static IReadOnlyList<RuleOperator> Operators { get; } =
    [
        new("or", "True when either side is true. Also written ||."),
        new("and", "True when both sides are true. Also written &&."),
        new("not", "Turns true into false and false into true. Also written !."),
        new("<", "True when the left number is below the right."),
        new("<=", "True when the left number is below or equal to the right."),
        new(">", "True when the left number is above the right."),
        new(">=", "True when the left number is above or equal to the right."),
        new("==", "True when both sides are equal."),
        new("!=", "True when the sides differ."),
        new("+", "Adds two numbers."),
        new("-", "Subtracts two numbers, or negates one."),
        new("*", "Multiplies two numbers."),
        new("/", "Divides two numbers.")
    ];

    /// <summary>Where the token that starts at a position ends, so an editor can mark exactly what an error points at.</summary>
    public static int TokenEnd(string text, int position)
    {
        ArgumentNullException.ThrowIfNull(text);
        var end = position + 1;
        if (position >= 0 && position < text.Length && text[position] == '"')
            return text.IndexOf('"', position + 1) is var close and >= 0 ? close + 1 : text.Length;
        try
        {
            foreach (var token in Tokenize(text))
            {
                if (token.Position != position) continue;
                end = position + token.Text.Length;
                break;
            }
        }
        catch (RuleExpressionException)
        {
            // The text cannot be split into tokens, so the error itself is the one character it points at.
        }

        return Math.Clamp(end, position, text.Length);
    }

    /// <summary>The names an expression reads, in the order they first appear: values, state items and tables, never a table's column.</summary>
    public static IReadOnlyList<string> References(RuleNode node)
    {
        var names = new List<string>();
        Collect(node, names);
        return names;
    }

    private static void Collect(RuleNode node, List<string> names)
    {
        switch (node)
        {
            case RuleReference reference:
                if (!names.Contains(reference.Name, StringComparer.Ordinal)) names.Add(reference.Name);
                break;
            case RuleUnary unary:
                Collect(unary.Operand, names);
                break;
            case RuleBinary binary:
                Collect(binary.Left, names);
                Collect(binary.Right, names);
                break;
            case RuleCall call:
                // The second value of lookup names a column of the table, which is no value of the module.
                for (var index = 0; index < call.Arguments.Count; index++)
                    if (!(call.Name == "lookup" && index == 1 && call.Arguments[index] is RuleReference)) Collect(call.Arguments[index], names);
                break;
        }
    }

    private enum TokenKind
    {
        Number,
        Text,
        Name,
        Symbol,
        End
    }

    private readonly record struct Token(TokenKind Kind, string Text, int Position);

    private static List<Token> Tokenize(string text)
    {
        var tokens = new List<Token>();
        var index = 0;
        while (index < text.Length)
        {
            var c = text[index];
            if (char.IsWhiteSpace(c))
            {
                index++;
            }
            else if (char.IsAsciiDigit(c) || (c == '.' && index + 1 < text.Length && char.IsAsciiDigit(text[index + 1])))
            {
                var start = index;
                while (index < text.Length && (char.IsAsciiDigit(text[index]) || text[index] == '.')) index++;
                tokens.Add(new(TokenKind.Number, text[start..index], start));
            }
            else if (char.IsAsciiLetter(c) || c == '_')
            {
                var start = index;
                while (index < text.Length && (char.IsAsciiLetterOrDigit(text[index]) || text[index] == '_')) index++;
                tokens.Add(new(TokenKind.Name, text[start..index], start));
            }
            else if (c == '"')
            {
                var start = index;
                index++;
                var close = text.IndexOf('"', index);
                if (close < 0)
                    throw new RuleExpressionException("RULE_EXPRESSION_SYNTAX", "A text value is not closed.", start);
                tokens.Add(new(TokenKind.Text, text[index..close], start));
                index = close + 1;
            }
            else
            {
                var two = index + 1 < text.Length ? text.Substring(index, 2) : string.Empty;
                if (two is "<=" or ">=" or "==" or "!=" or "&&" or "||")
                {
                    tokens.Add(new(TokenKind.Symbol, two, index));
                    index += 2;
                }
                else if ("+-*/<>()!,".Contains(c, StringComparison.Ordinal))
                {
                    tokens.Add(new(TokenKind.Symbol, c.ToString(), index));
                    index++;
                }
                else
                {
                    throw new RuleExpressionException("RULE_EXPRESSION_SYNTAX", $"Unexpected character '{c}'.", index);
                }
            }
        }

        tokens.Add(new(TokenKind.End, string.Empty, text.Length));
        return tokens;
    }

    private sealed class Parser(List<Token> tokens)
    {
        private int _index;
        private int _nodes;

        private Token Current => tokens[_index];

        public void ExpectEnd()
        {
            if (Current.Kind != TokenKind.End)
                throw new RuleExpressionException("RULE_EXPRESSION_SYNTAX", $"Unexpected '{Current.Text}'.", Current.Position);
        }

        private T Count<T>(T node) where T : RuleNode
        {
            if (++_nodes > MaximumNodes)
                throw new RuleExpressionException("RULE_EXPRESSION_TOO_COMPLEX", "The expression is too complex.");
            return node;
        }

        private bool IsSymbol(string symbol) => Current.Kind == TokenKind.Symbol && Current.Text == symbol;

        private bool IsWord(string word) =>
            Current.Kind == TokenKind.Name && string.Equals(Current.Text, word, StringComparison.OrdinalIgnoreCase);

        // Depth is how deep brackets and function calls nest, which is what an author sees as nesting. The grammar's
        // precedence levels and prefix operators add none, so min(max(a, b), c) is two deep however many levels the
        // grammar walks through to read it. Only a bracket or a call recurses, and each is counted, so the parser's own
        // recursion stays within a fixed bound whatever the text.
        private int _depth;

        private T Nested<T>(Func<T> parse)
        {
            if (++_depth > MaximumDepth)
                throw new RuleExpressionException("RULE_EXPRESSION_TOO_COMPLEX",
                    $"Brackets and function calls nest at most {MaximumDepth} deep.", Current.Position);
            var node = parse();
            _depth--;
            return node;
        }

        public RuleNode ParseOr()
        {
            var left = ParseAnd();
            while (IsWord("or") || IsSymbol("||"))
            {
                var position = Current.Position;
                _index++;
                left = Count(new RuleBinary("or", left, ParseAnd(), position));
            }

            return left;
        }

        private RuleNode ParseAnd()
        {
            var left = ParseNot();
            while (IsWord("and") || IsSymbol("&&"))
            {
                var position = Current.Position;
                _index++;
                left = Count(new RuleBinary("and", left, ParseNot(), position));
            }

            return left;
        }

        // A run of prefix operators is read in a loop, not by recursion, and applied innermost first.
        private RuleNode ParseNot()
        {
            var prefixes = new List<int>();
            while (IsWord("not") || IsSymbol("!"))
            {
                prefixes.Add(Current.Position);
                _index++;
            }

            var node = ParseComparison();
            for (var i = prefixes.Count - 1; i >= 0; i--) node = Count(new RuleUnary("not", node, prefixes[i]));
            return node;
        }

        private RuleNode ParseComparison()
        {
            var left = ParseAdditive();
            if (Current.Kind == TokenKind.Symbol && Current.Text is "<" or "<=" or ">" or ">=" or "==" or "!=")
            {
                var op = Current.Text;
                var position = Current.Position;
                _index++;
                var right = ParseAdditive();
                if (Current.Kind == TokenKind.Symbol && Current.Text is "<" or "<=" or ">" or ">=" or "==" or "!=")
                    throw new RuleExpressionException("RULE_EXPRESSION_SYNTAX",
                        "Compare two values at a time; combine comparisons with and / or.", Current.Position);
                return Count(new RuleBinary(op, left, right, position));
            }

            return left;
        }

        private RuleNode ParseAdditive()
        {
            var left = ParseMultiplicative();
            while (IsSymbol("+") || IsSymbol("-"))
            {
                var op = Current.Text;
                var position = Current.Position;
                _index++;
                left = Count(new RuleBinary(op, left, ParseMultiplicative(), position));
            }

            return left;
        }

        private RuleNode ParseMultiplicative()
        {
            var left = ParseUnary();
            while (IsSymbol("*") || IsSymbol("/"))
            {
                var op = Current.Text;
                var position = Current.Position;
                _index++;
                left = Count(new RuleBinary(op, left, ParseUnary(), position));
            }

            return left;
        }

        private RuleNode ParseUnary()
        {
            var prefixes = new List<int>();
            while (IsSymbol("-"))
            {
                prefixes.Add(Current.Position);
                _index++;
            }

            var node = ParsePrimary();
            for (var i = prefixes.Count - 1; i >= 0; i--) node = Count(new RuleUnary("-", node, prefixes[i]));
            return node;
        }

        private RuleNode ParsePrimary()
        {
            var token = Current;
            switch (token.Kind)
            {
                case TokenKind.Number:
                    _index++;
                    if (!decimal.TryParse(token.Text, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var number))
                        throw new RuleExpressionException("RULE_EXPRESSION_SYNTAX", $"'{token.Text}' is not a number.", token.Position);
                    return Count(new RuleLiteral(RuleValue.OfNumber(number)));
                case TokenKind.Text:
                    _index++;
                    return Count(new RuleLiteral(RuleValue.OfText(token.Text)));
                case TokenKind.Name:
                    _index++;
                    if (string.Equals(token.Text, "true", StringComparison.OrdinalIgnoreCase))
                        return Count(new RuleLiteral(RuleValue.OfBoolean(true)));
                    if (string.Equals(token.Text, "false", StringComparison.OrdinalIgnoreCase))
                        return Count(new RuleLiteral(RuleValue.OfBoolean(false)));
                    if (IsSymbol("("))
                        return Nested(() => ParseCall(token));
                    return Count(new RuleReference(token.Text, token.Position));
                case TokenKind.Symbol when token.Text == "(":
                    return Nested(() =>
                    {
                        _index++;
                        var inner = ParseOr();
                        if (!IsSymbol(")"))
                            throw new RuleExpressionException("RULE_EXPRESSION_SYNTAX", "A bracket is not closed.", Current.Position);
                        _index++;
                        return inner;
                    });
                default:
                    throw new RuleExpressionException("RULE_EXPRESSION_SYNTAX",
                        token.Kind == TokenKind.End ? "The expression ends too soon." : $"Unexpected '{token.Text}'.",
                        token.Position);
            }
        }

        private RuleCall ParseCall(Token name)
        {
            _index++;
            var arguments = new List<RuleNode>();
            if (!IsSymbol(")"))
            {
                arguments.Add(ParseOr());
                while (IsSymbol(","))
                {
                    _index++;
                    arguments.Add(ParseOr());
                }
            }

            if (!IsSymbol(")"))
                throw new RuleExpressionException("RULE_EXPRESSION_SYNTAX", "A function call is not closed.", Current.Position);
            _index++;
            return Count(new RuleCall(name.Text.ToLowerInvariant(), arguments, name.Position));
        }
    }
}
