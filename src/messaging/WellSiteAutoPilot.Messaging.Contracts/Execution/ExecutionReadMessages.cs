using WellSiteAutoPilot.Integration.Contracts.Providers;

namespace WellSiteAutoPilot.Messaging.Contracts.Execution;

public sealed record ExecutionReadCurrentV1(Guid ExecutionId, Guid ReadPlanId);
/// <summary>
/// A measurement, or the safe code of a refused read. <paramref name="NoValue"/> says the Server judged the refusal to mean the provider
/// has no value for the input (<see cref="AdapterReadFailures"/>), so a run may leave an optional input out; the worker keeps no
/// provider's codes of its own. An older Server leaves it false, which only ever fails a run, never lets a bad read through.
/// <paramref name="ProviderMessage"/> is what the provider said when it refused the read, normalized by the Server (ADR-014);
/// only ever beside a <paramref name="FailureCode"/>. An older worker ignores it; an older Server never sends it.
/// </summary>
public sealed record ExecutionReadReplyV1(EngineeringValue? Value, string? FailureCode, bool NoValue = false,
    string? ProviderMessage = null);
