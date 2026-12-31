namespace WellSiteAutoPilot.Api.Contracts.Recommendations;

/// <summary>
/// Totals over every recommendation the caller may read, not just the newest page: waiting for a decision,
/// waiting but past expiry, decided, and approved but still waiting for a person to execute. Each recommendation is
/// counted once.
/// </summary>
public sealed record RecommendationCountsResponse(int Awaiting, int Expired, int Decided, int ReadyToExecute);
