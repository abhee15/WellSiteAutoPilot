using System.Globalization;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace WellSiteAutoPilot.Integration.ForeSite;

/// <summary>
/// How the adapter finds a well's device type (the controller type): ForeSite's autonomous-control data for the well's asset
/// scope (<c>WellConfig/GetWellAutonomousControlGroupData</c>), else the well's own principal device type. Discovery and the
/// device type attribute read both resolve it here, so a module reads the same device type the imported well shows.
/// </summary>
internal static class ForeSiteDeviceTypes
{
    private static readonly JsonSerializerOptions JsonOptions =
        new(JsonSerializerDefaults.Web) { NumberHandling = JsonNumberHandling.AllowReadingFromString };

    /// <summary>The device type of each well in a successful autonomous-control reply, by well id; blank and null mean not known.</summary>
    public static async Task<Dictionary<string, string>> ParseAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(response);
        var data = await response.Content.ReadFromJsonAsync<ControlGroupData>(JsonOptions, cancellationToken);
        if (data?.Values is null || data.Values.Any(row => row is null)) throw new JsonException("Missing device rows.");
        return data.Values.Where(row => row.WellId is not null && !string.IsNullOrWhiteSpace(row.DeviceType))
            .GroupBy(row => row.WellId!.Value.ToString(CultureInfo.InvariantCulture))
            .ToDictionary(group => group.Key, group => group.First().DeviceType!, StringComparer.Ordinal);
    }

    /// <summary>The autonomous-control device type when ForeSite reports one, else the well's principal device type, else none.</summary>
    public static string? Resolve(string? controlGroupDeviceType, string? principalDeviceType) =>
        !string.IsNullOrWhiteSpace(controlGroupDeviceType) ? controlGroupDeviceType
            : !string.IsNullOrWhiteSpace(principalDeviceType) ? principalDeviceType : null;

    private sealed record ControlGroupData(ControlGroupRow[]? Values);
    private sealed record ControlGroupRow(long? WellId, string? DeviceType);
}
