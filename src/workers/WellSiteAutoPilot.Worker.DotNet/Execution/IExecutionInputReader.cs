using WellSiteAutoPilot.Integration.Contracts.Providers;
using WellSiteAutoPilot.Messaging.Contracts.Execution;

namespace WellSiteAutoPilot.Worker.DotNet.Execution;

/// <summary>
/// How the execution engine reads an input. <see cref="GatewayDataClient"/> is the production reader (Gateway HTTP for
/// the simulator, the broker read plan otherwise). The engine depends on this seam, not the client, so the run's own
/// handling of a refused or missing read can be checked without a broker.
/// </summary>
public interface IExecutionInputReader
{
    /// <summary>
    /// Reads one bound input for an execution; a refused read throws with its closed failure code. A refusal that means the provider
    /// has no value for the input now throws with <see cref="WellSiteAutoPilot.Failures.FailureKind.NotFound"/>, and only such a
    /// refusal does, so the engine can leave an optional input out without knowing any provider's codes.
    /// </summary>
    Task<EngineeringValue> GetCurrentAsync(Guid executionId, ExecutionInputBindingV2 input, CancellationToken cancellationToken = default);

    /// <summary>The legacy V1 read of one quantity for one asset.</summary>
    Task<EngineeringValue> GetCurrentAsync(string assetExternalId, string quantity, CancellationToken cancellationToken = default);
}
