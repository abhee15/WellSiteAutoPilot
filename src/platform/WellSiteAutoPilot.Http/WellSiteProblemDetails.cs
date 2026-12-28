using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Mvc;

namespace WellSiteAutoPilot.Http;

public sealed class WellSiteProblemDetails : ProblemDetails
{
    public string Code { get; init; } = string.Empty;

    public string CorrelationId { get; init; } = string.Empty;

    public string TraceId { get; init; } = string.Empty;

    public bool Retryable { get; init; }

    /// <summary>What the provider itself reported for a refused read, normalized and bounded (ADR-014); absent otherwise.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ProviderMessage { get; init; }
}
