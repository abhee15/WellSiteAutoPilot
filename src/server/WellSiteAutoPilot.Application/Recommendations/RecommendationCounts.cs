namespace WellSiteAutoPilot.Application.Recommendations;

/// <summary>
/// Authorized recommendation totals: waiting for a decision, waiting but past expiry, decided, and approved but still
/// waiting for a person to execute (<see cref="RecommendationExecutionReadiness"/>). A recommendation counts once:
/// one that is ready to execute is not also counted as decided.
/// </summary>
public sealed record RecommendationCounts(int Awaiting, int Expired, int Decided, int ReadyToExecute);
