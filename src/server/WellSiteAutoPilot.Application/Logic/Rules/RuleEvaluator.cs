using WellSiteAutoPilot.ModuleSdk.Rules;

namespace WellSiteAutoPilot.Application.Logic.Rules;

/// <summary>
/// A function an expression may call. Parameters name the values it takes; those from Minimum on are optional, and a
/// maximum above the number named means it takes more of the last kind.
/// </summary>
public sealed record RuleFunction(string Name, IReadOnlyList<string> Parameters, int MinimumArguments, int MaximumArguments, string Summary)
{
    public string Signature
    {
        get
        {
            var parts = Parameters.Select((name, index) => index < MinimumArguments ? name : name + "?").ToList();
            if (MaximumArguments > Parameters.Count) parts.Add("...");
            return $"{Name}({string.Join(", ", parts)})";
        }
    }
}

/// <summary>
/// Checks an expression against the kinds of the values it may read, and evaluates it. Both walk the same tree so
/// what authoring accepts is exactly what a run evaluates.
/// </summary>
public static class RuleEvaluator
{
    public static IReadOnlyList<RuleFunction> Functions { get; } =
    [
        new("min", ["a", "b"], 2, 8, "The smallest of the numbers."),
        new("max", ["a", "b"], 2, 8, "The largest of the numbers."),
        new("avg", ["a"], 1, 8, "The average of the numbers."),
        new("abs", ["value"], 1, 1, "The number without its sign."),
        new("round", ["value", "decimals"], 1, 2, "Rounds a number to 0 to 10 decimals (default 0); halves round away from zero."),
        new("ceil", ["value", "decimals"], 1, 2, "Rounds a number up to 0 to 10 decimals (default 0)."),
        new("floor", ["value", "decimals"], 1, 2, "Rounds a number down to 0 to 10 decimals (default 0)."),
        new("clamp", ["value", "lowest", "highest"], 3, 3, "Holds a number between a lowest and a highest value."),
        new("if", ["condition", "then", "otherwise"], 3, 3, "The second value when the condition is true, otherwise the third. Both must be the same kind."),
        new("hasValue", ["input"], 1, 1, "True when an optional input or setting has a value in this run. Only optional ones can be tested."),
        new("previous", ["state"], 1, 1, "The value a state item had at the end of the last completed run of this logic on this asset. Fails the run when there is none; test hasPrevious first."),
        new("hasPrevious", ["state"], 1, 1, "True when the last completed run of this logic on this asset left a value for the state item."),
        new("lookup", ["table", "column", "key"], 3, 3, "The value of a column of a lookup table for a key, found the way the table matches: the row with the key, the last row at or below it, or the straight line between the rows around it. Fails the run when the table has no row for the key; test inTable first."),
        new("inTable", ["table", "key"], 2, 2, "True when lookup finds a value in the table for the key.")
    ];

    /// <summary>Where the value a state item had at the end of the last completed run is kept among the values of a run.</summary>
    public static string PreviousKey(string name) => RuleValues.PreviousKey(name);

    private static readonly Dictionary<string, RuleFunction> FunctionsByName =
                Functions.ToDictionary(function => function.Name, StringComparer.OrdinalIgnoreCase);

    public static IReadOnlyCollection<string> FunctionNames => FunctionsByName.Keys;

    /// <summary>Returns the kind the expression produces, or throws with the reason it cannot be used.</summary>
    public static RuleValueKind Check(RuleNode node, IReadOnlyDictionary<string, RuleValueKind> known) =>
        Check(node, new RuleScope(known));

    /// <summary>Returns the kind the expression produces in a scope that also knows optional inputs and enum value sets.</summary>
    public static RuleValueKind Check(RuleNode node, RuleScope scope)
    {
        var known = scope.Kinds;
        switch (node)
        {
            case RuleLiteral literal:
                return literal.Value.Kind;
            case RuleReference reference:
                if (!known.TryGetValue(reference.Name, out var kind))
                    throw scope.Tables.ContainsKey(reference.Name)
                        ? new RuleExpressionException("RULE_EXPRESSION_TABLE_VALUE",
                            $"'{reference.Name}' is a table; read a value from it with lookup({reference.Name}, Column, key).", reference.Position)
                        : new RuleExpressionException("RULE_EXPRESSION_UNKNOWN_NAME",
                            $"'{reference.Name}' is not a value in this module.", reference.Position);
                return kind;
            case RuleUnary unary:
                var operand = Check(unary.Operand, scope);
                Require(operand, unary.Operator == "not" ? RuleValueKind.Boolean : RuleValueKind.Number, unary.Operator, unary.Position);
                return operand;
            case RuleBinary binary:
                return CheckBinary(binary, scope);
            case RuleCall call:
                return CheckCall(call, scope);
            default:
                throw new RuleExpressionException("RULE_EXPRESSION_SYNTAX", "Unsupported expression.");
        }
    }

    private static RuleValueKind CheckBinary(RuleBinary binary, RuleScope scope)
    {
        var left = Check(binary.Left, scope);
        var right = Check(binary.Right, scope);
        switch (binary.Operator)
        {
            case "+" or "-" or "*" or "/":
                Require(left, RuleValueKind.Number, binary.Operator, binary.Position);
                Require(right, RuleValueKind.Number, binary.Operator, binary.Position);
                return RuleValueKind.Number;
            case "<" or "<=" or ">" or ">=":
                Require(left, RuleValueKind.Number, binary.Operator, binary.Position);
                Require(right, RuleValueKind.Number, binary.Operator, binary.Position);
                return RuleValueKind.Boolean;
            case "==" or "!=":
                if (left != right)
                    throw new RuleExpressionException("RULE_EXPRESSION_TYPE", "Both sides of a comparison must be the same kind.", binary.Position);
                                    CheckEnumLiteral(binary.Left, binary.Right, scope);
                                    CheckEnumLiteral(binary.Right, binary.Left, scope);
                return RuleValueKind.Boolean;
            default:
                Require(left, RuleValueKind.Boolean, binary.Operator, binary.Position);
                Require(right, RuleValueKind.Boolean, binary.Operator, binary.Position);
                return RuleValueKind.Boolean;
        }
    }

    private static void CheckEnumLiteral(RuleNode side, RuleNode other, RuleScope scope)
    {
        if (side is RuleReference reference && other is RuleLiteral { Value.Kind: RuleValueKind.Text } literal &&
            scope.Enums.TryGetValue(reference.Name, out var allowed) && !allowed.Contains(literal.Value.Text!, StringComparer.Ordinal))
            throw new RuleExpressionException("RULE_EXPRESSION_ENUM_VALUE",
                $"'{literal.Value.Text}' is not one of the values of '{reference.Name}': {string.Join(", ", allowed)}.");
    }

    private static RuleValueKind CheckCall(RuleCall call, RuleScope scope)
    {
        if (!FunctionsByName.TryGetValue(call.Name, out var function))
            throw new RuleExpressionException("RULE_EXPRESSION_UNKNOWN_FUNCTION",
                $"'{call.Name}' is not a function.", call.Position);
        if (call.Arguments.Count < function.MinimumArguments || call.Arguments.Count > function.MaximumArguments)
            throw new RuleExpressionException("RULE_EXPRESSION_ARGUMENTS",
                $"'{call.Name}' takes {function.MinimumArguments}{(function.MaximumArguments == function.MinimumArguments ? string.Empty : $" to {function.MaximumArguments}")} values.", call.Position);

        if (call.Name == "hasvalue")
        {
            if (call.Arguments[0] is not RuleReference named || !scope.Kinds.ContainsKey(named.Name))
                throw new RuleExpressionException("RULE_EXPRESSION_UNKNOWN_NAME", "hasValue needs the name of an input.", call.Position);
            if (!scope.Optional.Contains(named.Name))
                throw new RuleExpressionException("RULE_EXPRESSION_NOT_OPTIONAL",
                    $"'{named.Name}' always has a value in a run. Mark the input or setting optional to test it.", named.Position);
            return RuleValueKind.Boolean;
        }

        if (call.Name is "previous" or "hasprevious")
        {
            if (call.Arguments[0] is not RuleReference item || !scope.State.TryGetValue(item.Name, out var stateKind))
                throw new RuleExpressionException("RULE_EXPRESSION_UNKNOWN_STATE",
                    $"{call.Name} needs the name of a state item the module declares.", call.Position);
            return call.Name == "previous" ? stateKind : RuleValueKind.Boolean;
        }

        if (call.Name is "lookup" or "intable")
            return CheckTableCall(call, scope);

        var kinds = call.Arguments.Select(argument => Check(argument, scope)).ToList();
        if (call.Name == "if")
        {
            Require(kinds[0], RuleValueKind.Boolean, "if", call.Position);
            if (kinds[1] != kinds[2])
                throw new RuleExpressionException("RULE_EXPRESSION_TYPE", "Both results of 'if' must be the same kind.", call.Position);
            return kinds[1];
        }

        foreach (var kind in kinds) Require(kind, RuleValueKind.Number, call.Name, call.Position);
        return RuleValueKind.Number;
    }

    // lookup(Table, Column, key) and inTable(Table, key): the table and the column are names the module declares, never
    // expressions; the key is any expression of the kind the table is keyed by.
    private static RuleValueKind CheckTableCall(RuleCall call, RuleScope scope)
    {
        if (call.Arguments[0] is not RuleReference named || !scope.Tables.TryGetValue(named.Name, out var table))
            throw new RuleExpressionException("RULE_EXPRESSION_UNKNOWN_TABLE",
                $"{(call.Name == "lookup" ? "lookup" : "inTable")} needs the name of a table the module declares.",
                call.Arguments[0] is RuleReference other ? other.Position : call.Position);
        var key = call.Arguments[^1];
        if (call.Name == "lookup")
        {
            if (call.Arguments[1] is not RuleReference column || !table.Columns.Contains(column.Name, StringComparer.Ordinal))
                throw new RuleExpressionException("RULE_EXPRESSION_UNKNOWN_COLUMN",
                    $"The second value of lookup is a column of '{table.Id}': {string.Join(", ", table.Columns)}.",
                    call.Arguments[1] is RuleReference wrong ? wrong.Position : call.Position);
        }
        var expected = table.TextKeys ? RuleValueKind.Text : RuleValueKind.Number;
        if (Check(key, scope) != expected)
            throw new RuleExpressionException("RULE_EXPRESSION_TYPE",
                $"The table '{table.Id}' is keyed by {(table.TextKeys ? "text" : "a number")}.", call.Position);
        return call.Name == "lookup" ? RuleValueKind.Number : RuleValueKind.Boolean;
    }

    private static void Require(RuleValueKind actual, RuleValueKind expected, string what, int position)
    {
        if (actual != expected)
            throw new RuleExpressionException("RULE_EXPRESSION_TYPE", $"'{what}' needs {expected.ToString().ToLowerInvariant()} values.", position);
    }

    /// <summary>Evaluates a checked expression. Division by zero, overflow and missing values fail the run with a code.</summary>
    public static RuleValue Evaluate(RuleNode node, IReadOnlyDictionary<string, RuleValue> values) => Evaluate(node, new RuleValues(values));

    /// <summary>
    /// Evaluates a checked expression over a run's values and the module's lookup tables. Division by zero, overflow, missing
    /// values and a key a table has no row for fail the run with a code.
    /// </summary>
    public static RuleValue Evaluate(RuleNode node, RuleValues values)
    {
        ArgumentNullException.ThrowIfNull(values);
        try
        {
            return EvaluateNode(node, values);
        }
        catch (OverflowException)
        {
            throw Overflow();
        }
    }

    /// <summary>The coded failure for a number outside the decimal range, from any operator or function.</summary>
    internal static RuleExpressionException Overflow() => RuleMath.Overflow();

    private static RuleValue EvaluateNode(RuleNode node, RuleValues values)
    {
        switch (node)
        {
            case RuleLiteral literal:
                return literal.Value;
            case RuleReference reference:
                return values.All.TryGetValue(reference.Name, out var value)
                    ? value
                    : throw RuleValues.MissingValue(reference.Name, reference.Position);
            case RuleUnary unary:
                var operand = EvaluateNode(unary.Operand, values);
                return unary.Operator == "not" ? RuleValue.OfBoolean(!operand.Boolean) : RuleValue.OfNumber(-operand.Number);
            case RuleBinary binary:
                return EvaluateBinary(binary, values);
            case RuleCall call:
                return EvaluateCall(call, values);
            default:
                throw new RuleExpressionException("RULE_EXPRESSION_SYNTAX", "Unsupported expression.");
        }
    }

    private static RuleValue EvaluateBinary(RuleBinary binary, RuleValues values)
    {
        var left = EvaluateNode(binary.Left, values);
        if (binary.Operator == "and" && !left.Boolean) return RuleValue.OfBoolean(false);
        if (binary.Operator == "or" && left.Boolean) return RuleValue.OfBoolean(true);
        var right = EvaluateNode(binary.Right, values);
        return binary.Operator switch
        {
            "+" => RuleValue.OfNumber(left.Number + right.Number),
            "-" => RuleValue.OfNumber(left.Number - right.Number),
            "*" => RuleValue.OfNumber(left.Number * right.Number),
            "/" => RuleValue.OfNumber(RuleMath.Divide(left.Number, right.Number)),
            "<" => RuleValue.OfBoolean(left.Number < right.Number),
            "<=" => RuleValue.OfBoolean(left.Number <= right.Number),
            ">" => RuleValue.OfBoolean(left.Number > right.Number),
            ">=" => RuleValue.OfBoolean(left.Number >= right.Number),
            "==" => RuleValue.OfBoolean(left.Equals(right)),
            "!=" => RuleValue.OfBoolean(!left.Equals(right)),
            _ => RuleValue.OfBoolean(right.Boolean)
        };
    }

    private static RuleValue EvaluateCall(RuleCall call, RuleValues values)
    {
        if (call.Name == "hasvalue")
            return RuleValue.OfBoolean(call.Arguments[0] is RuleReference named && values.Has(named.Name));
        if (call.Name is "previous" or "hasprevious")
        {
            var name = ((RuleReference)call.Arguments[0]).Name;
            if (call.Name == "hasprevious") return RuleValue.OfBoolean(values.HasPrevious(name));
            return values.All.TryGetValue(PreviousKey(name), out var last)
                ? last
                : throw RuleValues.NoPrevious(name, call.Position);
        }

        if (call.Name is "lookup" or "intable")
        {
            // The tables themselves live in the SDK, so a module written from rules finds the same row and the same value.
            var table = ((RuleReference)call.Arguments[0]).Name;
            var key = EvaluateNode(call.Arguments[^1], values);
            if (call.Name == "intable")
                return RuleValue.OfBoolean(key.Kind == RuleValueKind.Text ? values.InTable(table, key.Text) : values.InTable(table, key.Number));
            var column = ((RuleReference)call.Arguments[1]).Name;
            return RuleValue.OfNumber(key.Kind == RuleValueKind.Text
                ? values.Lookup(table, column, key.Text)
                : values.Lookup(table, column, key.Number));
        }

        if (call.Name == "if")
            return EvaluateNode(call.Arguments[0], values).Boolean
                ? EvaluateNode(call.Arguments[1], values)
                : EvaluateNode(call.Arguments[2], values);

        // The functions themselves live in the SDK, so a module written from rules works a number out exactly as this does.
        var numbers = call.Arguments.Select(argument => EvaluateNode(argument, values).Number).ToArray();
        var decimals = numbers.Length > 1 ? numbers[1] : 0m;
        return RuleValue.OfNumber(call.Name switch
        {
            "min" => RuleMath.Min(numbers),
            "max" => RuleMath.Max(numbers),
            "avg" => RuleMath.Avg(numbers),
            "abs" => RuleMath.Abs(numbers[0]),
            "round" => RuleMath.Round(numbers[0], decimals),
            "ceil" => RuleMath.Ceil(numbers[0], decimals),
            "floor" => RuleMath.Floor(numbers[0], decimals),
            _ => RuleMath.Clamp(numbers[0], numbers[1], numbers[2])
        });
    }
}

/// <summary>
/// What an expression may read: value kinds, which inputs are optional, the value set of each enum, the state items and the
/// lookup tables.
/// </summary>
public sealed class RuleScope(IReadOnlyDictionary<string, RuleValueKind> kinds, ISet<string>? optional = null,
    IReadOnlyDictionary<string, IReadOnlyList<string>>? enums = null, IReadOnlyDictionary<string, RuleValueKind>? state = null,
    IReadOnlyDictionary<string, RulesProgramTable>? tables = null)
{
    public IReadOnlyDictionary<string, RulesProgramTable> Tables { get; } =
        tables ?? new Dictionary<string, RulesProgramTable>(StringComparer.Ordinal);
    public IReadOnlyDictionary<string, RuleValueKind> State { get; } = state ?? new Dictionary<string, RuleValueKind>(StringComparer.Ordinal);
    public IReadOnlyDictionary<string, RuleValueKind> Kinds { get; } = kinds;
    public ISet<string> Optional { get; } = optional ?? new HashSet<string>(StringComparer.Ordinal);
    public IReadOnlyDictionary<string, IReadOnlyList<string>> Enums { get; } =
        enums ?? new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
}
