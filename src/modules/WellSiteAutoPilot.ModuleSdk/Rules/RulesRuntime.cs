using System.Globalization;

namespace WellSiteAutoPilot.ModuleSdk.Rules;

/// <summary>
/// Runs a rules module: settings held to their limits, constraints, the previous state, audits, calculations, then the rules
/// in order per decision with their limits, groups, alarms and state. The rules engine and modules written from rules both
/// run here, so they reach the same result. Pure: no I/O, no clock, no randomness.
/// </summary>
public static class RulesRuntime
{
    public const int MaximumReasonLength = 500;
    public const int MaximumStateValueLength = 256;
    public const string AuditElementMissing = "AUDIT_ELEMENT_MISSING";
    public const string HistoryWindowEmpty = "HISTORY_WINDOW_EMPTY";
    public const string OncePerPrefix = "oncePer:";
    public const string NoMatchOutcome = "NO_RULE_MATCHED";
    /// <summary>The outcome of a run that reached its decisions; each decision reports its own outcome beside it.</summary>
    public const string DecisionsOutcome = "DECISIONS_EVALUATED";
    public const string SettingOutOfRange = "RULES_SETTING_OUT_OF_RANGE";
    public const string ConstraintViolated = "RULES_CONSTRAINT_VIOLATED";

    /// <summary>
    /// Runs the program with typed values. An optional input that has no value is left out of the inputs; a setting not chosen
    /// keeps its default; a bool setting may be chosen as a boolean or as 0 or 1, and an enum setting as one of its values.
    /// </summary>
    public static RulesRunResult Run(RulesProgram program, IReadOnlyDictionary<string, RuleValue> inputs,
        IReadOnlyDictionary<string, RuleValue> settings, RulesRunContext? context = null)
    {
        ArgumentNullException.ThrowIfNull(program);
        ArgumentNullException.ThrowIfNull(inputs);
        ArgumentNullException.ThrowIfNull(settings);
        var trace = new List<RulesTraceStep>();
        var calculated = new Dictionary<string, decimal>(StringComparer.Ordinal);
        var conditions = new Dictionary<string, bool>(StringComparer.Ordinal);

        var values = new Dictionary<string, RuleValue>(StringComparer.Ordinal);
        var scope = new RuleValues(values, program.TablesById());
        foreach (var input in inputs)
        {
            values[input.Key] = input.Value;
            trace.Add(new("input", input.Key, input.Value.ToString()));
        }

        var settingValues = SettingValues(program.Settings, settings, trace);
        foreach (var setting in settingValues) values[setting.Key] = setting.Value;

        var settingScope = new RuleValues(settingValues);
        foreach (var constraint in program.Constraints ?? [])
            if (!constraint.Evaluate(settingScope).Boolean)
                throw new RuleExpressionException(ConstraintViolated, $"The settings do not satisfy '{constraint.Text}'.");

        var previous = context?.PreviousState ?? new Dictionary<string, string>();
        foreach (var item in program.State ?? [])
        {
            if (!previous.TryGetValue(item.Name, out var stored)) continue;
            var value = ParseState(item, stored);
            values[RuleValues.PreviousKey(item.Name)] = value;
            trace.Add(new("state", item.Name, "previous " + value));
        }

        if (context?.EmptyHistoryInputs is { Count: > 0 } empty)
        {
            foreach (var name in empty) trace.Add(new("history", name, "no samples in the window"));
            var names = string.Join(", ", empty);
            return new(HistoryWindowEmpty, null, null, null, calculated, trace,
                $"The history window of {names} had no samples, so no rule was evaluated and nothing is proposed.", null, null,
                Intents(program, []), Carry(program, previous, new Dictionary<string, string>()));
        }

        var audits = RunAudits(program, scope, trace, out var auditFailure);
        if (auditFailure is { } failed)
            return new(failed.OutcomeCode, failed.Id, null, null, calculated, trace, failed.Reason, failed.ReasonCode, audits,
                Intents(program, failed.Alarms), Carry(program, previous, new Dictionary<string, string>()));

        foreach (var calculation in program.Calculations)
        {
            var result = calculation.Formula.Evaluate(scope);
            values[calculation.Id] = result;
            if (calculation.IsCondition) conditions[calculation.Id] = result.Boolean;
            else calculated[calculation.Id] = result.Number;
            trace.Add(new("calculation", calculation.Id, result.ToString()));
        }

        if (program.Decisions is { } decisions)
        {
            // Each decision reaches its own outcome over the same values; what they change is merged, and the
            // validation guarantees no two decisions change the same setpoint, state item or alarm.
            var results = new List<RulesDecisionResult>(decisions.Count);
            var alarms = new List<RulesAlarmIntent>();
            var updates = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var item in decisions)
            {
                trace.Add(new("decision", item.Id, "evaluating"));
                var decided = Decide(program.RulesOf(item.Id), scope, context, previous, trace);
                results.Add(new(item.Id, decided.OutcomeCode, decided.Rule?.Id, decided.Rule?.Title ?? (decided.Rule is null ? null : item.Title),
                    decided.Proposal, decided.Reason, decided.ReasonCode, decided.Group));
                trace.Add(new("decision", item.Id, decided.OutcomeCode));
                alarms.AddRange(decided.Alarms);
                foreach (var update in decided.Updates) updates[update.Key] = update.Value;
            }

            return new(DecisionsOutcome, null, null, null, calculated, trace, null, null, audits,
                Intents(program, alarms), Carry(program, previous, updates), null, results, conditions);
        }

        var single = Decide(program.Rules, scope, context, previous, trace);
        return new(single.OutcomeCode, single.Rule?.Id, single.Rule?.Title, single.Proposal, calculated, trace, single.Reason,
            single.ReasonCode, audits, Intents(program, single.Alarms), Carry(program, previous, single.Updates), single.Group,
            Conditions: conditions);
    }

    /// <summary>
    /// The value of every setting for a run: the one chosen, or the default. A number outside its range, a bool chosen as
    /// anything but a boolean, 0 or 1, and an enum value not in its list fail with <see cref="SettingOutOfRange"/>.
    /// </summary>
    public static IReadOnlyDictionary<string, RuleValue> SettingValues(IReadOnlyList<RulesProgramSetting> settings,
        IReadOnlyDictionary<string, RuleValue> chosen)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(chosen);
        return SettingValues(settings, chosen, null);
    }

    /// <summary>What one ordered list of rules decided: the first rule that matched and was not already decided today, or none.</summary>
    private sealed record Decided(string OutcomeCode, RulesProgramRule? Rule, RulesProposal? Proposal, string? Reason, string? ReasonCode,
        IReadOnlyList<RulesAlarmIntent> Alarms, IReadOnlyDictionary<string, string> Updates, RulesGroupResult? Group);

    /// <summary>
    /// First match wins. A rule guarded once per day is skipped when it already decided today. A rule whose group is held
    /// decides the outcome but changes nothing: no state, no alarms, and no once-per mark.
    /// </summary>
    private static Decided Decide(IEnumerable<RulesProgramRule> rules, RuleValues values, RulesRunContext? context,
        IReadOnlyDictionary<string, string> previous, List<RulesTraceStep> trace)
    {
        foreach (var rule in rules)
        {
            var matched = rule.When.Evaluate(values).Boolean;
            trace.Add(new("rule", rule.Id, matched ? "matched" : "not matched"));
            if (!matched) continue;
            var updates = new Dictionary<string, string>(StringComparer.Ordinal);
            if (rule.OncePer is not null)
            {
                if (context is null)
                    throw new RuleExpressionException("RULES_STATE_CONTEXT_REQUIRED", $"Rule '{rule.Id}' runs once per day, so the run needs the time it is evaluated.");
                var today = context.EvaluationTimeUtc.UtcDateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                if (previous.TryGetValue(OncePerPrefix + rule.Id, out var last) && last == today)
                {
                    trace.Add(new("guard", rule.Id, "skipped, it already decided on " + today + " (UTC)"));
                    continue;
                }

                updates[OncePerPrefix + rule.Id] = today;
            }

            var reason = RuleTemplate.Render(rule.Reason, values.All, MaximumReasonLength);
            var proposal = rule.Recommend is { } recommend ? Propose(recommend, reason, rule.ReasonCode, values, trace) : null;
            var decision = rule.Group is { } actionGroup ? DecideGroup(rule, actionGroup, values, trace) : null;
            if (decision?.Failed is { } breach)
                return new(breach.OutcomeCode, rule, null, decision.HoldReason, breach.ReasonCode, [], new Dictionary<string, string>(), decision.Result);

            foreach (var update in rule.Set ?? [])
            {
                var stored = FormatState(update.Value.Evaluate(values));
                updates[update.Name] = stored;
                trace.Add(new("state", update.Name, "set " + stored));
            }

            var alarms = rule.Alarm is { } alarm ? new[] { new RulesAlarmIntent(alarm.Id, alarm.Action, "rule:" + rule.Id) } : [];
            return new(rule.OutcomeCode, rule, proposal, reason, rule.ReasonCode, alarms, updates, decision?.Result);
        }

        return new(NoMatchOutcome, null, null, null, null, [], new Dictionary<string, string>(), null);
    }

    private sealed record AuditFailureDetail(string Id, string OutcomeCode, string Reason, string? ReasonCode, IReadOnlyList<RulesAlarmIntent> Alarms);

    private static List<RulesAuditResult> RunAudits(RulesProgram program, RuleValues values,
        List<RulesTraceStep> trace, out AuditFailureDetail? failure)
    {
        failure = null;
        var results = new List<RulesAuditResult>();
        var failures = new List<(RulesProgramAudit Audit, RulesAuditResult Result)>();
        foreach (var audit in program.Audits ?? [])
        {
            var result = audit.IsFormula ? RunFormulaAudit(audit, values) : RunListedAudit(audit, values);
            results.Add(result);
            trace.Add(new("audit", audit.Id, result.Passed ? "passed"
                : (result.Missing.Count > 0 ? "no value for " + string.Join(", ", result.Missing) + (result.Mismatched.Count > 0 ? "; " : "") : "") +
                  (result.Mismatched.Count > 0 ? string.Join(", ", result.Mismatched) + " not " + audit.Expected : "") +
                  (audit.IsFormula && result.Missing.Count == 0 ? "not true: " + audit.Check!.Text : "")));
            if (result.Passed) continue;
            failures.Add((audit, result));
            if (!program.ReportAllAudits) break;
        }

        if (failures.Count == 0) return results;
        var reasons = failures.Select(item => AuditReason(item.Audit, item.Result, values)).ToList();
        var first = failures[0];
        var reason = string.Join(" ", reasons);
        failure = new(first.Audit.Id, first.Audit.OnFail.OutcomeCode,
            reason.Length <= MaximumReasonLength ? reason : reason[..MaximumReasonLength],
            first.Result.Missing.Count > 0 ? AuditElementMissing : first.Audit.OnFail.ReasonCode,
            failures.Where(item => item.Audit.OnFail.Alarm is not null)
                .Select(item => new RulesAlarmIntent(item.Audit.OnFail.Alarm!.Id, item.Audit.OnFail.Alarm.Action, "audit:" + item.Audit.Id)).ToList());
        return results;
    }

    private static RulesAuditResult RunListedAudit(RulesProgramAudit audit, RuleValues values)
    {
        var elements = audit.Elements ?? [];
        var expected = audit.Expected ?? string.Empty;
        var missing = elements.Where(name => !values.Has(name)).ToList();
        var mismatched = elements.Where(name => values.All.TryGetValue(name, out var value) && !MatchesExpected(value, expected)).ToList();
        return new(audit.Id, missing.Count == 0 && mismatched.Count == 0, missing, mismatched);
    }

    // A formula check passes when it is true. An optional input it reads without testing hasValue first, and that has no
    // value in this run, fails it as missing, the way a listed input with no value does; any other failure ends the run.
    private static RulesAuditResult RunFormulaAudit(RulesProgramAudit audit, RuleValues values)
    {
        try
        {
            return new(audit.Id, audit.Check!.Evaluate(values).Boolean, [], []);
        }
        catch (RuleExpressionException error) when (error.Code == RuleValues.MissingValueCode && error.ValueName is { } name)
        {
            return new(audit.Id, false, [name], []);
        }
    }

    private static bool MatchesExpected(RuleValue value, string expected) => value.Kind switch
    {
        RuleValueKind.Number => decimal.TryParse(expected, NumberStyles.Number, CultureInfo.InvariantCulture, out var number) && value.Number == number,
        RuleValueKind.Text => string.Equals(value.Text, expected, StringComparison.Ordinal),
        _ => false
    };

    private static string AuditReason(RulesProgramAudit audit, RulesAuditResult result, RuleValues values)
    {
        if (result.Missing.Count > 0)
            return $"Audit {audit.Id}: no value for {string.Join(", ", result.Missing)}.";
        var named = new Dictionary<string, RuleValue>(values.All, StringComparer.Ordinal) { ["Audit"] = RuleValue.OfText(audit.Id) };
        if (audit.IsFormula)
        {
            named["Check"] = RuleValue.OfText(audit.Check!.Text);
            return RuleTemplate.Render(audit.OnFail.Reason ?? "Audit {Audit} failed: {Check} is not true.", named, MaximumReasonLength);
        }

        named["Elements"] = RuleValue.OfText(string.Join(", ", audit.Elements ?? []));
        named["Failed"] = RuleValue.OfText(string.Join(", ", result.Mismatched));
        named["Expected"] = RuleValue.OfText(audit.Expected ?? string.Empty);
        return RuleTemplate.Render(audit.OnFail.Reason ?? "Audit {Audit} failed: {Failed} must be {Expected}.", named, MaximumReasonLength);
    }

    /// <summary>The alarm intents of a run: those the deciding rule or failed audits asked for, and a clear for each listed alarm not being raised.</summary>
    private static List<RulesAlarmIntent> Intents(RulesProgram program, IReadOnlyCollection<RulesAlarmIntent> requested)
    {
        var intents = requested.DistinctBy(item => (item.Id, item.Action)).ToList();
        foreach (var id in program.ClearAlarms ?? [])
            if (!intents.Any(item => item.Id == id))
                intents.Add(new(id, RulesProgramAlarm.ClearAction, "clearAlarms"));
        return intents;
    }

    /// <summary>The state a run leaves: what was declared and kept from the last completed run, changed by what this run set, plus the day each guarded rule last decided.</summary>
    private static Dictionary<string, string> Carry(RulesProgram program, IReadOnlyDictionary<string, string> previous,
        IReadOnlyDictionary<string, string> updates)
    {
        var state = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var key in (program.State ?? []).Select(item => item.Name)
                     .Concat(program.Rules.Where(rule => rule.OncePer is not null).Select(rule => OncePerPrefix + rule.Id)))
            if (previous.TryGetValue(key, out var kept)) state[key] = kept;
        foreach (var update in updates) state[update.Key] = update.Value;
        return state;
    }

    private static RuleValue ParseState(RulesProgramState item, string stored) => item.Kind switch
    {
        RulesProgramState.NumberKind when decimal.TryParse(stored, NumberStyles.Number, CultureInfo.InvariantCulture, out var number) => RuleValue.OfNumber(number),
        RulesProgramState.BoolKind when stored is "true" or "false" => RuleValue.OfBoolean(stored == "true"),
        RulesProgramState.TextKind when stored.Length <= MaximumStateValueLength => RuleValue.OfText(stored),
        _ => throw new RuleExpressionException("RULES_STATE_INVALID", $"The stored value of '{item.Name}' is not a valid {item.Kind}, so the run cannot trust it.")
    };

    private static string FormatState(RuleValue value) => value.Kind == RuleValueKind.Text && value.Text.Length > MaximumStateValueLength
        ? throw new RuleExpressionException("RULES_STATE_INVALID", "A state value is at most 256 characters.")
        : value.ToString();

    private static Dictionary<string, RuleValue> SettingValues(IReadOnlyList<RulesProgramSetting> parameters,
        IReadOnlyDictionary<string, RuleValue> settings, List<RulesTraceStep>? trace)
    {
        var values = new Dictionary<string, RuleValue>(StringComparer.Ordinal);
        foreach (var parameter in parameters)
        {
            if (parameter.Optional && !settings.ContainsKey(parameter.Id)) continue;
            var value = parameter.Kind switch
            {
                RulesProgramSetting.BoolKind => BoolSetting(parameter, settings),
                RulesProgramSetting.EnumKind => EnumSetting(parameter, settings),
                _ => NumberSetting(parameter, settings)
            };
            values[parameter.Id] = value;
            trace?.Add(new("setting", parameter.Id, value.ToString()));
        }
        return values;
    }

    private static RuleValue NumberSetting(RulesProgramSetting parameter, IReadOnlyDictionary<string, RuleValue> settings)
    {
        var value = parameter.Default ?? 0m;
        if (settings.TryGetValue(parameter.Id, out var chosen))
            value = chosen.Kind == RuleValueKind.Number ? chosen.Number : throw OutOfRange(parameter);
        if ((parameter.Minimum is { } min && value < min) || (parameter.Maximum is { } max && value > max))
            throw OutOfRange(parameter);
        return RuleValue.OfNumber(value);
    }

    private static RuleValue BoolSetting(RulesProgramSetting parameter, IReadOnlyDictionary<string, RuleValue> settings)
    {
        if (!settings.TryGetValue(parameter.Id, out var chosen)) return RuleValue.OfBoolean(parameter.Default is not (null or 0m));
        return chosen.Kind switch
        {
            RuleValueKind.Boolean => chosen,
            RuleValueKind.Number when chosen.Number is 0m or 1m => RuleValue.OfBoolean(chosen.Number == 1m),
            _ => throw OutOfRange(parameter)
        };
    }

    private static RuleValue EnumSetting(RulesProgramSetting parameter, IReadOnlyDictionary<string, RuleValue> settings)
    {
        var values = parameter.Values ?? [];
        var text = settings.TryGetValue(parameter.Id, out var chosen)
            ? chosen.Kind == RuleValueKind.Text ? chosen.Text : null
            : parameter.DefaultValue ?? (values.Count > 0 ? values[0] : null);
        return text is not null && values.Contains(text, StringComparer.Ordinal) ? RuleValue.OfText(text) : throw OutOfRange(parameter);
    }

    private static RuleExpressionException OutOfRange(RulesProgramSetting parameter) =>
        new(SettingOutOfRange, $"'{parameter.Id}' is outside its allowed range.");

    /// <summary>The proposal, or nothing when the setpoint already holds the value the rule would suggest.</summary>
    private static RulesProposal? Propose(RulesProgramRecommendation recommend, string reason, string? reasonCode,
        RuleValues values, List<RulesTraceStep> trace)
    {
        var resolved = Resolve(recommend, values, trace);
        return resolved.Changed
            ? new(recommend.Setpoint, resolved.Requested, resolved.Value, recommend.Unit, resolved.Limited, reason,
                string.IsNullOrWhiteSpace(recommend.Command) ? null : recommend.Command.Trim(), reasonCode)
            : null;
    }

    private sealed record ResolvedValue(decimal Requested, decimal Value, bool Limited, bool Changed);

    private sealed record GroupDecision(RulesGroupResult? Result, RulesProgramInvariant? Failed, string? HoldReason);

    /// <summary>
    /// Works out every member of a group and checks the invariants on the values that would result, so the group is proposed
    /// whole or held whole. A member that stays as it is keeps its current value in those checks. When no member changes
    /// there is nothing to propose and no invariant is checked. Any failure while working a member fails the run, never a partial group.
    /// </summary>
    private static GroupDecision DecideGroup(RulesProgramRule rule, RulesProgramGroup group, RuleValues values,
        List<RulesTraceStep> trace)
    {
        var members = new List<RulesGroupMember>(group.Members.Count);
        var proposed = new Dictionary<string, RuleValue>(values.All, StringComparer.Ordinal);
        foreach (var member in group.Members)
        {
            var setpoint = member.Setpoint.Trim();
            var previous = Named(values, member.CurrentValue!);
            var resolved = Resolve(member, values, trace);
            var value = resolved.Changed ? resolved.Value : previous;
            proposed[setpoint] = RuleValue.OfNumber(value);
            members.Add(new(setpoint, resolved.Requested, value, previous, member.Unit, resolved.Limited, resolved.Changed,
                string.IsNullOrWhiteSpace(member.Command) ? null : member.Command.Trim()));
        }

        if (!members.Any(member => member.Changed))
        {
            trace.Add(new("group", rule.Id, "every setpoint already holds its value, so no change is proposed"));
            return new(null, null, null);
        }

        RulesProgramInvariant? failed = null;
        var proposedValues = new RuleValues(proposed, values.Tables);
        foreach (var invariant in group.Invariants ?? [])
        {
            var holds = invariant.Condition.Evaluate(proposedValues).Boolean;
            trace.Add(new("invariant", invariant.Id, holds ? "holds" : "violated"));
            if (!holds) failed ??= invariant;
        }

        if (failed is not null)
        {
            trace.Add(new("group", rule.Id, "held, " + failed.Id + " is not met"));
            return new(new(rule.Id, RulesGroupResult.HeldStatus, members, [], failed.Id), failed,
                RuleTemplate.Render(failed.Reason, proposed, MaximumReasonLength));
        }

        trace.Add(new("group", rule.Id, "proposed " + members.Count(member => member.Changed) + " of " + members.Count + " setpoints together"));
        var rollback = members.Where(member => member.Changed).Reverse()
            .Select(member => new RulesRollbackStep(member.Setpoint, member.PreviousValue, member.Unit)).ToArray();
        return new(new(rule.Id, RulesGroupResult.ProposedStatus, members, rollback, null), null, null);
    }

    private static ResolvedValue Resolve(RulesProgramRecommendation recommend, RuleValues values, List<RulesTraceStep> trace)
    {
        try
        {
            return ResolveWithinLimits(recommend, values, trace);
        }
        catch (OverflowException)
        {
            // Limit and increment arithmetic on author values can leave the decimal range, like any expression.
            throw RuleMath.Overflow();
        }
    }

    private static ResolvedValue ResolveWithinLimits(RulesProgramRecommendation recommend, RuleValues values, List<RulesTraceStep> trace)
    {
        var requested = recommend.Value.Evaluate(values).Number;
        var value = requested;
        var maximumChange = Limit(recommend.MaximumChangeFrom, recommend.MaximumChange, values);
        if (!string.IsNullOrWhiteSpace(recommend.CurrentValue) && maximumChange is { } change)
        {
            if (change <= 0)
                throw new RuleExpressionException("RULES_LIMIT_INVALID", "The largest change must be above zero.");
            var current = Named(values, recommend.CurrentValue);
            value = Math.Min(Math.Max(value, current - change), current + change);
        }

        var minimum = Limit(recommend.MinimumFrom, recommend.Minimum, values);
        var maximum = Limit(recommend.MaximumFrom, recommend.Maximum, values);
        if (minimum is { } min && maximum is { } top && min > top)
            throw new RuleExpressionException("RULES_LIMIT_INVALID", "The minimum limit is above the maximum limit.");
        if (minimum is { } low) value = Math.Max(value, low);
        if (maximum is { } max) value = Math.Min(value, max);
        if (recommend.Increment is { } increment)
        {
            value = Math.Round(value / increment, MidpointRounding.AwayFromZero) * increment;
            // Rounding must not carry the value back outside the limits.
            if (minimum is { } floor && value < floor) value = Math.Ceiling(floor / increment) * increment;
            if (maximum is { } ceiling && value > ceiling) value = Math.Floor(ceiling / increment) * increment;
        }

        // The largest change is a safety limit: a minimum or maximum that sits outside it must not push the value past it.
        if (!string.IsNullOrWhiteSpace(recommend.CurrentValue) && maximumChange is { } step &&
            Math.Abs(value - Named(values, recommend.CurrentValue)) > step)
        {
            trace.Add(new("setpoint", recommend.Setpoint, "the limits and the largest change cannot both hold, so no change is proposed"));
            return new(requested, value, value != requested, false);
        }
        var limited = value != requested;
        trace.Add(new("limit", recommend.Setpoint, limited ? "held to the limits" : "within the limits"));
        if (recommend.Deadband is { } deadband && Math.Abs(value - Named(values, recommend.CurrentValue!)) < deadband)
        {
            trace.Add(new("setpoint", recommend.Setpoint, "within the deadband of " + deadband.ToString(CultureInfo.InvariantCulture) + ", no change proposed"));
            return new(requested, value, limited, false);
        }

        if (!string.IsNullOrWhiteSpace(recommend.CurrentValue) && Named(values, recommend.CurrentValue) == value)
        {
            trace.Add(new("setpoint", recommend.Setpoint, "already at " + value.ToString(CultureInfo.InvariantCulture) + ", no change proposed"));
            return new(requested, value, limited, false);
        }

        return new(requested, value, limited, true);
    }

    private static decimal? Limit(string? name, decimal? fixedValue, RuleValues values) =>
        string.IsNullOrWhiteSpace(name) ? fixedValue : Named(values, name);

    // A name the module declares but the run did not supply is a coded failure, not an unhandled KeyNotFoundException.
    private static decimal Named(RuleValues values, string name) =>
        values.All.TryGetValue(name, out var value)
            ? value.Number
            : throw new RuleExpressionException("RULES_VALUE_MISSING", $"'{name}' has no value in this run.");
}
