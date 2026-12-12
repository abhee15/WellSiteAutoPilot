using WellSiteAutoPilot.Failures;
using WellSiteAutoPilot.Integration.Contracts.Providers;
using WellSiteAutoPilot.Integration.CygNet.Adapter;

namespace WellSiteAutoPilot.IntegrationGateway.Providers;

/// <summary>Reads one current value for a saved CygNet connection, after the Server has authorized the read plan.</summary>
public sealed class CygNetConnectionMeasurements(ICygNetClient client)
{
    public async Task<HistoricalReadResult> ReadHistoryAsync(ConnectionHistoryRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        HistoricalReadLimits.Validate(request.Read);
        if (request.ConnectionId == Guid.Empty || request.ConnectionRevision < 1 || request.Settings is null ||
            AdapterSettingsValidator.Validate(CygNetAdapter.Descriptor, request.Settings).Count != 0 ||
            CygNetAdapter.ReadConnection(request.Settings, out _) is not { } connection)
            throw new WellSiteAutoPilotException("CYGNET_CONNECTION_INVALID", FailureKind.Validation, "The saved CygNet connection is not valid.");
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        budget.CancelAfter(CygNetAdapter.ReadTimeout(client, "history." + request.Read.Quantity.ToLowerInvariant()));
        try { return await new CygNetHistoricalDataProvider(client, connection).ReadHistoryAsync(request.Read, budget.Token); }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new WellSiteAutoPilotException("CYGNET_READ_TIMEOUT", FailureKind.DependencyTimeout, "CygNet did not return history in time.", retryable: true);
        }
    }

    public async Task<EngineeringValue> ReadAsync(ConnectionMeasurementRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.ConnectionId == Guid.Empty || request.ConnectionRevision < 1 || request.Settings is null ||
            AdapterSettingsValidator.Validate(CygNetAdapter.Descriptor, request.Settings).Count != 0 ||
            CygNetAdapter.ReadConnection(request.Settings, out _) is not { } connection)
            throw new WellSiteAutoPilotException("CYGNET_CONNECTION_INVALID", FailureKind.Validation,
                "The saved CygNet connection is not valid.");
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        budget.CancelAfter(CygNetAdapter.ReadTimeout(client, request.Capability == AdapterReadRules.EngineeringSetpointCapability
            ? CygNetAdapter.SetpointOperationKey : "current." + request.Quantity.ToLowerInvariant()));
        try { return await new CygNetConnectionDataProvider(client, connection).GetCurrentAsync(request.ExternalId, request.Quantity, request.Unit, request.Capability, budget.Token); }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new WellSiteAutoPilotException("CYGNET_READ_TIMEOUT", FailureKind.DependencyTimeout, "CygNet did not return the value in time.", retryable: true);
        }
    }
}
