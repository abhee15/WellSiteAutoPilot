namespace WellSiteAutoPilot.ModuleSdk.Rules;

/// <summary>
/// The named values a formula reads in one run: the inputs, the settings, the calculations worked out so far, and the
/// state the last completed run left, which <see cref="Previous"/> reads; and the module's lookup tables, which
/// <see cref="Lookup(string, string, decimal)"/> and <see cref="InTable(string, decimal)"/> read. A name with no value in this
/// run fails the run with a code, never with a missing key.
/// </summary>
public sealed class RuleValues(IReadOnlyDictionary<string, RuleValue> values, IReadOnlyDictionary<string, RulesProgramTable>? tables = null)
{
    private static readonly IReadOnlyDictionary<string, RulesProgramTable> NoTables =
        new Dictionary<string, RulesProgramTable>(StringComparer.Ordinal);

    public const string MissingValueCode = "RULE_EXPRESSION_MISSING_VALUE";
    public const string NoPreviousCode = "RULES_STATE_NO_PREVIOUS";

    /// <summary>Every value by name, including the previous state under <see cref="PreviousKey"/>.</summary>
    public IReadOnlyDictionary<string, RuleValue> All { get; } = values ?? throw new ArgumentNullException(nameof(values));

    /// <summary>The module's lookup tables by id.</summary>
    public IReadOnlyDictionary<string, RulesProgramTable> Tables { get; } = tables ?? NoTables;

    /// <summary>The name under which the value a state item had after the last completed run is kept.</summary>
    public static string PreviousKey(string name) => "previous:" + name;

    public RuleValue Value(string name) => All.TryGetValue(name, out var value) ? value : throw MissingValue(name);

    public decimal Number(string name) => Value(name).Number;

    public bool Bool(string name) => Value(name).Boolean;

    public string Text(string name) => Value(name).Text;

    /// <summary>True when the name has a value in this run, as hasValue tests an optional input or setting.</summary>
    public bool Has(string name) => All.ContainsKey(name);

    public RuleValue Previous(string name) => All.TryGetValue(PreviousKey(name), out var last) ? last : throw NoPrevious(name);

    public bool HasPrevious(string name) => All.ContainsKey(PreviousKey(name));

    /// <summary>The value of a column of a lookup table for a number key, as lookup(Table, Column, key) reads it.</summary>
    public decimal Lookup(string table, string column, decimal key) => RuleTables.Lookup(Table(table), column, key);

    /// <summary>The value of a column of a lookup table for a text key, as lookup(Table, Column, key) reads it.</summary>
    public decimal Lookup(string table, string column, string key) => RuleTables.Lookup(Table(table), column, key);

    /// <summary>True when lookup finds a value for the number key, as inTable(Table, key) tests it.</summary>
    public bool InTable(string table, decimal key) => RuleTables.InTable(Table(table), key);

    /// <summary>True when lookup finds a value for the text key, as inTable(Table, key) tests it.</summary>
    public bool InTable(string table, string key) => RuleTables.InTable(Table(table), key);

    private RulesProgramTable Table(string name) =>
        Tables.TryGetValue(name, out var table)
            ? table
            : throw new RuleExpressionException(RuleTables.UnknownCode, $"'{name}' is not a table of this module.");

    /// <summary>The coded failure for a name with no value in this run.</summary>
    public static RuleExpressionException MissingValue(string name, int position = -1) =>
        new(MissingValueCode,
            $"'{name}' has no value in this run. Test an optional input or setting with hasValue({name}) before using it.", position)
        {
            ValueName = name
        };

    /// <summary>The coded failure for a state item the last completed run left no value for.</summary>
    public static RuleExpressionException NoPrevious(string name, int position = -1) =>
        new(NoPreviousCode,
            $"'{name}' has no value from a previous run. Test hasPrevious({name}) before using previous.", position);
}
