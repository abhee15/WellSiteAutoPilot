using WellSiteAutoPilot.Failures;
using WellSiteAutoPilot.Integration.Contracts.Providers;
using WellSiteAutoPilot.Integration.ForeSite;
using WellSiteAutoPilot.IntegrationGateway.Adapters;

namespace WellSiteAutoPilot.IntegrationGateway.Providers;

// Bounded connection/revision sessions. One operation per session coalesces expiry
// and prevents a concurrent 401 token storm. Busy entries are never disposed.
public sealed class ForeSiteConnectionMeasurements(IHttpClientFactory clients, TimeProvider clock) : IDisposable
{
    private readonly object _gate = new();
    private readonly Dictionary<Guid, Entry> _sessions = [];
    private bool _disposed;

    public Task<EngineeringValue> ReadAsync(ConnectionMeasurementRequest request, CancellationToken cancellationToken) =>
        WithSessionAsync(request, async session => await new ForeSiteCurrentDataProvider(session.Session)
            .GetCurrentAsync(request.ExternalId, request.Quantity, request.Capability, session.Token), cancellationToken,
            ForeSiteAdapter.CurrentReadTimeout(request.Capability));

    /// <summary>
    /// An internal shared controller snapshot, not a new dynamic or author-accessible provider operation.
    /// It inherits the same connection/revision session, timeout, serialization and error mapping as scalar reads.
    /// </summary>
    public Task<IReadOnlyDictionary<string, EngineeringValue>> ReadSnapshotAsync(
        ConnectionMeasurementRequest request, IReadOnlyCollection<string> quantities, CancellationToken cancellationToken) =>
        WithSessionAsync(request, async session => await new ForeSiteCurrentDataProvider(session.Session)
            .GetCurrentSnapshotAsync(request.ExternalId, quantities, session.Token), cancellationToken);

    /// <summary>Every requested catalogued reading of one well from one status read, each reported on its own.</summary>
    public Task<AdapterCurrentSnapshot> ReadCurrentSnapshotAsync(AdapterCurrentSnapshotRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        return WithSessionAsync(new(request.ConnectionId, request.ConnectionRevision, request.Settings, request.ExternalId, "CurrentSnapshot"),
            session => ForeSiteSurveillanceSnapshot.DescribeAsync(session.Session, request.ExternalId, request.Quantities, session.Token),
            cancellationToken);
    }

    public Task<HistoricalReadResult> ReadHistoryAsync(ConnectionHistoryRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        HistoricalReadLimits.Validate(request.Read);
        return WithSessionAsync(new(request.ConnectionId, request.ConnectionRevision, request.Settings,
            request.Read.AssetExternalId, request.Read.Quantity),
            async session => await new ForeSiteHistoricalDataProvider(session.Session).ReadHistoryAsync(request.Read, session.Token), cancellationToken);
    }

    public Task<AssetConfigurationResult> ReadConfigurationAsync(ConnectionConfigurationRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(request.Read);
        return WithSessionAsync(new(request.ConnectionId, request.ConnectionRevision, request.Settings,
            request.Read.AssetExternalId, "AssetConfiguration"),
            async session => await new ForeSiteConfigurationDataProvider(session.Session).ReadConfigurationAsync(request.Read, session.Token), cancellationToken);
    }

    public Task<LatestWellTestResult> ReadLatestWellTestAsync(ConnectionMeasurementRequest connection,
        LatestWellTestReadRequest request, CancellationToken cancellationToken) =>
        WithSessionAsync(connection, session => new ForeSiteLatestWellTestReader(session.Session)
            .ReadAsync(request, session.Token), cancellationToken);

    public Task<ForeSiteDailyAverageResult> ReadDailyAverageAsync(ConnectionMeasurementRequest connection,
        ForeSiteDailyAverageRequest request, CancellationToken cancellationToken) =>
        WithSessionAsync(connection, session => new ForeSiteDailyAverageReader(session.Session)
            .ReadAsync(request, session.Token), cancellationToken);

    public Task<ForeSiteActiveAlarmResult> ReadActiveAlarmsAsync(ConnectionMeasurementRequest connection,
        ForeSiteActiveAlarmRequest request, CancellationToken cancellationToken) =>
        WithSessionAsync(connection, session => new ForeSiteActiveAlarmReader(session.Session)
            .ReadAsync(request, session.Token), cancellationToken);

    public Task<ForeSiteSavedSetpointResult> ReadSavedSetpointsAsync(ConnectionMeasurementRequest connection,
        ForeSiteSavedSetpointRequest request, CancellationToken cancellationToken) =>
        WithSessionAsync(connection, session => new ForeSiteSavedSetpointReader(session.Session)
            .ReadAsync(request, session.Token), cancellationToken);

    public Task<ForeSiteApplicableQuantitiesResult> ReadApplicableQuantitiesAsync(ConnectionMeasurementRequest connection,
        ForeSiteApplicableQuantitiesRequest request, CancellationToken cancellationToken) =>
        WithSessionAsync(connection, session => ForeSiteApplicableQuantitiesReader
            .ReadAsync(session.Session, request, session.Token), cancellationToken);

    // Sent once. Any failure here, including a timeout, leaves the outcome unknown and is never retried.
    public Task<GatewayCommandResponse> SendCommandAsync(GatewayCommandRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        return WithSessionAsync(new(request.ConnectionId, request.ConnectionRevision, request.Settings, request.ExternalId, request.Command),
            session => new ForeSiteSetpointWriter(session.Session).SendAsync(request, session.Token), cancellationToken,
            TimeSpan.FromSeconds(30));
    }

    private async Task<T> WithSessionAsync<T>(ConnectionMeasurementRequest request,
        Func<(ForeSiteSession Session, CancellationToken Token),         Task<T>> read, CancellationToken cancellationToken,
                TimeSpan? timeout = null)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.ConnectionId == Guid.Empty || request.ConnectionRevision < 1 || request.Settings is null ||
            AdapterSettingsValidator.Validate(ForeSiteAdapter.Descriptor, request.Settings).Count != 0)
            throw Failure("FORESITE_CONNECTION_INVALID");
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        using var timer = clock.CreateTimer(_ => budget.Cancel(), null,
            timeout ?? TimeSpan.FromSeconds(ForeSiteAdapter.DefaultReadTimeoutSeconds), Timeout.InfiniteTimeSpan);
        var entry = Acquire(request);
        try
        {
            await entry.Gate.WaitAsync(budget.Token);
            try
            {
                return await read((entry.Session, budget.Token));
            }
            finally { entry.Gate.Release(); }
        }
        // The code stays the contract; ForeSite's own explanation rides beside it, normalized (ADR-014). Diagnostic text does not.
        catch (ForeSiteMeasurementException error) { throw Failure(error.Code, error.ProviderMessage); }
        catch (ForeSiteTokenException) { throw Failure("FORESITE_AUTHENTICATION_FAILED"); }
        catch (HttpRequestException) { throw Failure("FORESITE_UNREACHABLE"); }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested) { throw new WellSiteAutoPilotException("FORESITE_READ_TIMEOUT", FailureKind.DependencyTimeout,
            "ForeSite did not answer the read in time.", retryable: true); }
        finally
        {
            lock (_gate)
            {
                entry.Users--;
                entry.LastUse = clock.GetUtcNow();
                if (entry.Retired && entry.Users == 0) entry.Dispose();
            }
        }
    }

    private Entry Acquire(ConnectionMeasurementRequest request)
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            foreach (var pair in _sessions.Where(pair => pair.Value.Users == 0 &&
                clock.GetUtcNow() - pair.Value.LastUse > TimeSpan.FromMinutes(2)).ToArray())
            {
                _sessions.Remove(pair.Key);
                pair.Value.Dispose();
            }
            var address = ForeSiteAdapter.BaseAddress(request.Settings[ForeSiteAdapter.BaseUrlSetting]!);
            if (_sessions.TryGetValue(request.ConnectionId, out var current) &&
                (current.Revision != request.ConnectionRevision || current.Client.BaseAddress != address))
            {
                _sessions.Remove(request.ConnectionId);
                current.Retired = true;
                if (current.Users == 0) current.Dispose();
                current = null;
            }
            if (current is null)
            {
                if (_sessions.Count >= 128) throw Failure("FORESITE_SESSION_CAPACITY");
                var client = clients.CreateClient(AdapterConnectionTester.WindowsClientName);
                client.BaseAddress = address;
                client.MaxResponseContentBufferSize = 1024 * 1024;
                current = new(client, request.ConnectionRevision, clock.GetUtcNow());
                _sessions.Add(request.ConnectionId, current);
            }
            current.Users++;
            return current;
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _disposed = true;
            foreach (var entry in _sessions.Values)
            {
                entry.Retired = true;
                if (entry.Users == 0) entry.Dispose();
            }
            _sessions.Clear();
        }
    }

    private sealed class Entry(HttpClient client, int revision, DateTimeOffset now) : IDisposable
    {
        public HttpClient Client { get; } = client;
        public int Revision { get; } = revision;
        public ForeSiteSession Session { get; } = new(client);
        public SemaphoreSlim Gate { get; } = new(1, 1);
        public int Users { get; set; }
        public bool Retired { get; set; }
        public DateTimeOffset LastUse { get; set; } = now;
        public void Dispose() { Client.Dispose(); Gate.Dispose(); }
    }
    private static WellSiteAutoPilotException Failure(string code, string? providerMessage = null) => new(code,
        FailureKind.DependencyUnavailable, "The saved ForeSite connection did not provide the requested data.")
        { ProviderMessage = providerMessage };
}
