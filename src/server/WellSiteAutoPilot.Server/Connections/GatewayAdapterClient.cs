using System.Net;
using System.Text.Json;
using WellSiteAutoPilot.Application.Executions;
using WellSiteAutoPilot.Application.Logic;
using System.Net.Http.Headers;
using WellSiteAutoPilot.Application.Connections;
using WellSiteAutoPilot.Failures;
using WellSiteAutoPilot.Http.ServiceCallers;
using WellSiteAutoPilot.Integration.Contracts.Providers;

namespace WellSiteAutoPilot.Server.Connections;

/// <summary>
/// Asks the Integration Gateway about adapters, presenting the Server's own caller key. The key is read when a
/// request is made, so a Server without one still starts and only connection features report the gap.
/// </summary>
public sealed class GatewayAdapterClient(HttpClient client, IConfiguration configuration, TimeProvider? clock = null) : IGatewayAdapters, IGatewaySettingSuggestions, IExecutionMeasurementGateway, IGuidedHistoryGateway
{
    private const string Base = "api/internal/v1/adapters";

    public async Task<IReadOnlyList<AdapterDescriptor>> ListAsync(CancellationToken cancellationToken = default)
    {
        using var request = Authorized(HttpMethod.Get, Base);
        using var response = await SendAsync(request, cancellationToken);
        return await response.Content.ReadFromJsonAsync<AdapterDescriptor[]>(cancellationToken) ?? [];
    }

    public async Task<IReadOnlyList<AdapterSettingProblem>?> ValidateAsync(
        string adapterKey, IReadOnlyDictionary<string, string?> settings, CancellationToken cancellationToken = default)
    {
        using var request = Authorized(HttpMethod.Post, $"{Base}/{Uri.EscapeDataString(adapterKey)}/validate", settings);
        using var response = await SendAsync(request, cancellationToken, allowNotFound: true);
        if (response.StatusCode == HttpStatusCode.NotFound) return null;
        return (await response.Content.ReadFromJsonAsync<AdapterValidationResponse>(cancellationToken))?.Problems ?? [];
    }

    public async Task<AdapterTestResult?> TestAsync(
        string adapterKey, IReadOnlyDictionary<string, string?> settings, CancellationToken cancellationToken = default)
    {
        using var request = Authorized(HttpMethod.Post, $"{Base}/{Uri.EscapeDataString(adapterKey)}/test", settings);
        using var response = await SendAsync(request, cancellationToken, allowNotFound: true);
        return response.StatusCode == HttpStatusCode.NotFound
            ? null
            : await response.Content.ReadFromJsonAsync<AdapterTestResult>(cancellationToken);
    }

    public async Task<DiscoveryResult?> DiscoverAsync(
        string adapterKey, IReadOnlyDictionary<string, string?> settings, CancellationToken cancellationToken = default)
    {
        using var request = Authorized(HttpMethod.Post, $"{Base}/{Uri.EscapeDataString(adapterKey)}/discover", settings);
        using var response = await SendAsync(request, cancellationToken, allowNotFound: true);
        return response.StatusCode == HttpStatusCode.NotFound
            ? null
            : await response.Content.ReadFromJsonAsync<DiscoveryResult>(cancellationToken);
    }

    public async Task<IReadOnlyList<AdapterSettingSuggestion>?> SuggestAsync(
        string adapterKey, string fieldKey, CancellationToken cancellationToken = default)
    {
        using var request = Authorized(HttpMethod.Get, $"{Base}/{Uri.EscapeDataString(adapterKey)}/settings/{Uri.EscapeDataString(fieldKey)}/suggestions");
        using var response = await SendAsync(request, cancellationToken, allowNotFound: true);
        return response.StatusCode == HttpStatusCode.NotFound
            ? null
            : await response.Content.ReadFromJsonAsync<AdapterSettingSuggestion[]>(cancellationToken) ?? [];
    }

    public async Task<EngineeringValue> GetCurrentAsync(AuthorizedExecutionRead read, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(read);
        if (read.Aggregation is not null) return await GetWindowAsync(read, cancellationToken);
        using var request = Authorized(HttpMethod.Post, $"{Base}/{Uri.EscapeDataString(read.AdapterKey)}/current");
        request.Content = JsonContent.Create(new ConnectionMeasurementRequest(read.ConnectionId, read.ConnectionRevision,
            Settings(read), read.ExternalId, read.Quantity, read.Capability, read.Unit));
        return await SendReadAsync<EngineeringValue>(request, cancellationToken);
    }

    // The window is reduced here, at the Server edge, so the worker still receives one validated number per input.
    // It ends at the run's pinned as-of instant, so a retry or replay reads the same window.
    private async Task<EngineeringValue> GetWindowAsync(AuthorizedExecutionRead read, CancellationToken cancellationToken)
    {
        if (read.WindowMinutes is not { } minutes || read.AsOfUtc is not { } asOf ||
            !HistoryAggregation.IsValidDeclaration(minutes, read.Aggregation, read.MinimumSamples, read.MinimumCoveragePercent, null, read.Where))
            throw ReadFailure("EXECUTION_READ_PLAN_INVALID");
        var (start, end) = HistoryAggregation.Window(asOf, minutes);
        var window = await HistoryPaging.ReadAsync(new HistoricalReadRequest(read.ExternalId, read.Quantity, start, end, Unit: read.Unit), async page =>
        {
            using var request = Authorized(HttpMethod.Post, $"{Base}/{Uri.EscapeDataString(read.AdapterKey)}/history");
            request.Content = JsonContent.Create(new ConnectionHistoryRequest(read.ConnectionId, read.ConnectionRevision,
                Settings(read), page));
            var result = await SendReadAsync<HistoricalReadResult>(request, cancellationToken);
            if (result.Quantity != read.Quantity || result.StartUtc != page.StartUtc || result.EndUtc != end ||
                result.Samples.Any(sample => sample.TimestampUtc < page.StartUtc || sample.TimestampUtc >= end))
                throw ReadFailure("EXECUTION_READ_GATEWAY_INVALID");
            return result;
        });
        return HistoryAggregation.Reduce(window, read.Quantity, read.Aggregation!, (clock ?? TimeProvider.System).GetUtcNow(),
            read.MinimumSamples, read.MinimumCoveragePercent, read.Where);
    }

    private static Dictionary<string, string?> Settings(AuthorizedExecutionRead read) =>
        read.Settings.ToDictionary(item => item.Key, item => item.Value, StringComparer.Ordinal);

    private async Task<T> SendReadAsync<T>(HttpRequestMessage request, CancellationToken cancellationToken) where T : class
    {
        using var response = await SendAsync(request, cancellationToken, allowErrorResponse: true);
        try
        {
            if (!response.IsSuccessStatusCode)
            {
                // Keep upstream body text and connection settings within the Server/Gateway boundary. Only the stable code and
                // the provider-reported message (normalized again here, ADR-014) cross it; the problem's detail does not.
                var problem = await response.Content.ReadFromJsonAsync<WellSiteAutoPilot.Http.WellSiteProblemDetails>(cancellationToken);
                var code = problem?.Code;
                var typed = code is { Length: > 0 and <= 128 } && char.IsAsciiLetterUpper(code[0]) &&
                    code.All(c => char.IsAsciiLetterUpper(c) || char.IsAsciiDigit(c) || c == '_');
                throw ReadFailure(typed ? code! : "EXECUTION_READ_GATEWAY_FAILED", typed ? problem!.ProviderMessage : null);
            }
            return await response.Content.ReadFromJsonAsync<T>(cancellationToken)
                ?? throw ReadFailure("EXECUTION_READ_GATEWAY_INVALID");
        }
        catch (JsonException)
        {
            // A proxy/login page or malformed Gateway payload is not an invalid read-plan reference.
            throw ReadFailure(response.IsSuccessStatusCode ? "EXECUTION_READ_GATEWAY_INVALID" : "EXECUTION_READ_GATEWAY_FAILED");
        }
    }
    public Task<HistoricalReadResult> ReadAsync(ConnectionRecord connection, AdapterOperationDescriptor operation,
        HistoricalReadRequest read, CancellationToken cancellationToken = default) =>
        ReadRegisteredAsync<HistoricalReadRequest, HistoricalReadResult>(connection, operation, read.AssetExternalId, read,
            "GUIDED_HISTORY_RESPONSE_INVALID", cancellationToken);

    public Task<ForeSiteDailyAverageResult> ReadProductionDaysAsync(ConnectionRecord connection, AdapterOperationDescriptor operation,
        ForeSiteDailyAverageRequest read, CancellationToken cancellationToken = default) =>
        ReadRegisteredAsync<ForeSiteDailyAverageRequest, ForeSiteDailyAverageResult>(connection, operation, read.AssetExternalId,
            read, "GUIDED_PRODUCTION_DAYS_RESPONSE_INVALID", cancellationToken);

    public Task<LatestWellTestResult> ReadLatestWellTestAsync(ConnectionRecord connection, AdapterOperationDescriptor operation,
        LatestWellTestReadRequest read, CancellationToken cancellationToken = default) =>
        ReadRegisteredAsync<LatestWellTestReadRequest, LatestWellTestResult>(connection, operation, read.AssetExternalId, read,
            "GUIDED_WELL_TEST_RESPONSE_INVALID", cancellationToken);

    public Task<AdapterPointCatalogResult> ReadPointCatalogAsync(ConnectionRecord connection, AdapterOperationDescriptor operation,
        AdapterPointCatalogRequest read, CancellationToken cancellationToken = default) =>
        ReadRegisteredAsync<AdapterPointCatalogRequest, AdapterPointCatalogResult>(connection, operation, read.AssetExternalId, read,
            "GUIDED_POINT_CATALOG_RESPONSE_INVALID", cancellationToken);

    public async Task<ForeSiteApplicableQuantitiesResult?> ReadApplicableQuantitiesAsync(ConnectionRecord connection,
        AdapterOperationDescriptor operation, string externalId, CancellationToken cancellationToken = default)
    {
        using var request = Authorized(HttpMethod.Post, $"{Base}/{Uri.EscapeDataString(connection.AdapterKey)}/reads/{Uri.EscapeDataString(operation.Key)}");
        request.Content = JsonContent.Create(new AdapterReadInvocation<ForeSiteApplicableQuantitiesRequest>(connection.Id, connection.Revision,
            connection.Settings.ToDictionary(item => item.Key, item => (string?)item.Value, StringComparer.Ordinal),
            operation.ResourceKind!, externalId, operation.ContractVersion, new(externalId)));
        using var response = await SendAsync(request, cancellationToken, allowNotFound: true);
        if (response.StatusCode == HttpStatusCode.NotFound) return null;
        try
        {
            return await response.Content.ReadFromJsonAsync<ForeSiteApplicableQuantitiesResult>(cancellationToken)
                ?? throw ReadFailure("GUIDED_APPLICABLE_QUANTITIES_RESPONSE_INVALID");
        }
        catch (JsonException)
        {
            throw ReadFailure("GUIDED_APPLICABLE_QUANTITIES_RESPONSE_INVALID");
        }
    }

    public async Task<AdapterCurrentSnapshot?> ReadCurrentSnapshotAsync(ConnectionRecord connection, string externalId,
        string resourceKind, IReadOnlyList<string> quantities, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        using var request = Authorized(HttpMethod.Post, $"{Base}/{Uri.EscapeDataString(connection.AdapterKey)}/current-snapshot");
        request.Content = JsonContent.Create(new AdapterCurrentSnapshotRequest(connection.Id, connection.Revision,
            connection.Settings.ToDictionary(item => item.Key, item => (string?)item.Value, StringComparer.Ordinal),
            externalId, resourceKind, quantities));
        using var response = await SendAsync(request, cancellationToken, allowNotFound: true);
        if (response.StatusCode == HttpStatusCode.NotFound) return null;
        try
        {
            return await response.Content.ReadFromJsonAsync<AdapterCurrentSnapshot>(cancellationToken)
                ?? throw ReadFailure("GUIDED_CURRENT_SNAPSHOT_RESPONSE_INVALID");
        }
        catch (JsonException)
        {
            throw ReadFailure("GUIDED_CURRENT_SNAPSHOT_RESPONSE_INVALID");
        }
    }

    private async Task<TResult> ReadRegisteredAsync<TRequest, TResult>(ConnectionRecord connection, AdapterOperationDescriptor operation,
        string externalId, TRequest read, string invalidResponseCode, CancellationToken cancellationToken) where TResult : class
    {
        using var request = Authorized(HttpMethod.Post, $"{Base}/{Uri.EscapeDataString(connection.AdapterKey)}/reads/{Uri.EscapeDataString(operation.Key)}");
        request.Content = JsonContent.Create(new AdapterReadInvocation<TRequest>(connection.Id, connection.Revision,
            connection.Settings.ToDictionary(item => item.Key, item => (string?)item.Value, StringComparer.Ordinal),
            operation.ResourceKind!, externalId, operation.ContractVersion, read));
        using var response = await SendAsync(request, cancellationToken);
        try
        {
            return await response.Content.ReadFromJsonAsync<TResult>(cancellationToken)
                ?? throw ReadFailure(invalidResponseCode);
        }
        catch (JsonException)
        {
            throw ReadFailure(invalidResponseCode);
        }
    }

    private static WellSiteAutoPilotException ReadFailure(string code, string? providerMessage = null) =>
        new(code, FailureKind.DependencyUnavailable, "The authorized measurement could not be acquired.")
        { ProviderMessage = providerMessage };

    private HttpRequestMessage Authorized(HttpMethod method, string path, IReadOnlyDictionary<string, string?>? settings = null)
    {
        var key = configuration[ServiceCallerClient.KeyConfigurationName];
        if (string.IsNullOrWhiteSpace(key))
            throw Unavailable("The server has no key for the integration gateway. Run the installer again.");
        var request = new HttpRequestMessage(method, path);
        request.Headers.Authorization = new AuthenticationHeaderValue(
            ServiceCaller.Scheme, ServiceCaller.Server + ":" + key.Trim());
        if (settings is not null) request.Content = JsonContent.Create(new AdapterSettingsRequest(
            settings.ToDictionary(item => item.Key, item => item.Value, StringComparer.Ordinal)));
        return request;
    }

    private async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken,
        bool allowNotFound = false, bool allowErrorResponse = false)
    {
        HttpResponseMessage response;
        try
        {
            response = await client.SendAsync(request, cancellationToken);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new WellSiteAutoPilotException(FailureCodes.DependencyTimeout, FailureKind.DependencyTimeout,
                "The integration gateway did not answer in time.", retryable: true);
        }
        catch (HttpRequestException exception)
        {
            throw new WellSiteAutoPilotException(FailureCodes.DependencyUnavailable, FailureKind.DependencyUnavailable,
                "The integration gateway could not be reached.", retryable: true, innerException: exception);
        }

        if (allowErrorResponse || response.IsSuccessStatusCode || allowNotFound && response.StatusCode == HttpStatusCode.NotFound) return response;
        var status = response.StatusCode;
        response.Dispose();
        throw Unavailable(status is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden
            ? "The integration gateway did not accept the server's key."
            : "The integration gateway could not complete the request.");
    }

    private static WellSiteAutoPilotException Unavailable(string detail) =>
        new(FailureCodes.DependencyUnavailable, FailureKind.DependencyUnavailable, detail);
}
