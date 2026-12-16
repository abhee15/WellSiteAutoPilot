namespace WellSiteAutoPilot.Application.Recommendations;

/// <summary>Authorized recommendation totals: waiting for a decision, waiting but past expiry, and already decided.</summary>
public sealed record RecommendationCounts(int Awaiting, int Expired, int Decided);
