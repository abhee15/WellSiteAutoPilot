using System.Globalization;
using WellSiteAutoPilot.Domain.Logic;
using WellSiteAutoPilot.ModuleSdk.Rules;

namespace WellSiteAutoPilot.Application.Logic.Rules;

/// <summary>One thing wrong with a definition: where (a path, and the character range inside an expression when known) and why.</summary>
public sealed record RulesIssue(string Code, string Path, string Message, int Start = -1, int End = -1);

/// <summary>Checks a definition against the module's inputs, and runs it. Pure: no I/O, no clock, no randomness.</summary>
public static class RulesEngine
{
    public const int MaximumReasonLength = RulesRuntime.MaximumReasonLength;
    public const int MaximumStateValueLength = RulesRuntime.MaximumStateValueLength;
    public const string AuditElementMissing = RulesRuntime.AuditElementMissing;
    public const string HistoryWindowEmpty = RulesRuntime.HistoryWindowEmpty;
    public const string OncePerPrefix = RulesRuntime.OncePerPrefix;

    public static IReadOnlyList<RulesIssue> Validate(RulesDefinition definition, IReadOnlyCollection<string> inputNames) =>
        Validate(definition, inputNames.Select(name => new RulesInput(name, null)).ToArray());

    public static IReadOnlyList<RulesIssue> Validate(RulesDefinition definition, IReadOnlyCollection<RulesInput> inputs)
    {
        var issues = new List<RulesIssue>();
        var kindMap = new Dictionary<string, RuleValueKind>(StringComparer.Ordinal);
        var optional = new HashSet<string>(StringComparer.Ordinal);
        var enums = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
        var settingKinds = new Dictionary<string, RuleValueKind>(StringComparer.Ordinal);
        var optionalSettings = new HashSet<string>(StringComparer.Ordinal);
        foreach (var input in inputs)
        {
            var isEnum = input.Kind == RulesInput.EnumKind;
            kindMap[input.Name] = isEnum ? RuleValueKind.Text : RuleValueKind.Number;
            if (!input.Required) optional.Add(input.Name);
            if (isEnum) enums[input.Name] = input.Values ?? [];
        }
        var stateKinds = new Dictionary<string, RuleValueKind>(StringComparer.Ordinal);
        ValidateState(definition, stateKinds, issues);
        var tables = ValidateTables(definition, issues);
        var scope = new RuleScope(kindMap, optional, enums, stateKinds, tables);
        var kinds = kindMap;

        if (definition.Parameters.Count > RulesDefinition.MaximumItems ||
            definition.Calculations.Count > RulesDefinition.MaximumItems ||
            definition.Rules.Count > (definition.HasDecisions ? RulesDefinition.MaximumDecisionRules : RulesDefinition.MaximumItems) ||
            definition.Constraints?.Count > RulesDefinition.MaximumItems ||
            definition.Audits?.Count > RulesDefinition.MaximumItems ||
            definition.State?.Count > RulesDefinition.MaximumItems ||
            definition.ClearAlarms?.Count > RulesDefinition.MaximumItems)
            issues.Add(new("RULES_TOO_MANY_ITEMS", "", "A module may have at most 32 settings, calculations, rules, constraints, audits, state items and cleared alarms."));
        ValidateDecisions(definition, issues);
        ValidateNotes(definition, inputs, issues);

        for (var i = 0; i < definition.Parameters.Count; i++)
        {
            var p = definition.Parameters[i];
            var path = $"parameters[{i}]";
            var kind = p.EffectiveKind switch
            {
                RulesParameter.BoolKind => RuleValueKind.Boolean,
                RulesParameter.EnumKind => RuleValueKind.Text,
                _ => RuleValueKind.Number
            };
            if (p.EffectiveKind is not (RulesParameter.NumberKind or RulesParameter.BoolKind or RulesParameter.EnumKind))
                issues.Add(new("RULES_PARAMETER_KIND_INVALID", path + ".kind", "A setting is a number, a bool or an enum."));
            if (!Declare(kinds, p.Id, path, issues, kind)) continue;
            settingKinds[p.Id] = kind;
            if (p.Optional)
            {
                optionalSettings.Add(p.Id);
                optional.Add(p.Id);
                if (p.Default is not null || p.DefaultValue is not null)
                    issues.Add(new("RULES_OPTIONAL_DEFAULT", path, "An optional setting has no default."));
            }
            else if (kind != RuleValueKind.Text && p.Default is null)
                issues.Add(new("RULES_DEFAULT_REQUIRED", path, "A setting needs a default, or mark it optional."));

            if (kind == RuleValueKind.Boolean)
            {
                if (p.Default is not (null or 0m or 1m))
                    issues.Add(new("RULES_DEFAULT_OUT_OF_RANGE", path, "A bool setting defaults to 0 (false) or 1 (true)."));
                continue;
            }

            if (kind == RuleValueKind.Text)
            {
                ValidateEnumSetting(p, path, issues);
                if (p.Values is { Count: > 0 } allowed) enums[p.Id] = allowed;
                continue;
            }

            if (p.Minimum is { } min && p.Maximum is { } max && min > max)
                issues.Add(new("RULES_RANGE_INVALID", path, "The allowed minimum is above the allowed maximum."));
            if (p.Default is { } value && ((p.Minimum is { } lo && value < lo) || (p.Maximum is { } hi && value > hi)))
                issues.Add(new("RULES_DEFAULT_OUT_OF_RANGE", path, "The default is outside the allowed range."));
        }

        ValidateConstraints(definition, settingKinds, enums, optionalSettings, issues);
        ValidateAudits(definition, inputs, settingKinds, scope, issues);
        ValidateAlarmList(definition.ClearAlarms, "clearAlarms", issues);
        for (var i = 0; i < definition.Calculations.Count; i++)
        {
            var path = $"calculations[{i}]";
            var calculation = definition.Calculations[i];
            // A calculation reads only what is declared before it, so order is the order of working.
            var kind = Check(calculation.Expression, scope, path + ".expression", issues);
            if (calculation.EffectiveKind is not (RulesCalculation.NumberKind or RulesCalculation.BoolKind))
                issues.Add(new("RULES_CALCULATION_KIND_INVALID", path + ".kind", "A calculation is a number or a yes or no (bool)."));
            // A yes or no calculation names a condition once, so rules, invariants and state updates can read it by name.
            var declared = calculation.IsCondition ? RuleValueKind.Boolean : RuleValueKind.Number;
            if (kind is { } found && found != declared)
                issues.Add(new("RULE_EXPRESSION_TYPE", path + ".expression", calculation.IsCondition
                    ? "A yes or no calculation must be true or false, such as Fillage < 40."
                    : "A calculation must produce a number.", 0, calculation.Expression.Length));
            if (calculation.IsCondition && !string.IsNullOrWhiteSpace(calculation.Unit))
                issues.Add(new("RULES_CALCULATION_UNIT", path + ".unit", "A yes or no calculation has no unit."));
            Declare(kinds, calculation.Id, path, issues, declared);
        }

        var ruleIds = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < definition.Rules.Count; i++)
        {
            var rule = definition.Rules[i];
            var path = $"rules[{i}]";
            if (!IsIdentifier(rule.Id) || !ruleIds.Add(rule.Id))
                issues.Add(new("RULES_ID_INVALID", path, "A rule needs a unique name of letters, digits and underscores."));
            var when = Check(rule.When, scope, path + ".when", issues);
            if (when is { } w && w != RuleValueKind.Boolean)
                issues.Add(new("RULE_EXPRESSION_TYPE", path + ".when", "A condition must be true or false.", 0, rule.When.Length));
            if (string.IsNullOrWhiteSpace(rule.Reason) || rule.Reason.Length > MaximumReasonLength)
                issues.Add(new("RULES_REASON_REQUIRED", path + ".reason", "Every rule needs a reason of up to 500 characters."));
            else
                ValidateTemplate(rule.Reason, kinds, scope, path + ".reason", issues);
            if (rule.ReasonCode is not null && !IsOutcomeCode(rule.ReasonCode))
                issues.Add(new("RULES_REASON_CODE_INVALID", path + ".reasonCode", "The reason code is upper case letters, digits and underscores."));
            if (!IsOutcomeCode(rule.OutcomeCode))
                issues.Add(new("RULES_OUTCOME_INVALID", path + ".outcomeCode", "The outcome code is upper case letters, digits and underscores."));
            if (rule.Title is { Length: > RulesSyntax.MaximumTitleLength })
                issues.Add(new("RULES_TITLE_TOO_LONG", path + ".title", "The title is too long."));
            if (rule.Recommend is { } recommend) ValidateRecommendation(recommend, scope, path + ".recommend", issues);
            if (rule.Group is { } group)
            {
                if (rule.Recommend is not null)
                    issues.Add(new("RULES_GROUP_RECOMMEND_CONFLICT", path + ".group", "A rule recommends one setpoint or a group of setpoints, not both."));
                ValidateGroup(group, scope, path + ".group", issues);
            }
            if (rule.Alarm is { } alarm) ValidateAlarm(alarm, path + ".alarm", issues);
            if (rule.OncePer is not (null or RulesDefinition.DayGuard))
                issues.Add(new("RULES_ONCE_PER_INVALID", path + ".oncePer", "A rule can run once per \"day\" (UTC), the only guard today."));
            ValidateSet(rule.Set, scope, path + ".set", issues);
        }

        // A table's name is a name of the module like any other, though it is no value: no input, setting, calculation or
        // state item may share it. Every value is declared by now, so the check runs once, here.
        for (var i = 0; i < (definition.Tables?.Count ?? 0); i++)
        {
            var id = definition.Tables![i].Id;
            if (tables.ContainsKey(id) && (kinds.ContainsKey(id) || stateKinds.ContainsKey(id)))
                issues.Add(new("RULES_ID_INVALID", $"tables[{i}].id", $"'{id}' already names another step of the module; a table needs a name of its own."));
        }

        return issues;
    }

    /// <summary>
    /// The lookup tables of a definition: at most eight, each with its own name, a key column that is a number or text, one to
    /// eight value columns (numbers) named once in the table, a match the runtime knows ("below" and "interpolate" need number
    /// keys), and one to 128 rows, each with the key its table needs and one value for each column. Number keys rise strictly
    /// from row to row, so "below" and "interpolate" find one place for every key; text keys are unique. Returns the tables
    /// whose name and columns can be read, so formulas that read them are checked even when a row is wrong.
    /// </summary>
    private static Dictionary<string, RulesProgramTable> ValidateTables(RulesDefinition definition, List<RulesIssue> issues)
    {
        var tables = new Dictionary<string, RulesProgramTable>(StringComparer.Ordinal);
        var ids = new HashSet<string>(StringComparer.Ordinal);
        if (definition.Tables is not { } list) return tables;
        if (list.Count > RulesDefinition.MaximumTables)
            issues.Add(new("RULES_TOO_MANY_ITEMS", "tables", $"A module may have at most {RulesDefinition.MaximumTables} tables."));

        for (var i = 0; i < list.Count; i++)
        {
            var table = list[i];
            var path = $"tables[{i}]";
            var readable = true;
            if (!IsName(table.Id) || !ids.Add(table.Id))
            {
                issues.Add(new("RULES_ID_INVALID", path + ".id", "A table needs a name of letters, digits and underscores, used once."));
                readable = false;
            }

            var key = table.KeyColumn;
            if (!IsName(key.Id))
            {
                issues.Add(new("RULES_TABLE_COLUMN_INVALID", path + ".keyColumn.id", "The key column needs a name of letters, digits and underscores."));
                readable = false;
            }
            if (key.EffectiveKind is not (RulesTableColumn.NumberKind or RulesTableColumn.TextKind))
            {
                issues.Add(new("RULES_TABLE_KEY_KIND_INVALID", path + ".keyColumn.kind", "A table is keyed by a number or by text."));
                readable = false;
            }

            if (table.Columns.Count is < 1 or > RulesTable.MaximumColumns)
            {
                issues.Add(new("RULES_TABLE_COLUMNS", path + ".columns", $"A table has between 1 and {RulesTable.MaximumColumns} value columns."));
                readable = false;
            }
            var columnNames = new HashSet<string>(StringComparer.Ordinal) { key.Id };
            for (var c = 0; c < table.Columns.Count; c++)
            {
                var column = table.Columns[c];
                if (!IsName(column.Id) || !columnNames.Add(column.Id))
                {
                    issues.Add(new("RULES_TABLE_COLUMN_INVALID", $"{path}.columns[{c}].id",
                        "A column needs a name of letters, digits and underscores, used once in its table."));
                    readable = false;
                }
                if (column.EffectiveKind != RulesTableColumn.NumberKind)
                {
                    issues.Add(new("RULES_TABLE_COLUMN_INVALID", $"{path}.columns[{c}].kind", "A value column holds numbers."));
                    readable = false;
                }
            }

            var textKeys = table.HasTextKeys;
            if (table.EffectiveMatch is not (RulesTable.ExactMatch or RulesTable.BelowMatch or RulesTable.InterpolateMatch))
            {
                issues.Add(new("RULES_TABLE_MATCH_INVALID", path + ".match", "A table matches a key \"exact\", \"below\" or \"interpolate\"."));
                readable = false;
            }
            else if (textKeys && table.EffectiveMatch != RulesTable.ExactMatch)
                issues.Add(new("RULES_TABLE_MATCH_INVALID", path + ".match", "A table keyed by text matches a key exactly."));

            ValidateRows(table, path, textKeys, issues);
            if (readable)
                tables[table.Id] = new RulesProgramTable(table.Id, table.Columns.Select(column => column.Id).ToArray(), [], table.EffectiveMatch, textKeys);
        }

        return tables;
    }

    private static void ValidateRows(RulesTable table, string path, bool textKeys, List<RulesIssue> issues)
    {
        if (table.Rows.Count is < 1 or > RulesTable.MaximumRows)
            issues.Add(new("RULES_TABLE_ROWS", path + ".rows", $"A table has between 1 and {RulesTable.MaximumRows} rows."));
        decimal? last = null;
        var texts = new HashSet<string>(StringComparer.Ordinal);
        for (var r = 0; r < table.Rows.Count; r++)
        {
            var row = table.Rows[r];
            var rowPath = $"{path}.rows[{r}]";
            if (row.Values.Count != table.Columns.Count)
                issues.Add(new("RULES_TABLE_ROW_VALUES", rowPath + ".values", $"A row has one value for each of the table's {table.Columns.Count} columns."));
            if (textKeys)
            {
                if (row.Key is not null || row.KeyText is not { Length: > 0 and <= RulesSyntax.MaximumEnumValueLength } text ||
                    string.IsNullOrWhiteSpace(text))
                    issues.Add(new("RULES_TABLE_ROW_KEY", rowPath, $"A row of a table keyed by text has a keyText of 1 to {RulesSyntax.MaximumEnumValueLength} characters and no key."));
                else if (!texts.Add(text))
                    issues.Add(new("RULES_TABLE_KEYS_ORDER", rowPath + ".keyText", $"\"{text}\" is the key of an earlier row; each key is used once."));
                continue;
            }

            if (row.KeyText is not null || row.Key is not { } number)
            {
                issues.Add(new("RULES_TABLE_ROW_KEY", rowPath, "A row of a table keyed by a number has a key and no keyText."));
                continue;
            }
            if (last is { } before && number <= before)
                issues.Add(new("RULES_TABLE_KEYS_ORDER", rowPath + ".key", "Number keys rise from row to row, each above the one before."));
            last = number;
        }
    }

    // A name a module declares: letters, digits and underscores, never a function's name or a keyword.
    private static bool IsName(string? id) =>
        IsIdentifier(id) && !RuleEvaluator.FunctionNames.Contains(id!, StringComparer.OrdinalIgnoreCase) && !RulesSyntax.IsKeyword(id!);

    /// <summary>
    /// The decisions of a module that makes several: between one and eight, each with its own name, its own rules (at least
    /// one and at most 32), and every rule naming one of them. A setpoint, a state item or an alarm is changed by the rules of
    /// one decision only, so two decisions of the same run can never ask for different values of the same thing.
    /// A module without decisions has rules that name none.
    /// </summary>
    private static void ValidateDecisions(RulesDefinition definition, List<RulesIssue> issues)
    {
        if (definition.Decisions is not { } decisions)
        {
            for (var i = 0; i < definition.Rules.Count; i++)
                if (definition.Rules[i].Decision is not null)
                    issues.Add(new("RULES_DECISION_UNKNOWN", $"rules[{i}].decision", "This module makes one decision, so its rules name none."));
            return;
        }

        if (decisions.Count is < 1 or > RulesDefinition.MaximumDecisions)
            issues.Add(new("RULES_DECISIONS_COUNT", "decisions", "A module makes between one and eight decisions."));
        var ids = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < decisions.Count; i++)
        {
            var decision = decisions[i];
            var path = $"decisions[{i}]";
            if (!IsIdentifier(decision.Id) || !ids.Add(decision.Id))
            {
                issues.Add(new("RULES_DECISION_ID_INVALID", path + ".id", "A decision needs a unique name of letters, digits and underscores."));
                continue;
            }
            if (decision.Title is { Length: > RulesSyntax.MaximumTitleLength })
                issues.Add(new("RULES_TITLE_TOO_LONG", path + ".title", "The title is too long."));
            var count = definition.RulesOf(decision.Id).Count();
            if (count == 0)
                issues.Add(new("RULES_DECISION_EMPTY", path, $"Decision '{decision.Id}' needs at least one rule."));
            else if (count > RulesDefinition.MaximumItems)
                issues.Add(new("RULES_TOO_MANY_ITEMS", path, $"Decision '{decision.Id}' may have at most 32 rules."));
        }

        var owners = new Dictionary<(string Kind, string Name), string>();
        for (var i = 0; i < definition.Rules.Count; i++)
        {
            var rule = definition.Rules[i];
            var path = $"rules[{i}]";
            if (rule.Decision is not { } owner || !ids.Contains(owner))
            {
                issues.Add(new("RULES_DECISION_UNKNOWN", path + ".decision", "Every rule names one of the module's decisions."));
                continue;
            }

            var changes = new List<(string Kind, string Name)>();
            changes.AddRange(rule.Recommendations.Select(item => ("setpoint", item.Setpoint.Trim())));
            changes.AddRange((rule.Set?.Keys ?? []).Select(name => ("state item", name)));
            if (rule.Alarm is { } alarm) changes.Add(("alarm", alarm.Id));
            foreach (var change in changes)
            {
                if (!owners.TryAdd(change, owner) && owners[change] != owner)
                    issues.Add(new("RULES_DECISION_OWNERSHIP", path,
                        $"The {change.Kind} '{change.Name}' is already changed by decision '{owners[change]}'. Each setpoint, state item and alarm belongs to one decision."));
            }
        }
    }

    /// <summary>
    /// The notes of a definition: each is plain text of up to <see cref="RulesSyntax.MaximumNoteLength"/> characters that
    /// is not blank, and an input's note names one of the module's inputs. A run never reads a note, so nothing else is checked.
    /// </summary>
    private static void ValidateNotes(RulesDefinition definition, IReadOnlyCollection<RulesInput> inputs, List<RulesIssue> issues)
    {
        void Check(string? note, string path)
        {
            if (note is not null && (string.IsNullOrWhiteSpace(note) || note.Length > RulesSyntax.MaximumNoteLength))
                issues.Add(new("RULES_NOTE_INVALID", path, $"A note has between 1 and {RulesSyntax.MaximumNoteLength} characters."));
        }

        void CheckAll<T>(IReadOnlyList<T>? items, string list, Func<T, string?> note)
        {
            for (var i = 0; i < (items?.Count ?? 0); i++)
                Check(note(items![i]), $"{list}[{i}].note");
        }

        CheckAll(definition.Parameters, "parameters", item => item.Note);
        CheckAll(definition.Calculations, "calculations", item => item.Note);
        CheckAll(definition.Rules, "rules", item => item.Note);
        CheckAll(definition.Audits, "audits", item => item.Note);
        CheckAll(definition.State, "state", item => item.Note);
        CheckAll(definition.Decisions, "decisions", item => item.Note);
        CheckAll(definition.Tables, "tables", item => item.Note);
        if (definition.InputNotes is not { } notes) return;
        var names = inputs.Select(input => input.Name).ToHashSet(StringComparer.Ordinal);
        foreach (var (name, note) in notes)
        {
            if (names.Contains(name))
                Check(note, "inputNotes." + name);
            else
                issues.Add(new("RULES_NOTE_INPUT_UNKNOWN", "inputNotes." + name, $"The note is for '{name}', which is not an input of the module."));
        }
    }

    private static void ValidateState(RulesDefinition definition, Dictionary<string, RuleValueKind> stateKinds, List<RulesIssue> issues)
    {
        for (var i = 0; i < (definition.State?.Count ?? 0); i++)
        {
            var item = definition.State![i];
            var path = $"state[{i}]";
            if (!IsIdentifier(item.Name) || stateKinds.ContainsKey(item.Name) ||
                RuleEvaluator.FunctionNames.Contains(item.Name, StringComparer.OrdinalIgnoreCase))
            {
                issues.Add(new("RULES_STATE_NAME_INVALID", path + ".name", "A state name is letters, digits and underscores, starts with a letter, and is used once."));
                continue;
            }

            switch (item.Kind)
            {
                case RulesStateItem.NumberKind: stateKinds[item.Name] = RuleValueKind.Number; break;
                case RulesStateItem.BoolKind: stateKinds[item.Name] = RuleValueKind.Boolean; break;
                case RulesStateItem.TextKind: stateKinds[item.Name] = RuleValueKind.Text; break;
                default:
                    issues.Add(new("RULES_STATE_KIND_INVALID", path + ".kind", "A state item is a number, a bool or text."));
                    break;
            }
        }
    }

    private static void ValidateSet(IReadOnlyDictionary<string, string>? set, RuleScope scope, string path, List<RulesIssue> issues)
    {
        if (set is not { Count: > 0 }) return;
        if (set.Count > RulesDefinition.MaximumItems)
            issues.Add(new("RULES_TOO_MANY_ITEMS", path, "A rule may set at most 32 state items."));
        foreach (var (name, expression) in set)
        {
            var itemPath = path + "." + name;
            if (!scope.State.TryGetValue(name, out var stateKind))
            {
                issues.Add(new("RULES_STATE_UNKNOWN", itemPath, $"'{name}' is not a state item of this module."));
                continue;
            }

            var kind = Check(expression, scope, itemPath, issues);
            if (kind is { } found && found != stateKind)
                issues.Add(new("RULES_STATE_SET_TYPE", itemPath, $"'{name}' keeps {stateKind.ToString().ToLowerInvariant()} values, but this expression produces {found.ToString().ToLowerInvariant()}.", 0, expression.Length));
        }
    }

    private static void ValidateAlarm(RulesAlarm alarm, string path, List<RulesIssue> issues)
    {
        if (!IsAlarmId(alarm.Id))
            issues.Add(new("RULES_ALARM_ID_INVALID", path + ".id", "An alarm id is letters, digits, underscores and hyphens, up to 64 characters."));
        if (alarm.Action is not (RulesAlarm.SetAction or RulesAlarm.ClearAction))
            issues.Add(new("RULES_ALARM_ACTION_INVALID", path + ".action", "An alarm action is \"set\" or \"clear\"."));
    }

    private static void ValidateAlarmList(IReadOnlyList<string>? ids, string path, List<RulesIssue> issues)
    {
        if (ids is null) return;
        for (var i = 0; i < ids.Count; i++)
        {
            if (!IsAlarmId(ids[i]) || ids.Take(i).Contains(ids[i], StringComparer.Ordinal))
                issues.Add(new("RULES_ALARM_ID_INVALID", $"{path}[{i}]", "An alarm id is letters, digits, underscores and hyphens, up to 64 characters, and is listed once."));
        }
    }

    private static readonly string[] AuditTemplateNames = ["Audit", "Elements", "Failed", "Expected"];
    private static readonly string[] FormulaAuditTemplateNames = ["Audit", "Check"];

    // Checks run before the calculations, so the scope here knows the inputs, the settings and the run state, and a
    // calculation is not declared yet: a formula that reads one is refused as reading an unknown name.
    private static void ValidateAudits(RulesDefinition definition, IReadOnlyCollection<RulesInput> inputs,
        Dictionary<string, RuleValueKind> settingKinds, RuleScope scope, List<RulesIssue> issues)
    {
        if (definition.AuditMode is not (null or RulesDefinition.FirstFailMode or RulesDefinition.ReportAllMode))
            issues.Add(new("RULES_AUDIT_MODE_INVALID", "auditMode", "The audit mode is \"first\" (stop at the first failed audit) or \"all\" (report every failed audit)."));
        if (definition.Audits is not { Count: > 0 } audits) return;
        var byName = new Dictionary<string, RulesInput>(StringComparer.Ordinal);
        foreach (var input in inputs) byName.TryAdd(input.Name, input);
        var valueNames = byName.Values.Where(input => input.Required).Select(input => input.Name).Concat(settingKinds.Keys).ToArray();
        var listedTemplateNames = valueNames.Concat(AuditTemplateNames).ToHashSet(StringComparer.Ordinal);
        var formulaTemplateNames = valueNames.Concat(FormulaAuditTemplateNames).ToHashSet(StringComparer.Ordinal);
        var calculations = definition.Calculations.Select(item => item.Id).ToHashSet(StringComparer.Ordinal);
        var ids = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < audits.Count; i++)
        {
            var audit = audits[i];
            var path = $"audits[{i}]";
            if (!IsIdentifier(audit.Id) || !ids.Add(audit.Id))
                issues.Add(new("RULES_AUDIT_ID_INVALID", path + ".id", "An audit needs a unique name of letters, digits and underscores."));
            if (audit.IsFormula)
                ValidateFormulaAudit(audit, path, scope, calculations, issues);
            else
                ValidateListedAudit(audit, path, byName, issues);

            var failure = audit.OnFail;
            var failPath = path + ".onFail";
            if (!IsOutcomeCode(failure.OutcomeCode))
                issues.Add(new("RULES_OUTCOME_INVALID", failPath + ".outcomeCode", "The outcome code is upper case letters, digits and underscores."));
            if (failure.ReasonCode is not null && (!IsOutcomeCode(failure.ReasonCode) || failure.ReasonCode == AuditElementMissing))
                issues.Add(new("RULES_REASON_CODE_INVALID", failPath + ".reasonCode", "The reason code is upper case letters, digits and underscores, and " + AuditElementMissing + " is kept for an input with no value."));
            if (failure.Reason is { } reason)
            {
                if (reason.Length is 0 or > MaximumReasonLength)
                    issues.Add(new("RULES_REASON_REQUIRED", failPath + ".reason", "An audit reason is up to 500 characters."));
                else
                    ValidateTemplate(reason, audit.IsFormula ? formulaTemplateNames : listedTemplateNames, scope, failPath + ".reason", issues);
            }

            if (failure.Alarm is { } alarm) ValidateAlarm(alarm, failPath + ".alarm", issues);
        }
    }

    // A check that lists inputs: 1 to 32 different inputs of one kind, all of which must equal the expected value.
    private static void ValidateListedAudit(RulesAudit audit, string path, Dictionary<string, RulesInput> byName, List<RulesIssue> issues)
    {
        if (audit.Mode is not (null or RulesAudit.AllMode))
            issues.Add(new("RULES_AUDIT_MODE_INVALID", path + ".mode", "The audit mode is \"all\": every element must equal the expected value."));
        var elements = audit.Elements ?? [];
        var resolved = new List<RulesInput>();
        if (elements.Count is < 1 or > RulesDefinition.MaximumItems ||
            elements.Distinct(StringComparer.Ordinal).Count() != elements.Count)
            issues.Add(new("RULES_AUDIT_ELEMENTS_INVALID", path + ".elements", "An audit lists 1 to 32 different inputs, or is written as one formula."));
        for (var j = 0; j < elements.Count; j++)
        {
            if (byName.TryGetValue(elements[j], out var element)) resolved.Add(element);
            else
                issues.Add(new("RULES_AUDIT_ELEMENT_UNKNOWN", $"{path}.elements[{j}]", $"'{elements[j]}' is not an input of this module."));
        }

        if (audit.Expected is not { } expected)
            issues.Add(new("RULES_AUDIT_EXPECTED_INVALID", path + ".expected", "An audit that lists inputs needs the value they must equal."));
        else if (resolved.Select(element => element.Kind).Distinct().Count() > 1)
            issues.Add(new("RULES_AUDIT_ELEMENTS_MIXED", path + ".elements", "An audit compares inputs of one kind: all numbers or all enums."));
        else if (resolved.Count > 0 && !ExpectedFits(resolved, expected))
            issues.Add(new("RULES_AUDIT_EXPECTED_INVALID", path + ".expected",
                resolved[0].Kind == RulesInput.EnumKind
                    ? "The expected value must be one of the values of every enum input the audit lists."
                    : "The expected value must be a number."));
    }

    // A check written as one formula: true or false, over the inputs, settings and previous run state, with nothing listed.
    private static void ValidateFormulaAudit(RulesAudit audit, string path, RuleScope scope, HashSet<string> calculations,
        List<RulesIssue> issues)
    {
        if (audit.Elements is not null || audit.Expected is not null || audit.Mode is not null)
            issues.Add(new("RULES_AUDIT_FORM_INVALID", path, "An audit either lists inputs and the value they must equal, or is one formula, not both."));
        var check = audit.Check!;
        if (string.IsNullOrWhiteSpace(check))
        {
            issues.Add(new("RULE_EXPRESSION_SYNTAX", path + ".check", "Write the formula that must be true, such as Fill <= 100."));
            return;
        }

        var before = issues.Count;
        var kind = Check(check, scope, path + ".check", issues);
        for (var at = before; at < issues.Count; at++)
        {
            var issue = issues[at];
            if (issue is { Code: "RULE_EXPRESSION_UNKNOWN_NAME", Start: >= 0 and var start, End: var end } &&
                end > start && end <= check.Length && calculations.Contains(check[start..end]))
                issues[at] = issue with
                {
                    Message = $"Checks run before the calculations, so '{check[start..end]}' has no value yet. Read inputs, settings and previous values."
                };
        }

        if (kind is { } found && found != RuleValueKind.Boolean)
            issues.Add(new("RULE_EXPRESSION_TYPE", path + ".check", "A check must be true or false, such as Fill <= 100.", 0, check.Length));
    }

    private static bool ExpectedFits(List<RulesInput> elements, string expected) =>
        elements[0].Kind == RulesInput.EnumKind
            ? elements.All(element => (element.Values ?? []).Contains(expected, StringComparer.Ordinal))
            : decimal.TryParse(expected, NumberStyles.Number, CultureInfo.InvariantCulture, out _);

    /// <summary>
    /// Checks what the inputs ask of the settings: a History window named by a setting must be a number setting in minutes
    /// or hours (min or h; no unit is minutes) whose whole range, default included, gives whole minutes within the allowed
    /// window, and a window or unit the input states beside it must be the ones the setting gives; a filter must be a true
    /// or false expression over its sample value.
    /// </summary>
    public static IReadOnlyList<RulesIssue> ValidateRequirements(RulesDefinition definition,
        IReadOnlyCollection<LogicDataRequirement> requirements)
    {
        ArgumentNullException.ThrowIfNull(definition);
        ArgumentNullException.ThrowIfNull(requirements);
        var issues = new List<RulesIssue>();
        var index = 0;
        foreach (var requirement in requirements)
        {
            var path = $"inputs[{index++}]";
            if (requirement.WindowMinutesFrom is { } from)
                ValidateWindowSetting(definition, requirement, from, path + ".windowMinutesFrom", issues);

            if (requirement.Where is { } where)
            {
                var kind = Check(where, new RuleScope(HistoryAggregation.FilterKinds), path + ".where", issues);
                if (kind is { } found && found != RuleValueKind.Boolean)
                    issues.Add(new("RULE_EXPRESSION_TYPE", path + ".where", "A filter must be true or false.", 0, where.Length));
            }
        }
        return issues;
    }

    private static void ValidateWindowSetting(RulesDefinition definition, LogicDataRequirement requirement, string from,
        string path, List<RulesIssue> issues)
    {
        var parameter = definition.Parameters.FirstOrDefault(p => p.Id == from);
        if (parameter is null || parameter.EffectiveKind != RulesParameter.NumberKind || parameter.Default is not { } initial)
        {
            issues.Add(new("RULES_WINDOW_SETTING_INVALID", path, $"'{from}' is not a number setting with a default in this module."));
            return;
        }

        if (HistoryAggregation.WindowSettingUnit(parameter.Unit) is not { } unit)
        {
            issues.Add(new("RULES_WINDOW_SETTING_UNIT", path,
                $"'{from}' sets a history window, so its unit must be {string.Join(" or ", HistoryAggregation.WindowSettingUnits.Keys)}, not {parameter.Unit}."));
            return;
        }

        if (parameter.Minimum is not { } low || parameter.Maximum is not { } high || initial < low || initial > high ||
            !HistoryAggregation.TryWindowMinutes(low, unit, out _) || !HistoryAggregation.TryWindowMinutes(high, unit, out _) ||
            !HistoryAggregation.TryWindowMinutes(initial, unit, out var minutes))
        {
            issues.Add(new("RULES_WINDOW_SETTING_RANGE", path,
                $"'{from}' needs a minimum and maximum that give a window of {HistoryAggregation.MinimumWindowMinutes} minutes to " +
                $"{HistoryAggregation.MaximumWindowMinutes / 60} hours, and a default between them, each a whole number of minutes."));
            return;
        }

        if (requirement.WindowSettingUnit is { } stated && stated != unit || requirement.WindowMinutes is { } window && window != minutes)
            issues.Add(new("RULES_WINDOW_SETTING_MISMATCH", path,
                $"This input states its window apart from '{from}', which gives {initial.ToString(CultureInfo.InvariantCulture)} {unit} by default. Leave the window and its unit out, and the setting chooses them."));
    }

    /// <summary>
    /// The input as an executable manifest states it: a History window named by a setting carries the setting's unit and,
    /// as its window when the setting has no value, the setting's default in minutes. Every other input, and one whose
    /// setting <see cref="ValidateRequirements"/> would refuse, is returned unchanged.
    /// </summary>
    public static LogicDataRequirement WithWindowSetting(RulesDefinition definition, LogicDataRequirement requirement)
    {
        ArgumentNullException.ThrowIfNull(definition);
        ArgumentNullException.ThrowIfNull(requirement);
        return requirement.WindowMinutesFrom is { } from &&
               definition.Parameters.FirstOrDefault(p => p.Id == from) is { EffectiveKind: RulesParameter.NumberKind, Default: { } initial } parameter &&
               HistoryAggregation.WindowSettingUnit(parameter.Unit) is { } unit &&
               HistoryAggregation.TryWindowMinutes(initial, unit, out var minutes)
            ? requirement with { WindowMinutes = minutes, WindowSettingUnit = unit }
            : requirement;
    }

    private static void ValidateEnumSetting(RulesParameter p, string path, List<RulesIssue> issues)
    {
        if (p.Values is not { Count: > 0 and <= RulesSyntax.MaximumEnumValues } values ||
            values.Any(value => string.IsNullOrWhiteSpace(value) || value.Length > RulesSyntax.MaximumEnumValueLength) ||
            values.Distinct(StringComparer.Ordinal).Count() != values.Count)
        {
            issues.Add(new("RULES_ENUM_VALUES_INVALID", path + ".values", "An enum setting lists 1 to 32 different values of up to 64 characters."));
            return;
        }

        if (p.DefaultValue is { } text && !values.Contains(text, StringComparer.Ordinal))
            issues.Add(new("RULES_DEFAULT_OUT_OF_RANGE", path + ".defaultValue", "The default is not one of the values."));
    }

    private static void ValidateConstraints(RulesDefinition definition, Dictionary<string, RuleValueKind> settingKinds,
        Dictionary<string, IReadOnlyList<string>> enums, HashSet<string> optionalSettings, List<RulesIssue> issues)
    {
        if (definition.Constraints is not { Count: > 0 } constraints) return;
        var scope = new RuleScope(settingKinds, optionalSettings, enums);
        IReadOnlyDictionary<string, RuleValue>? defaults;
        try
        {
            defaults = RulesRuntime.SettingValues(RulesProgramBinder.Settings(definition), new Dictionary<string, RuleValue>());
        }
        catch (RuleExpressionException)
        {
            defaults = null;
        }

        for (var i = 0; i < constraints.Count; i++)
        {
            var path = $"constraints[{i}]";
            var kind = Check(constraints[i], scope, path, issues);
            if (kind is not { } found) continue;
            if (found != RuleValueKind.Boolean)
            {
                issues.Add(new("RULE_EXPRESSION_TYPE", path, "A constraint must be true or false.", 0, constraints[i].Length));
                continue;
            }

            if (defaults is null) continue;
            try
            {
                if (!RuleEvaluator.Evaluate(RuleExpressionParser.Parse(constraints[i]), defaults).Boolean)
                    issues.Add(new("RULES_CONSTRAINT_VIOLATED", path, "The default settings do not satisfy this constraint."));
            }
            catch (RuleExpressionException ex)
            {
                issues.Add(new(ex.Code, path, ex.Message));
            }
        }
    }

    private static void ValidateTemplate(string reason, Dictionary<string, RuleValueKind> kinds, RuleScope scope, string path,
        List<RulesIssue> issues) =>
        ValidateTemplate(reason, kinds.ContainsKey, scope, path, issues);

    private static void ValidateTemplate(string reason, ISet<string> names, RuleScope scope, string path, List<RulesIssue> issues) =>
        ValidateTemplate(reason, names.Contains, scope, path, issues);

    // {Name} writes a value the reason's step can read, and {previous(Name)} the value a state item had after the last
    // completed run. A state item written as {Name} is pointed at previous, since that is what the author means.
    private static void ValidateTemplate(string reason, Func<string, bool> isKnown, RuleScope scope, string path, List<RulesIssue> issues)
    {
        try
        {
            foreach (var placeholder in RuleTemplate.Placeholders(reason))
            {
                var name = placeholder.Name;
                if (placeholder.Previous)
                {
                    if (!scope.State.ContainsKey(name))
                        issues.Add(new("RULES_REASON_UNKNOWN_NAME", path, $"'{{previous({name})}}' names '{name}', which is not a state item of this module."));
                }
                else if (!isKnown(name))
                    issues.Add(new("RULES_REASON_UNKNOWN_NAME", path, scope.State.ContainsKey(name)
                        ? $"'{name}' is a state item, so a reason writes the value the last run left as {{previous({name})}}."
                        : $"'{{{name}}}' is not an input, setting or calculation of this module."));
            }
        }
        catch (RuleExpressionException ex)
        {
            issues.Add(new(ex.Code, path, ex.Message));
        }
    }

    private static void ValidateGroup(RulesActionGroup group, RuleScope scope, string path, List<RulesIssue> issues)
    {
        if (group.Members is not { Count: >= RulesActionGroup.MinimumMembers and <= RulesActionGroup.MaximumMembers } members)
        {
            issues.Add(new("RULES_GROUP_SIZE", path + ".members",
                $"A group changes {RulesActionGroup.MinimumMembers} to {RulesActionGroup.MaximumMembers} setpoints together."));
            members = group.Members ?? [];
        }

        var names = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < members.Count; i++)
        {
            var member = members[i];
            var memberPath = $"{path}.members[{i}]";
            ValidateRecommendation(member, scope, memberPath, issues);
            var setpoint = member.Setpoint?.Trim() ?? string.Empty;
            if (setpoint.Length > 0)
            {
                if (!IsIdentifier(setpoint))
                    issues.Add(new("RULES_GROUP_SETPOINT_INVALID", memberPath + ".setpoint",
                        "A grouped setpoint is letters, digits and underscores, and starts with a letter, so an invariant can name it."));
                else if (!names.Add(setpoint))
                    issues.Add(new("RULES_GROUP_SETPOINT_DUPLICATE", memberPath + ".setpoint", "A setpoint can be in a group once."));
                else if (scope.Kinds.ContainsKey(setpoint) || RuleEvaluator.FunctionNames.Contains(setpoint, StringComparer.OrdinalIgnoreCase))
                    issues.Add(new("RULES_GROUP_SETPOINT_INVALID", memberPath + ".setpoint",
                        $"'{setpoint}' is also the name of an input, setting or calculation. Give the input another name so an invariant can tell them apart."));
            }

            if (string.IsNullOrWhiteSpace(member.CurrentValue) &&
                !issues.Any(issue => issue.Path == memberPath + ".currentValue" && issue.Code == "RULES_CURRENT_VALUE_REQUIRED"))
                issues.Add(new("RULES_CURRENT_VALUE_REQUIRED", memberPath + ".currentValue",
                    "A grouped setpoint needs the current value, which its rollback restores."));
        }

        if (members.Count(member => !string.IsNullOrWhiteSpace(member.Command)) is > 0 and var commands && commands != members.Count)
            issues.Add(new("RULES_GROUP_COMMAND_MIXED", path + ".members", "Every setpoint of a group sends a command, or none does."));

        var invariants = group.Invariants ?? [];
        if (invariants.Count > RulesDefinition.MaximumItems)
            issues.Add(new("RULES_TOO_MANY_ITEMS", path + ".invariants", "A group may have at most 32 invariants."));
        var proposed = new Dictionary<string, RuleValueKind>(scope.Kinds, StringComparer.Ordinal);
        foreach (var name in names) proposed.TryAdd(name, RuleValueKind.Number);
        var invariantScope = new RuleScope(proposed, scope.Optional, scope.Enums, scope.State, scope.Tables);
        var ids = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < invariants.Count; i++)
        {
            var invariant = invariants[i];
            var invariantPath = $"{path}.invariants[{i}]";
            if (!IsIdentifier(invariant.Id) || !ids.Add(invariant.Id))
                issues.Add(new("RULES_ID_INVALID", invariantPath, "An invariant needs a unique name of letters, digits and underscores."));
            var kind = Check(invariant.Expression, invariantScope, invariantPath + ".expression", issues);
            if (kind is { } found && found != RuleValueKind.Boolean)
                issues.Add(new("RULE_EXPRESSION_TYPE", invariantPath + ".expression", "A condition must be true or false.", 0, invariant.Expression.Length));
            if (string.IsNullOrWhiteSpace(invariant.Reason) || invariant.Reason.Length > MaximumReasonLength)
                issues.Add(new("RULES_REASON_REQUIRED", invariantPath + ".reason", "Every invariant needs a reason of up to 500 characters."));
            else
                ValidateTemplate(invariant.Reason, proposed, invariantScope, invariantPath + ".reason", issues);
            if (invariant.ReasonCode is not null && !IsOutcomeCode(invariant.ReasonCode))
                issues.Add(new("RULES_REASON_CODE_INVALID", invariantPath + ".reasonCode", "The reason code is upper case letters, digits and underscores."));
            if (!IsOutcomeCode(invariant.OutcomeCode))
                issues.Add(new("RULES_OUTCOME_INVALID", invariantPath + ".outcomeCode", "The outcome code is upper case letters, digits and underscores."));
        }
    }

    private static void ValidateRecommendation(RulesRecommendation recommend, RuleScope scope,
        string path, List<RulesIssue> issues)
    {
        var kinds = scope.Kinds;
        if (string.IsNullOrWhiteSpace(recommend.Setpoint) || recommend.Setpoint.Length > RulesSyntax.MaximumSetpointLength)
            issues.Add(new("RULES_SETPOINT_REQUIRED", path + ".setpoint", "Name the setpoint to change."));
        if (!string.IsNullOrWhiteSpace(recommend.Command))
        {
            if (!IsIdentifier(recommend.Command.Trim()) || recommend.Command.Trim().Length > RulesSyntax.MaximumIdentifierLength)
                issues.Add(new("RULES_COMMAND_INVALID", path + ".command", "A command is letters, digits and underscores, up to 64 characters."));
        }

        var kind = Check(recommend.ValueExpression, scope, path + ".valueExpression", issues);
        if (kind is { } found && found != RuleValueKind.Number)
            issues.Add(new("RULE_EXPRESSION_TYPE", path + ".valueExpression", "The suggested value must be a number.", 0, recommend.ValueExpression.Length));
        foreach (var (name, field) in new[] { (recommend.MinimumFrom, "minimumFrom"), (recommend.MaximumFrom, "maximumFrom"), (recommend.MaximumChangeFrom, "maximumChangeFrom") })
        {
            if (!string.IsNullOrWhiteSpace(name) && (!kinds.TryGetValue(name, out var limitKind) || limitKind != RuleValueKind.Number))
                issues.Add(new("RULE_EXPRESSION_UNKNOWN_NAME", path + "." + field, "A limit must name a number in this module, such as a setting."));
        }

        if (recommend.Minimum is { } min && recommend.Maximum is { } max && min > max && string.IsNullOrWhiteSpace(recommend.MinimumFrom) && string.IsNullOrWhiteSpace(recommend.MaximumFrom))
            issues.Add(new("RULES_LIMIT_INVALID", path, "The minimum limit is above the maximum limit."));
        if (recommend.Deadband is <= 0)
            issues.Add(new("RULES_LIMIT_INVALID", path + ".deadband", "The deadband must be above zero."));
        if (recommend.Increment is <= 0)
            issues.Add(new("RULES_LIMIT_INVALID", path + ".increment", "The increment must be above zero."));
        if (recommend.Deadband is not null && string.IsNullOrWhiteSpace(recommend.CurrentValue))
            issues.Add(new("RULES_CURRENT_VALUE_REQUIRED", path + ".currentValue", "A deadband needs the current value to measure from."));
        if (recommend.MaximumChange is { } change && change <= 0 && string.IsNullOrWhiteSpace(recommend.MaximumChangeFrom))
            issues.Add(new("RULES_LIMIT_INVALID", path + ".maximumChange", "The largest change must be above zero."));
        if ((recommend.MaximumChange is not null || !string.IsNullOrWhiteSpace(recommend.MaximumChangeFrom)) && string.IsNullOrWhiteSpace(recommend.CurrentValue))
            issues.Add(new("RULES_CURRENT_VALUE_REQUIRED", path + ".currentValue",
                "A largest change needs the current value to measure from."));
        if (!string.IsNullOrWhiteSpace(recommend.CurrentValue) &&
            (!kinds.TryGetValue(recommend.CurrentValue, out var currentKind) || currentKind != RuleValueKind.Number))
            issues.Add(new("RULE_EXPRESSION_UNKNOWN_NAME", path + ".currentValue", "The current value is not a number in this module."));
    }

    /// <summary>Runs the rules in order against the inputs and any setting values chosen; a setting not chosen keeps its default.</summary>
    public static RulesRunResult Run(RulesDefinition definition, IReadOnlyDictionary<string, decimal> inputs,
        IReadOnlyDictionary<string, decimal> settings) =>
        Run(definition, inputs.ToDictionary(item => item.Key, item => RuleValue.OfNumber(item.Value), StringComparer.Ordinal),
            settings.ToDictionary(item => item.Key, item => RuleValue.OfNumber(item.Value), StringComparer.Ordinal));

    /// <summary>
    /// Runs the rules with typed values. An optional input that has no value is left out of the inputs; a bool setting
    /// may be chosen as a boolean or as 0 or 1, and an enum setting as one of its values. The definition runs on the module
    /// SDK's rules runtime with every formula worked out by the interpreter, as a module written from it runs with code.
    /// </summary>
    public static RulesRunResult Run(RulesDefinition definition, IReadOnlyDictionary<string, RuleValue> inputs,
        IReadOnlyDictionary<string, RuleValue> settings, RulesRunContext? context = null) =>
        RulesRuntime.Run(RulesProgramBinder.Bind(definition), inputs, settings, context);

    private static RuleValueKind? Check(string expression, RuleScope scope, string path,
        List<RulesIssue> issues)
    {
        try
        {
            return RuleEvaluator.Check(RuleExpressionParser.Parse(expression), scope);
        }
        catch (RuleExpressionException ex)
        {
            issues.Add(ex.Position < 0
                ? new(ex.Code, path, ex.Message)
                : new(ex.Code, path, ex.Message, ex.Position, RuleExpressionParser.TokenEnd(expression, ex.Position)));
            return null;
        }
    }

    private static bool Declare(Dictionary<string, RuleValueKind> kinds, string id, string path, List<RulesIssue> issues,
        RuleValueKind kind = RuleValueKind.Number)
    {
        if (!IsIdentifier(id) || kinds.ContainsKey(id) ||
            RuleEvaluator.FunctionNames.Contains(id, StringComparer.OrdinalIgnoreCase) ||
            RulesSyntax.IsKeyword(id))
        {
            issues.Add(new("RULES_ID_INVALID", path,
                "A name is letters, digits and underscores, starts with a letter, and is used once."));
            return false;
        }

        kinds[id] = kind;
        return true;
    }

    private static bool IsIdentifier(string? value) => RulesSyntax.IsIdentifier(value);

    private static bool IsAlarmId(string? value) => RulesSyntax.IsAlarmId(value);

    private static bool IsOutcomeCode(string? value) => RulesSyntax.IsOutcomeCode(value);
}
