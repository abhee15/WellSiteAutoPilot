using WellSiteAutoPilot.Integration.Contracts.Providers;

namespace WellSiteAutoPilot.IntegrationGateway.Adapters;

/// <summary>
/// Registers a typed read for every history operation the descriptor declares, all answered by one handler that receives
/// a request already checked against the operation's quantity, asset and limits. The catalog requires a registered read for
/// each history operation, so an adapter that serves history (shipped or added by a host) registers through here.
/// </summary>
public static class RegisteredHistoryReads
{
    public static AdapterRegistration Register(AdapterDescriptor descriptor,
        Func<ConnectionHistoryRequest, IServiceProvider, CancellationToken, Task<HistoricalReadResult>> read)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        ArgumentNullException.ThrowIfNull(read);
        var reads = descriptor.ReadOperations()
            .Where(operation => operation.CapabilityId == "engineering.history")
            .Select(operation => AdapterReadRegistration.Create<HistoricalReadRequest, HistoricalReadResult>(
                operation, (request, invocation, services, cancellationToken) =>
                {
                    HistoricalReadLimits.Validate(request);
                    if (request.Quantity != operation.Quantity || request.AssetExternalId != invocation.ExternalId ||
                        request.EndUtc - request.StartUtc > TimeSpan.FromDays(operation.Limits.MaximumWindowDays!.Value) ||
                        request.MaximumSamples > operation.Limits.MaximumSamples!.Value)
                        throw AdapterReadEndpoints.InvalidRequest();

                    return read(new(invocation.ConnectionId, invocation.ConnectionRevision, invocation.Settings.ToDictionary(StringComparer.Ordinal), request),
                        services, cancellationToken);
                })).ToArray();
        return new(descriptor, reads) { History = read };
    }
}
