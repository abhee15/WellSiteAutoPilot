using WellSiteAutoPilot.Integration.Contracts.Providers;

namespace WellSiteAutoPilot.Application.Connections;

/// <summary>The last time someone tried a connection. Only meaningful for the revision that was tried.</summary>
public sealed record ConnectionTestRecord(
    string Outcome, string Message, string? ActingAs, DateTimeOffset TestedAtUtc, int TestedRevision,
    string Source = ConnectionTestSources.Manual);

/// <summary>Who ran a test: a person, or the connection monitor on its schedule.</summary>
public static class ConnectionTestSources
{
    public const string Manual = "manual";
    public const string Scheduled = "scheduled";
}

/// <summary>The named system actor the connection monitor writes audit events as. It holds no grants.</summary>
public static class ConnectionMonitorActor
{
    public const string Identity = "system:connection-monitor";
}

/// <summary>
/// A named, saved way to reach one outside system. The settings are opaque to the Server: the adapter declared
/// what they mean and the Gateway judged them. <c>HasImports</c> is true once any Asset was imported from the
/// connection; its required settings can then no longer change.
/// </summary>
public sealed record ConnectionRecord(
    Guid Id,
    string Name,
    string AdapterKey,
    int SettingsVersion,
    IReadOnlyDictionary<string, string> Settings,
    bool IsEnabled,
    int Revision,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset UpdatedAtUtc,
    ConnectionTestRecord? LastTest,
    bool HasImports = false);

public sealed record CreateConnectionCommand(
    string Name, string AdapterKey, IReadOnlyDictionary<string, string?>? Settings);

public sealed record UpdateConnectionCommand(
    int ExpectedRevision, string Name, IReadOnlyDictionary<string, string?>? Settings);

public static class ConnectionFailureCodes
{
    public const string NameConflict = "CONNECTION_NAME_CONFLICT";
    public const string StaleRevision = "CONNECTION_REVISION_STALE";
    public const string NotFound = "CONNECTION_NOT_FOUND";
    public const string SettingsInvalid = "CONNECTION_SETTINGS_INVALID";
    public const string AdapterUnknown = "CONNECTION_ADAPTER_UNKNOWN";
    public const string Disabled = "CONNECTION_DISABLED";
    public const string DiscoveryUnsupported = "CONNECTION_DISCOVERY_UNSUPPORTED";
    public const string DiscoveryTooLarge = "CONNECTION_DISCOVERY_TOO_LARGE";
    public const string DiscoveryIncomplete = "CONNECTION_DISCOVERY_INCOMPLETE";
    public const string ImportLevelsInvalid = "CONNECTION_IMPORT_LEVELS_INVALID";
    public const string HasImports = "CONNECTION_HAS_IMPORTS";
    public const string SourceLocked = "CONNECTION_SOURCE_LOCKED";
    public const string ImportPlanChanged = "CONNECTION_IMPORT_PLAN_CHANGED";
    public const string ImportNotAllowed = "CONNECTION_IMPORT_NOT_ALLOWED";
    public const string ImportNeedsAllAssets = "CONNECTION_IMPORT_NEEDS_ALL_ASSETS";
    public const string ImportTooLarge = "CONNECTION_IMPORT_TOO_LARGE";
    public const string SnapshotExpired = "CONNECTION_SNAPSHOT_EXPIRED";
}

/// <summary>What the Server asks of the Gateway about adapters. The Gateway is authoritative; the Server stays provider-neutral.</summary>
public interface IGatewayAdapters
{
    Task<IReadOnlyList<AdapterDescriptor>> ListAsync(CancellationToken cancellationToken = default);

    /// <summary>Null when the Gateway does not know the adapter.</summary>
    Task<IReadOnlyList<AdapterSettingProblem>?> ValidateAsync(
        string adapterKey, IReadOnlyDictionary<string, string?> settings, CancellationToken cancellationToken = default);

    /// <summary>Null when the Gateway does not know the adapter.</summary>
    Task<AdapterTestResult?> TestAsync(
        string adapterKey, IReadOnlyDictionary<string, string?> settings, CancellationToken cancellationToken = default);

    /// <summary>Null when the Gateway does not know the adapter or it cannot discover.</summary>
    Task<DiscoveryResult?> DiscoverAsync(
        string adapterKey, IReadOnlyDictionary<string, string?> settings, CancellationToken cancellationToken = default);
}

/// <summary>Values the Gateway's host can offer for a connection setting.</summary>
public interface IGatewaySettingSuggestions
{
    /// <summary>Null when the Gateway does not know the adapter or offers no values for that setting.</summary>
    Task<IReadOnlyList<AdapterSettingSuggestion>?> SuggestAsync(
        string adapterKey, string fieldKey, CancellationToken cancellationToken = default);
}
