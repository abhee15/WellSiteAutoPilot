namespace WellSiteAutoPilot.ModuleSdk.Rules;

/// <summary>
/// The arithmetic and functions a rules formula uses, shared by the rules engine and by modules written from rules, so both
/// work a number out the same way and fail with the same codes.
/// </summary>
public static class RuleMath
{
    /// <summary>The coded failure for a number outside the decimal range, from any operator or function.</summary>
    public static RuleExpressionException Overflow() => new("RULE_EXPRESSION_OVERFLOW", "A number is too large.");

    public static decimal Divide(decimal left, decimal right) =>
        right == 0m ? throw new RuleExpressionException("RULE_EXPRESSION_DIVIDE_BY_ZERO", "Division by zero.") : left / right;

    public static decimal Min(params decimal[] numbers)
    {
        ArgumentNullException.ThrowIfNull(numbers);
        return numbers.Min();
    }

    public static decimal Max(params decimal[] numbers)
    {
        ArgumentNullException.ThrowIfNull(numbers);
        return numbers.Max();
    }

    public static decimal Avg(params decimal[] numbers)
    {
        ArgumentNullException.ThrowIfNull(numbers);
        return numbers.Sum() / numbers.Length;
    }

    public static decimal Abs(decimal value) => Math.Abs(value);

    /// <summary>Rounds to 0 to 10 decimals; halves round away from zero.</summary>
    public static decimal Round(decimal value, decimal decimals = 0m) =>
        Math.Round(value, Places(decimals), MidpointRounding.AwayFromZero);

    public static decimal Ceil(decimal value, decimal decimals = 0m) => Scaled(value, decimals, Math.Ceiling);

    public static decimal Floor(decimal value, decimal decimals = 0m) => Scaled(value, decimals, Math.Floor);

    public static decimal Clamp(decimal value, decimal lowest, decimal highest) => Math.Min(Math.Max(value, lowest), highest);

    private static int Places(decimal decimals) => (int)Math.Clamp(decimals, 0m, 10m);

    private static decimal Scaled(decimal value, decimal decimals, Func<decimal, decimal> round)
    {
        var factor = (decimal)Math.Pow(10, Places(decimals));
        return round(value * factor) / factor;
    }
}
