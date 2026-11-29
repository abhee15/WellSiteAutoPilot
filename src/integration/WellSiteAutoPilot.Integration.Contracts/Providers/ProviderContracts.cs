namespace WellSiteAutoPilot.Integration.Contracts.Providers;

public enum ProviderHealthState
{
    Unknown = 0,
    Healthy = 1,
    Degraded = 2,
    Unavailable = 3
}

public enum ProviderCompatibilityState
{
    Unknown = 0,
    Compatible = 1,
    CompatibleWithWarnings = 2,
    Incompatible = 3
}

public enum ProviderCapabilityKind
{
    CurrentData = 0,
    HistoricalData = 1,
    Alarms = 2,
    AssetDiscovery = 3,
    Calculation = 4,
    Command = 5,
    Verification = 6,
    ConfigurationData = 7,
    ExtensionRead = 8
}

public sealed record ProviderHealth(
    string ProviderId,
    string DisplayName,
    ProviderHealthState State,
    string? Reason = null,
    DateTimeOffset? LastSuccessfulOperationAt = null);

public sealed record ProviderCapability(
    ProviderCapabilityKind Kind,
    string Name,
    string ContractVersion = "1");

public sealed record ProviderDescriptor(
    string ProviderId,
    string DisplayName,
    string ProviderKind,
    string AdapterVersion,
    string? ProviderVersion,
    IReadOnlyCollection<ProviderCapability> Capabilities);

public sealed record ProviderCompatibility(
    string ProviderId,
    ProviderCompatibilityState State,
    string AdapterVersion,
    string? ProviderVersion,
    string? Reason = null);

public sealed record EngineeringValue(
    string Quantity,
    decimal? Value,
    string Unit,
    DateTimeOffset TimestampUtc,
    string Quality,
    string Source,
    DateTimeOffset? RetrievedAtUtc = null,
    string? TimestampKind = null)
{
    public ProviderStructuredValue? StructuredValue { get; init; }

    /// <summary>Present on a value reduced from a history window: what the window held and how much of it the value rests on.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public HistoryProvenance? History { get; init; }

    /// <summary>The value of an enum or text quantity, when the provider declares it as one; Value and StructuredValue are then empty.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? Text { get; init; }
}

/// <summary>
/// The window a reduced history value was computed from. Covered time runs from the first usable sample to the window end,
/// because a trended value holds until the next sample. Excluded samples are those the source marked bad.
/// </summary>
public sealed record HistoryProvenance(DateTimeOffset WindowStartUtc, DateTimeOffset WindowEndUtc, int SampleCount,
    int ExcludedSampleCount, int CoveredSeconds, DateTimeOffset FirstSampleUtc, DateTimeOffset LastSampleUtc);

public sealed record ProviderStructuredValue(string SchemaId, System.Text.Json.JsonElement Data);

// Bounded inline transport for the first structured slice. Larger payloads fail closed.
public static class MeasurementPayloadLimits
{
    public const int MaximumValueBytes = 65536;
    public const int MaximumReplyBytes = 262144;
    public const int MaximumResultBytes = 524288;

    public const int MaximumTextLength = 128;

    public static bool IsValid(EngineeringValue value) =>
        (value.Value is not null ? 1 : 0) + (value.StructuredValue is not null ? 1 : 0) + (value.Text is not null ? 1 : 0) == 1 &&
        (value.Text is null || value.Text.Length is > 0 and <= MaximumTextLength && !value.Text.Any(char.IsControl)) &&
        (value.StructuredValue is null ||
         value.StructuredValue.SchemaId is { Length: > 0 and <= 128 } &&
         value.StructuredValue.Data.ValueKind != System.Text.Json.JsonValueKind.Undefined &&
         System.Text.Encoding.UTF8.GetByteCount(value.StructuredValue.Data.GetRawText()) <= MaximumValueBytes);
}

// A current read's budget is its operation's Limits.TimeoutSeconds, enforced by the Gateway and never above GatewayMaximum.
// The layers outside the Gateway cannot see the operation, so each waits the maximum plus a margin for the layer inside it.
public static class MeasurementReadBudgets
{
    public const int GatewayMaximumSeconds = 20;
    public const int LayerMarginSeconds = 3;

    public static TimeSpan ServerDeadline { get; } = TimeSpan.FromSeconds(GatewayMaximumSeconds + LayerMarginSeconds);
    public static TimeSpan WorkerDeadline { get; } = ServerDeadline + TimeSpan.FromSeconds(LayerMarginSeconds);
}

public sealed record ProviderAlarm(
    string AlarmId,
    string AssetExternalId,
    string Code,
    string Severity,
    string State,
    DateTimeOffset TimestampUtc,
    string Source);

public sealed record DiscoveredAsset(
    string ExternalId,
    string DisplayName,
    string ProviderType,
    string? ParentExternalId,
    IReadOnlyDictionary<string, string> Metadata);

public sealed record ProviderCommandRequest(
    Guid ControlActionId,
    string AssetExternalId,
    string Command,
    decimal? Value,
    string? Unit,
    string IdempotencyKey);

public sealed record ProviderCommandResult(
    Guid ControlActionId,
    string ProviderRequestId,
    string Status,
    DateTimeOffset SentAtUtc,
    string? Detail = null);

public sealed record ProviderVerificationRequest(
    Guid ControlActionId,
    string AssetExternalId,
    string Command,
    string? Quantity,
    decimal? ExpectedValue,
    string? Unit);

public sealed record ProviderVerificationResult(
    Guid ControlActionId,
    bool Verified,
    EngineeringValue? Readback,
    string? Detail = null);

public interface IProviderHealthProvider
{
    ValueTask<ProviderHealth> GetHealthAsync(
        CancellationToken cancellationToken = default);
}

public interface IProviderMetadataProvider
{
    ValueTask<ProviderDescriptor> GetDescriptorAsync(
        CancellationToken cancellationToken = default);

    ValueTask<ProviderCompatibility> GetCompatibilityAsync(
        CancellationToken cancellationToken = default);
}

public interface ICurrentDataProvider
{
    ValueTask<EngineeringValue> GetCurrentAsync(
        string assetExternalId,
        string quantity,
        CancellationToken cancellationToken = default);
}

public interface IHistoricalDataProvider
{
    ValueTask<IReadOnlyCollection<EngineeringValue>> GetHistoryAsync(
        string assetExternalId,
        string quantity,
        DateTimeOffset startUtc,
        DateTimeOffset endUtc,
        CancellationToken cancellationToken = default);
}

public interface IAlarmProvider
{
    ValueTask<IReadOnlyCollection<ProviderAlarm>> GetAlarmsAsync(
        string assetExternalId,
        DateTimeOffset? sinceUtc = null,
        CancellationToken cancellationToken = default);
}

public interface IAssetDiscoveryProvider
{
    ValueTask<IReadOnlyCollection<DiscoveredAsset>> DiscoverAssetsAsync(
        string? continuationToken = null,
        CancellationToken cancellationToken = default);
}

public interface ICalculationProvider
{
    ValueTask<IReadOnlyDictionary<string, decimal>> CalculateAsync(
        string calculation,
        IReadOnlyDictionary<string, decimal> inputs,
        CancellationToken cancellationToken = default);
}

public interface ICommandProvider
{
    ValueTask<ProviderCommandResult> ExecuteAsync(
        ProviderCommandRequest request,
        CancellationToken cancellationToken = default);
}

public interface IVerificationProvider
{
    ValueTask<ProviderVerificationResult> VerifyAsync(
        ProviderVerificationRequest request,
        CancellationToken cancellationToken = default);
}

/// <summary>Routes engineering reads to the explicitly selected provider without
/// falling back to a different data source when an identifier is unknown.</summary>
public sealed class CurrentDataProviderRouter
{
    private readonly Dictionary<string, ICurrentDataProvider> _providers;
    private readonly string _defaultProviderId;

    public CurrentDataProviderRouter(
        IEnumerable<KeyValuePair<string, ICurrentDataProvider>> providers,
        string defaultProviderId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(defaultProviderId);
        var entries = providers.ToArray();
        if (entries.Any(entry => string.IsNullOrWhiteSpace(entry.Key) || entry.Value is null))
        {
            throw new ArgumentException("Provider registrations require an identifier and adapter.", nameof(providers));
        }

        _providers = entries.ToDictionary(
            entry => entry.Key,
            entry => entry.Value,
            StringComparer.OrdinalIgnoreCase);
        if (!_providers.ContainsKey(defaultProviderId))
        {
            throw new ArgumentException("The default provider must be registered.", nameof(defaultProviderId));
        }

        _defaultProviderId = defaultProviderId;
    }

    public ValueTask<EngineeringValue> GetCurrentAsync(
        string? providerId,
        string assetExternalId,
        string quantity,
        CancellationToken cancellationToken = default)
    {
        var selectedId = string.IsNullOrWhiteSpace(providerId)
            ? _defaultProviderId
            : providerId;
        if (!_providers.TryGetValue(selectedId, out var provider))
        {
            throw new ArgumentException(
                $"Unknown current-data provider '{selectedId}'.", nameof(providerId));
        }

        return provider.GetCurrentAsync(assetExternalId, quantity, cancellationToken);
    }
}


public sealed class FactoryCurrentDataProvider(Func<ICurrentDataProvider> createProvider) : ICurrentDataProvider
{
    public ValueTask<EngineeringValue> GetCurrentAsync(
        string assetExternalId,
        string quantity,
        CancellationToken cancellationToken = default) =>
        createProvider().GetCurrentAsync(assetExternalId, quantity, cancellationToken);
}

public sealed class CircuitBreakingCurrentDataProvider : ICurrentDataProvider
{
    private readonly ICurrentDataProvider _inner;
    private readonly TimeProvider _clock;
    private readonly int _failureThreshold;
    private readonly TimeSpan _recoveryDelay;
    private readonly object _gate = new();
    private int _failures;
    private DateTimeOffset? _openUntil;
    private bool _probeInProgress;

    public CircuitBreakingCurrentDataProvider(
        ICurrentDataProvider inner,
        TimeProvider clock,
        int failureThreshold = 3,
        TimeSpan? recoveryDelay = null)
    {
        _inner = inner ?? throw new ArgumentNullException(nameof(inner));
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        _failureThreshold = failureThreshold > 0
            ? failureThreshold : throw new ArgumentOutOfRangeException(nameof(failureThreshold));
        _recoveryDelay = recoveryDelay ?? TimeSpan.FromSeconds(30);
        if (_recoveryDelay <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(recoveryDelay));
    }

    public async ValueTask<EngineeringValue> GetCurrentAsync(
        string assetExternalId,
        string quantity,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        bool isProbe = false;
        lock (_gate)
        {
            if (_openUntil is { } until)
            {
                if (_clock.GetUtcNow() < until || _probeInProgress)
                    throw new InvalidOperationException("Current-data provider circuit is open.");
                _probeInProgress = true;
                isProbe = true;
            }
        }

        try
        {
            var result = await _inner.GetCurrentAsync(assetExternalId, quantity, cancellationToken);
            lock (_gate)
            {
                // A successful ordinary request cannot close a circuit opened
                // by another concurrent request; only the recovery probe can.
                if (isProbe || _openUntil is null)
                {
                    _failures = 0;
                    _openUntil = null;
                }
                if (isProbe) _probeInProgress = false;
            }
            return result;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            lock (_gate)
            {
                if (isProbe)
                {
                    _openUntil = _clock.GetUtcNow() + _recoveryDelay;
                    _probeInProgress = false;
                }
            }
            throw;
        }
        catch
        {
            lock (_gate)
            {
                if (isProbe)
                {
                    _openUntil = _clock.GetUtcNow() + _recoveryDelay;
                    _probeInProgress = false;
                }
                else if (_openUntil is null && ++_failures >= _failureThreshold)
                {
                    _openUntil = _clock.GetUtcNow() + _recoveryDelay;
                }
            }
            throw;
        }
    }
}
