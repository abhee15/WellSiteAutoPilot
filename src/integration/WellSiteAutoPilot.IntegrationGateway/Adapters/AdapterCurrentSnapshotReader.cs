using WellSiteAutoPilot.Failures;
using WellSiteAutoPilot.Integration.Contracts.Providers;

namespace WellSiteAutoPilot.IntegrationGateway.Adapters;

/// <summary>
/// The current values of several named readings of one object, for any adapter. An adapter that reads them together
/// registers <see cref="AdapterRegistration.CurrentSnapshot"/>; every other adapter with a current read is read one value at
/// a time, a few at once, and each failure is reported by the meaning its adapter declares for the code. Only readings the
/// description names as current readings of the object's asset type are read, so a request cannot reach anything else.
/// </summary>
internal static class AdapterCurrentSnapshotReader
{
    /// <summary>How many single reads run at once when the adapter has no snapshot read of its own.</summary>
    internal const int ConcurrentReads = 6;

    public static async Task<AdapterCurrentSnapshot?> ReadAsync(AdapterRegistration registration, AdapterCurrentSnapshotRequest request,
        IServiceProvider services, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(registration);
        if (registration.CurrentSnapshot is null && registration.Current is null)
            return null;

        var operations = Validate(registration.Descriptor, request);
        if (registration.CurrentSnapshot is { } snapshot)
        {
            var answer = await snapshot(request, services, cancellationToken);
            return AdapterCurrentSnapshots.Answers(answer, request.ExternalId, request.Quantities)
                ? answer
                : throw AdapterReadEndpoints.InvalidResponse();
        }

        using var gate = new SemaphoreSlim(ConcurrentReads);
        var reads = request.Quantities.Select(async quantity =>
        {
            await gate.WaitAsync(cancellationToken);
            try
            {
                return await ObserveAsync(registration, operations[quantity], request, services, cancellationToken);
            }
            finally
            {
                gate.Release();
            }
        }).ToArray();
        return new(request.ExternalId, await Task.WhenAll(reads), DateTimeOffset.UtcNow);
    }

    /// <summary>The current read operation behind each requested reading, or a refusal when the request names anything else.</summary>
    private static Dictionary<string, AdapterOperationDescriptor> Validate(AdapterDescriptor descriptor, AdapterCurrentSnapshotRequest request)
    {
        if (request is null || request.ConnectionId == Guid.Empty || request.ConnectionRevision < 1 || request.Settings is null ||
            string.IsNullOrWhiteSpace(request.ExternalId) || request.ExternalId.Length > 128 || request.ExternalId.Any(char.IsControl) ||
            string.IsNullOrWhiteSpace(request.ResourceKind) || request.Quantities is null ||
            request.Quantities.Count is < 1 or > AdapterCurrentSnapshots.MaximumQuantities ||
            request.Quantities.Distinct(StringComparer.Ordinal).Count() != request.Quantities.Count ||
            AdapterSettingsValidator.Validate(descriptor, request.Settings).Count != 0)
            throw AdapterReadEndpoints.InvalidRequest();

        // Named current readings only: a family pattern's quantity is just its example.
        var named = descriptor.ReadOperations()
            .Where(operation => operation.ResourceKind == request.ResourceKind &&
                                operation.CapabilityId == AdapterReadRules.EngineeringCurrentCapability &&
                                operation.Quantity is not null && operation.QuantityPattern is null)
            .GroupBy(operation => operation.Quantity!, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal);
        return request.Quantities.All(named.ContainsKey)
            ? request.Quantities.ToDictionary(quantity => quantity, quantity => named[quantity], StringComparer.Ordinal)
            : throw AdapterReadEndpoints.InvalidRequest();
    }

    private static async Task<AdapterCurrentObservation> ObserveAsync(AdapterRegistration registration, AdapterOperationDescriptor operation,
        AdapterCurrentSnapshotRequest request, IServiceProvider services, CancellationToken cancellationToken)
    {
        var quantity = operation.Quantity!;
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        budget.CancelAfter(TimeSpan.FromSeconds(operation.Limits.TimeoutSeconds ?? 30));
        try
        {
            var value = await registration.Current!(new ConnectionMeasurementRequest(request.ConnectionId, request.ConnectionRevision,
                request.Settings, request.ExternalId, quantity, operation.CapabilityId, operation.Unit), services, budget.Token);
            if (value is null || value.Quantity != quantity || string.IsNullOrWhiteSpace(value.Unit) || value.Unit.Length > 32 ||
                value.Unit.Any(char.IsControl))
                return new(quantity, null, AdapterCurrentObservation.Invalid);
            if (value.Value is null)
                return new(quantity, null, AdapterCurrentObservation.NoValue);
            return operation.Unit is not null && !string.Equals(operation.Unit, value.Unit, StringComparison.Ordinal)
                ? new(quantity, value.Unit, AdapterCurrentObservation.UnitMismatch)
                : new(quantity, value.Unit, AdapterCurrentObservation.Observed);
        }
        catch (WellSiteAutoPilotException failure)
        {
            return new(quantity, null, AdapterCurrentSnapshots.StatusFor(registration.Descriptor, failure.Code));
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new(quantity, null, AdapterCurrentObservation.Unavailable);
        }
    }
}
