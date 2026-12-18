using System.Text.Json;
using WellSiteAutoPilot.Integration.Contracts.Providers;

namespace WellSiteAutoPilot.IntegrationGateway.Adapters;

/// <summary>Local Gateway registration pairing a catalog operation with its typed handler.</summary>
public sealed class AdapterReadRegistration
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        UnmappedMemberHandling = System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow
    };
    private readonly Func<AdapterReadInvocation<JsonElement>, IServiceProvider, CancellationToken, Task<byte[]>> _invoke;

    private AdapterReadRegistration(AdapterOperationDescriptor operation,
        Func<AdapterReadInvocation<JsonElement>, IServiceProvider, CancellationToken, Task<byte[]>> invoke)
    {
        Operation = operation;
        _invoke = invoke;
    }

    public AdapterOperationDescriptor Operation { get; }

    public static AdapterReadRegistration Create<TRequest, TResponse>(AdapterOperationDescriptor operation,
        Func<TRequest, AdapterReadInvocation<JsonElement>, IServiceProvider, CancellationToken, Task<TResponse>> read)
        where TRequest : class
    {
        return new(operation, async (invocation, services, cancellationToken) =>
        {
            TRequest? request;
            try { request = invocation.Input.Deserialize<TRequest>(JsonOptions); }
            catch (JsonException) { throw AdapterReadEndpoints.InvalidRequest(); }

            if (request is null) throw AdapterReadEndpoints.InvalidRequest();
            var result = await read(request, invocation, services, cancellationToken);
            if (result is null) throw AdapterReadEndpoints.InvalidResponse();

            var bytes = JsonSerializer.SerializeToUtf8Bytes(result, JsonOptions);
            if (bytes.Length > operation.Limits.MaximumReplyBytes)
                throw AdapterReadEndpoints.InvalidResponse();
            return bytes;
        });
    }

    internal Task<byte[]> InvokeAsync(AdapterReadInvocation<JsonElement> invocation, IServiceProvider services, CancellationToken cancellationToken) =>
        _invoke(invocation, services, cancellationToken);
}

/// <summary>
/// An installed adapter: its descriptor, its registered reads and, when it serves them, the handlers the Server's
/// execution path calls for one current value or one page of history. An adapter with no handler answers 404.
/// Testing a connection and listing what the system holds come from here too, so the Gateway never branches on an
/// adapter's key and an adapter registered by its host works like a shipped one.
/// </summary>
public sealed record AdapterRegistration(AdapterDescriptor Descriptor, IReadOnlyList<AdapterReadRegistration> Reads)
{
    /// <summary>
    /// Tries already-validated settings against the outside system. The handler bounds its own time
    /// (<see cref="AdapterConnectionTester.Timeout"/>) and reports a timeout as a result, never by throwing. Without one
    /// the adapter answers that it cannot be tested yet.
    /// </summary>
    public Func<IReadOnlyDictionary<string, string?>, IServiceProvider, CancellationToken, Task<AdapterTestResult>>? Test { get; init; }

    /// <summary>
    /// Lists what the system holds for already-validated settings, within <see cref="AdapterDiscoverer.Timeout"/>. Present
    /// exactly when the descriptor declares asset discovery; the catalog refuses any other pairing.
    /// </summary>
    public Func<IReadOnlyDictionary<string, string?>, IServiceProvider, CancellationToken, Task<DiscoveryResult>>? Discover { get; init; }

    /// <summary>
    /// Values this server can offer for a setting the descriptor marks as having suggestions, or null when it has none
    /// to offer. Required whenever the descriptor marks any setting that way.
    /// </summary>
    public Func<string, IReadOnlyList<AdapterSettingSuggestion>?>? SuggestSetting { get; init; }

    public Func<ConnectionMeasurementRequest, IServiceProvider, CancellationToken, ValueTask<EngineeringValue>>? Current { get; init; }

    /// <summary>
    /// Reads several current values of one object together, when the system serves them in one call. Optional: without it
    /// the Gateway reads each value through <see cref="Current"/> and classifies failures by the descriptor's declared
    /// read failure meanings. The Gateway has already checked the request against the description and checks the answer.
    /// </summary>
    public Func<AdapterCurrentSnapshotRequest, IServiceProvider, CancellationToken, Task<AdapterCurrentSnapshot>>? CurrentSnapshot { get; init; }

    public Func<ConnectionHistoryRequest, IServiceProvider, CancellationToken, Task<HistoricalReadResult>>? History { get; init; }
}
