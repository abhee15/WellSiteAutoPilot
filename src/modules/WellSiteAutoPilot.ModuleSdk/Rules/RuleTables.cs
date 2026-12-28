using System.Globalization;

namespace WellSiteAutoPilot.ModuleSdk.Rules;

/// <summary>
/// A lookup table of a rules module: engineering data the logic reads, the same for every asset it runs on. Each row has a key
/// (a number, or a piece of text when <see cref="TextKeys"/>) and one number for each of the <see cref="Columns"/>, in order.
/// <see cref="Match"/> says how a key finds a row: <see cref="ExactMatch"/> the row with that key, <see cref="BelowMatch"/> the
/// last row whose key is at or below it, <see cref="InterpolateMatch"/> the straight line between the rows on either side.
/// Number keys rise strictly from row to row.
/// </summary>
public sealed record RulesProgramTable(
    string Id,
    IReadOnlyList<string> Columns,
    IReadOnlyList<RulesProgramTableRow> Rows,
    string Match = RulesProgramTable.ExactMatch,
    bool TextKeys = false)
{
    public const string ExactMatch = "exact";
    public const string BelowMatch = "below";
    public const string InterpolateMatch = "interpolate";
}

/// <summary>One row of a lookup table: its key (Key for a number, KeyText for text) and one value for each column.</summary>
public sealed record RulesProgramTableRow(IReadOnlyList<decimal> Values, decimal? Key = null, string? KeyText = null);

/// <summary>
/// How a rules formula reads a lookup table, shared by the rules engine and by modules written from rules, so both find the
/// same row, work out the same value to the last digit and fail with the same code.
/// </summary>
public static class RuleTables
{
    /// <summary>The coded failure for a key the table holds no row for.</summary>
    public const string NoRowCode = "RULES_TABLE_NO_ROW";

    /// <summary>The coded failure for a table or column the module does not hold, which a checked module never reaches.</summary>
    public const string UnknownCode = "RULES_TABLE_UNKNOWN";

    /// <summary>The column's value for a number key, by the table's match.</summary>
    public static decimal Lookup(RulesProgramTable table, string column, decimal key)
    {
        ArgumentNullException.ThrowIfNull(table);
        var at = ColumnIndex(table, column);
        RequireNumberKeys(table);
        var rows = table.Rows;
        var index = LastAtOrBelow(rows, key);
        switch (table.Match)
        {
            case RulesProgramTable.ExactMatch:
                if (index < 0 || rows[index].Key != key) throw NoRow(table, key);
                return rows[index].Values[at];
            case RulesProgramTable.BelowMatch:
                if (index < 0) throw NoRow(table, key);
                return rows[index].Values[at];
            case RulesProgramTable.InterpolateMatch:
                if (index < 0) throw NoRow(table, key);
                var low = rows[index];
                if (low.Key == key) return low.Values[at];
                if (index + 1 >= rows.Count) throw NoRow(table, key);
                var high = rows[index + 1];
                var k0 = low.Key!.Value;
                var v0 = low.Values[at];
                // v0 + (v1 - v0) * (key - k0) / (k1 - k0), in this order, so every runner rounds the same way.
                return v0 + RuleMath.Divide((high.Values[at] - v0) * (key - k0), high.Key!.Value - k0);
            default:
                throw Unknown($"The table '{table.Id}' has a match the runtime does not know: '{table.Match}'.");
        }
    }

    /// <summary>The column's value for a text key: the row with exactly that key.</summary>
    public static decimal Lookup(RulesProgramTable table, string column, string key)
    {
        ArgumentNullException.ThrowIfNull(table);
        ArgumentNullException.ThrowIfNull(key);
        var at = ColumnIndex(table, column);
        RequireTextKeys(table);
        foreach (var row in table.Rows)
            if (string.Equals(row.KeyText, key, StringComparison.Ordinal)) return row.Values[at];
        throw NoRow(table, key);
    }

    /// <summary>True when <see cref="Lookup(RulesProgramTable, string, decimal)"/> finds a value for the key.</summary>
    public static bool InTable(RulesProgramTable table, decimal key)
    {
        ArgumentNullException.ThrowIfNull(table);
        RequireNumberKeys(table);
        var rows = table.Rows;
        var index = LastAtOrBelow(rows, key);
        return table.Match switch
        {
            RulesProgramTable.ExactMatch => index >= 0 && rows[index].Key == key,
            RulesProgramTable.BelowMatch => index >= 0,
            RulesProgramTable.InterpolateMatch => index >= 0 && (rows[index].Key == key || index + 1 < rows.Count),
            _ => throw Unknown($"The table '{table.Id}' has a match the runtime does not know: '{table.Match}'.")
        };
    }

    /// <summary>True when the table has a row with exactly this text key.</summary>
    public static bool InTable(RulesProgramTable table, string key)
    {
        ArgumentNullException.ThrowIfNull(table);
        ArgumentNullException.ThrowIfNull(key);
        RequireTextKeys(table);
        return table.Rows.Any(row => string.Equals(row.KeyText, key, StringComparison.Ordinal));
    }

    private static RuleExpressionException NoRow(RulesProgramTable table, decimal key) =>
        new(NoRowCode, $"The table '{table.Id}' has no row for {key.ToString(CultureInfo.InvariantCulture)}" +
            (table.Match == RulesProgramTable.ExactMatch ? "." : " in its range.") + $" Test inTable({table.Id}, ...) before reading it.");

    private static RuleExpressionException NoRow(RulesProgramTable table, string key) =>
        new(NoRowCode, $"The table '{table.Id}' has no row for \"{key}\". Test inTable({table.Id}, ...) before reading it.");

    private static RuleExpressionException Unknown(string message) => new(UnknownCode, message);

    private static int ColumnIndex(RulesProgramTable table, string column)
    {
        for (var index = 0; index < table.Columns.Count; index++)
            if (string.Equals(table.Columns[index], column, StringComparison.Ordinal)) return index;
        throw Unknown($"The table '{table.Id}' has no column '{column}'.");
    }

    private static void RequireNumberKeys(RulesProgramTable table)
    {
        if (table.TextKeys) throw Unknown($"The table '{table.Id}' is keyed by text, not by a number.");
    }

    private static void RequireTextKeys(RulesProgramTable table)
    {
        if (!table.TextKeys) throw Unknown($"The table '{table.Id}' is keyed by a number, not by text.");
    }

    // The index of the last row whose key is at or below the key, or -1 when the key is below the first row. Keys rise strictly.
    private static int LastAtOrBelow(IReadOnlyList<RulesProgramTableRow> rows, decimal key)
    {
        int low = 0, high = rows.Count - 1, found = -1;
        while (low <= high)
        {
            var middle = low + (high - low) / 2;
            if (rows[middle].Key!.Value <= key)
            {
                found = middle;
                low = middle + 1;
            }
            else high = middle - 1;
        }
        return found;
    }
}
