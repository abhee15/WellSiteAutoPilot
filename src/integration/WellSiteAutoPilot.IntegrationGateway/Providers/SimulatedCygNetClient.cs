using System.Net;
using System.Net.Http.Json;
using WellSiteAutoPilot.Integration.Contracts.Providers;
using WellSiteAutoPilot.Integration.CygNet.Adapter;

namespace WellSiteAutoPilot.IntegrationGateway.Providers;

/// <summary>
/// A CygNet stand-in for development and CI, where no CygNet install or licence exists. It answers the same
/// <see cref="ICygNetClient"/> seam as the real client from the provider simulator, so everything above it (settings,
/// discovery, read rules, quality handling) runs unchanged. Current values and a deterministic 30 minute history.
/// It exists only when <c>CygNet:Simulator:BaseUrl</c> is set; a deployment without that setting never uses it.
/// </summary>
public sealed class SimulatedCygNetClient(HttpClient http) : ICygNetClient, ICygNetHistoryClient, ICygNetDataGroupClient
{
    public async Task<IReadOnlyList<CygNetFacilityTag>> CheckAsync(CygNetConnection connection, CancellationToken cancellationToken) =>
        (await FacilitiesAsync(connection, cancellationToken)).Select(item => item.Tag).Take(3).ToArray();

    public async Task<CygNetFacilityList> ListFacilitiesAsync(CygNetConnection connection, CancellationToken cancellationToken) =>
        new(await FacilitiesAsync(connection, cancellationToken));

    public async Task<EngineeringValue> ReadCurrentAsync(
        CygNetConnection connection, CygNetFacilityTag facility, string quantity, CancellationToken cancellationToken)
    {
        using var response = await Send(
            $"/cygnet/sim/facilities/{Uri.EscapeDataString(facility.Id)}/current/{Uri.EscapeDataString(quantity)}", cancellationToken);
        if (response.StatusCode == HttpStatusCode.NotFound)
            throw new CygNetReadException("CYGNET_POINT_NOT_FOUND", "CygNet has no such point for this facility.");
        if (!response.IsSuccessStatusCode) throw Unavailable();
        var value = await response.Content.ReadFromJsonAsync<EngineeringValue>(cancellationToken) ?? throw Unavailable();
        return value with { Source = "cygnet:simulator:" + facility.Id, RetrievedAtUtc = DateTimeOffset.UtcNow };
    }

    public async Task<HistoricalReadResult> ReadHistoryAsync(CygNetConnection connection, CygNetFacilityTag facility,
        HistoricalReadRequest request, CancellationToken cancellationToken)
    {
        var query = $"startUtc={Uri.EscapeDataString(request.StartUtc.ToString("O", System.Globalization.CultureInfo.InvariantCulture))}" +
            $"&endUtc={Uri.EscapeDataString(request.EndUtc.ToString("O", System.Globalization.CultureInfo.InvariantCulture))}&max={request.MaximumSamples}";
        using var response = await Send(
            $"/cygnet/sim/facilities/{Uri.EscapeDataString(facility.Id)}/history/{Uri.EscapeDataString(request.Quantity)}?{query}", cancellationToken);
        if (response.StatusCode == HttpStatusCode.NotFound)
            throw new CygNetReadException("CYGNET_POINT_NOT_FOUND", "CygNet has no such point for this facility.");
        if (!response.IsSuccessStatusCode) throw Unavailable();
        var all = await response.Content.ReadFromJsonAsync<EngineeringValue[]>(cancellationToken) ?? throw Unavailable();
        var source = "cygnet:simulator:" + facility.Id;
        var page = all.Take(request.MaximumSamples).Select(sample => sample with { Source = source, RetrievedAtUtc = DateTimeOffset.UtcNow }).ToArray();
        var truncated = all.Length > page.Length;
        return new HistoricalReadResult(request.Quantity, source, null, "Raw", request.StartUtc, request.EndUtc, page, truncated,
            [], truncated ? all[page.Length].TimestampUtc : null);
    }

    private async Task<IReadOnlyList<CygNetFacility>> FacilitiesAsync(CygNetConnection connection, CancellationToken cancellationToken)
    {
        using var response = await Send("/cygnet/sim/facilities", cancellationToken);
        if (!response.IsSuccessStatusCode) throw Unavailable();
        var ids = await response.Content.ReadFromJsonAsync<string[]>(cancellationToken) ?? throw Unavailable();
        return ids.Select(id => new CygNetFacility(new CygNetFacilityTag(connection.Site ?? "SIM", connection.Service ?? "UIS", id), "Simulated " + id, "RRL", "Rod pump")).ToArray();
    }

    // Simulated setpoint: no simulator data-group endpoint exists, so this re-uses the current-value endpoint keyed
    // by the declared element id, carrying the data-group read's own source and timestamp kind. Good enough to prove
    // the capability is wired end to end in development; it is not a model of real DDS transaction data.
    public async Task<EngineeringValue> ReadSetpointAsync(CygNetConnection connection, CygNetFacilityTag facility,
        SetpointQuantity target, CancellationToken cancellationToken)
    {
        using var response = await Send(
            $"/cygnet/sim/facilities/{Uri.EscapeDataString(facility.Id)}/current/{Uri.EscapeDataString(target.ElementId)}", cancellationToken);
        if (response.StatusCode == HttpStatusCode.NotFound)
            throw new CygNetReadException("CYGNET_SETPOINT_DEVICE_NOT_FOUND", "CygNet has no such element for this facility.");
        if (!response.IsSuccessStatusCode) throw Unavailable();
        var value = await response.Content.ReadFromJsonAsync<EngineeringValue>(cancellationToken) ?? throw Unavailable();
        return value with { Source = CygNetDataGroupSetpoint.Source, TimestampKind = CygNetDataGroupSetpoint.TimestampKind, RetrievedAtUtc = DateTimeOffset.UtcNow };
    }

    private async Task<HttpResponseMessage> Send(string path, CancellationToken cancellationToken)
    {
        try
        {
            return await http.GetAsync(path, cancellationToken);
        }
        catch (HttpRequestException)
        {
            throw Unavailable();
        }
    }

    private static CygNetUnavailableException Unavailable() => new("The simulated CygNet is not available.");
}
