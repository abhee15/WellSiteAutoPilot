using WellSiteAutoPilot.ModuleSdk.Rules;

namespace WellSiteAutoPilot.Application.Logic.Rules;

/// <summary>
/// Turns a definition into the program the module SDK's rules runtime runs, with every formula worked out by the interpreter.
/// A formula is parsed when it is worked out, as the engine always has, so a run reaches the same result and the same
/// failure at the same step. Notes are left behind: a run never reads them.
/// </summary>
public static class RulesProgramBinder
{
    public static RulesProgram Bind(RulesDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        return new(
            Settings(definition),
            definition.Calculations.Select(item => new RulesProgramCalculation(item.Id, Interpreted(item.Expression), item.IsCondition)).ToArray(),
            definition.Rules.Select(Rule).ToArray(),
            definition.Constraints?.Select(Interpreted).ToArray(),
            definition.Audits?.Select(Audit).ToArray(),
            definition.AuditMode == RulesDefinition.ReportAllMode,
            definition.State?.Select(item => new RulesProgramState(item.Name, item.Kind)).ToArray(),
            definition.ClearAlarms,
            definition.Decisions?.Select(item => new RulesProgramDecision(item.Id, item.Title)).ToArray(),
            Tables(definition));
    }

    /// <summary>The lookup tables of a definition as the runtime reads them, or null when it has none.</summary>
    public static IReadOnlyList<RulesProgramTable>? Tables(RulesDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        return definition.Tables?.Select(table => new RulesProgramTable(
            table.Id,
            table.Columns.Select(column => column.Id).ToArray(),
            table.Rows.Select(row => new RulesProgramTableRow(row.Values, row.Key, row.KeyText)).ToArray(),
            table.EffectiveMatch,
            table.HasTextKeys)).ToArray();
    }

    /// <summary>The settings of a definition as the runtime reads them.</summary>
    public static IReadOnlyList<RulesProgramSetting> Settings(RulesDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        return definition.Parameters.Select(item => new RulesProgramSetting(item.Id, item.EffectiveKind, item.Default, item.Minimum,
            item.Maximum, item.Values, item.DefaultValue, item.Optional)).ToArray();
    }

    /// <summary>A formula the interpreter works out from its text.</summary>
    public static RuleFormula Interpreted(string text) =>
        new(text, values => RuleEvaluator.Evaluate(RuleExpressionParser.Parse(text), values));

    private static RulesProgramRule Rule(RulesRule rule) => new(
        rule.Id,
        Interpreted(rule.When),
        rule.Reason,
        rule.OutcomeCode,
        rule.Title,
        rule.Recommend is { } recommend ? Recommendation(recommend) : null,
        rule.ReasonCode,
        Alarm(rule.Alarm),
        rule.Set?.Select(item => new RulesProgramStateUpdate(item.Key, Interpreted(item.Value))).ToArray(),
        rule.OncePer,
        rule.Group is { } group
            ? new RulesProgramGroup(group.Members.Select(Recommendation).ToArray(),
                group.Invariants?.Select(item => new RulesProgramInvariant(item.Id, Interpreted(item.Expression), item.Reason,
                    item.OutcomeCode, item.ReasonCode)).ToArray())
            : null,
        rule.Decision);

    private static RulesProgramRecommendation Recommendation(RulesRecommendation item) => new(
        item.Setpoint, Interpreted(item.ValueExpression), item.Unit, item.CurrentValue, item.Minimum, item.Maximum, item.MaximumChange,
        item.MinimumFrom, item.MaximumFrom, item.MaximumChangeFrom, item.Command, item.Deadband, item.Increment);

    private static RulesProgramAudit Audit(RulesAudit audit) => new(
        audit.Id,
        new RulesProgramAuditFailure(audit.OnFail.OutcomeCode, audit.OnFail.ReasonCode, audit.OnFail.Reason, Alarm(audit.OnFail.Alarm)),
        audit.Elements,
        audit.Expected,
        audit.Check is { } check ? Interpreted(check) : null);

    private static RulesProgramAlarm? Alarm(RulesAlarm? alarm) => alarm is null ? null : new(alarm.Id, alarm.Action);
}
