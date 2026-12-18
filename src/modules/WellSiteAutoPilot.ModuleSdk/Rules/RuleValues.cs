namespace WellSiteAutoPilot.ModuleSdk.Rules;

/// <summary>
/// The named values a formula reads in one run: the inputs, the settings, the calculations worked out so far, and the
/// state the last completed run left, which <see cref="Previous"/> reads. A name with no value in this run fails the run
/// with a code, never with a missing key.
/// </summary>
public sealed class RuleValues(IReadOnlyDictionary<string, RuleValue> values)
{
    public const string MissingValueCode = "RULE_EXPRESSION_MISSING_VALUE";
    public const string NoPreviousCode = "RULES_STATE_NO_PREVIOUS";

    /// <summary>Every value by name, including the previous state under <see cref="PreviousKey"/>.</summary>
    public IReadOnlyDictionary<string, RuleValue> All { get; } = values ?? throw new ArgumentNullException(nameof(values));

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
