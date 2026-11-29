namespace WellSiteAutoPilot.Application.Logic.Rules;

/// <summary>An input the module declares, as an expression reads it.</summary>
public sealed record RulesInput(string Name, string? Unit);

/// <summary>A problem in a definition. Start and End are character offsets inside the expression at Path, when known.</summary>
public sealed record RulesDiagnostic(string Code, string Severity, string Message, string Path, int? Start, int? End);

/// <summary>Everything an editor can offer or explain while someone writes rules.</summary>
public sealed record RulesCatalogue(
    IReadOnlyList<RulesInput> Inputs,
    IReadOnlyList<RulesParameter> Parameters,
    IReadOnlyList<RulesCalculation> Calculations,
    IReadOnlyList<RuleFunction> Functions,
    IReadOnlyList<RuleOperator> Operators);

public sealed record RulesDiagnosticsResult(IReadOnlyList<RulesDiagnostic> Diagnostics, RulesCatalogue Catalogue);

/// <summary>
/// Checks rules text as it is typed and says where each problem is. It runs the same checks a saved draft and a
/// submission run, so an editor can never accept what the server will refuse.
/// </summary>
public static class RulesDiagnostics
{
    public const string Error = "error";

    public static RulesDiagnosticsResult Analyze(string? rulesJson, IReadOnlyList<RulesInput> inputs)
    {
        ArgumentNullException.ThrowIfNull(inputs);
        RulesDefinition definition;
        try
        {
            definition = RulesDefinition.Parse(rulesJson ?? string.Empty);
        }
        catch (RuleExpressionException ex)
        {
            return new([new(ex.Code, Error, ex.Message, string.Empty, null, null)], Catalogue(RulesDefinition.Empty, inputs));
        }

        var issues = RulesEngine.Validate(definition, inputs.Select(input => input.Name).ToArray());
        var diagnostics = issues
            .Select(issue => new RulesDiagnostic(issue.Code, Error, issue.Message, issue.Path,
                issue.Start < 0 ? null : issue.Start, issue.Start < 0 ? null : issue.End))
            .ToArray();
        return new(diagnostics, Catalogue(definition, inputs));
    }

    private static RulesCatalogue Catalogue(RulesDefinition definition, IReadOnlyList<RulesInput> inputs) =>
        new(inputs, definition.Parameters, definition.Calculations, RuleEvaluator.Functions, RuleExpressionParser.Operators);
}
