using WellSiteAutoPilot.Domain.Recommendations;

namespace WellSiteAutoPilot.Application.Recommendations;

/// <summary>
/// When an approved recommendation still waits for a person to execute it. A Recommendation-mode approval is a
/// decision, not a send: executing it is a separate step that a person with <c>control.manage</c> takes through the
/// gate. Until then, and while the gate would still accept its age, it is open work, not a closed decision. The list,
/// the detail and the totals all use this one rule, so the Recommendations page and its counts never disagree.
/// </summary>
public static class RecommendationExecutionReadiness
{
    /// <summary>The prefix of every actor that is the platform itself, such as the autonomy gate or the scheduler.</summary>
    public const string SystemActorPrefix = "system:";

    /// <summary>A decision a person made. The gate's own Autonomous approvals never qualify for execution.</summary>
    public static bool IsPersonDecision(string? decisionBy) =>
        !string.IsNullOrWhiteSpace(decisionBy) && !decisionBy.StartsWith(SystemActorPrefix, StringComparison.Ordinal);

    /// <summary>
    /// Approved by a person, not yet sent (no control action), not advice, not expired, and no older than the gate
    /// accepts for an approved recommendation (<c>Control:Autonomous:ApprovedRecommendationMaxAgeMinutes</c>, counted
    /// from when it was made, as the gate counts it). The gate still decides everything else when it is executed.
    /// </summary>
    public static bool IsReadyToExecute(RecommendationRecord recommendation, DateTimeOffset now, TimeSpan maximumApprovalAge)
    {
        ArgumentNullException.ThrowIfNull(recommendation);
        return recommendation.Status == RecommendationStatus.Approved
            && recommendation.ControlActionId is null
            && recommendation.Command != RecommendationCommands.Advisory
            && IsPersonDecision(recommendation.DecisionBy)
            && (recommendation.ExpiresAtUtc is null || recommendation.ExpiresAtUtc > now)
            && recommendation.CreatedAtUtc >= now - maximumApprovalAge;
    }
}
