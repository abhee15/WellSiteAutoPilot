using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using WellSiteAutoPilot.Integration.Contracts.Providers;

namespace WellSiteAutoPilot.Integration.ForeSite;

/// <summary>
/// Sends one primary-group setpoint to a controller through ForeSite (<c>SendSetPointsParams</c>). ForeSite answers with a
/// plain status string and nothing else: exactly "success" means it handed the command to the controller path, anything
/// else means it refused before sending. That status is the whole result; no read-back is attempted, because the time
/// from ForeSite through CygNet to a controller depends on the site's network.
/// </summary>
public sealed class ForeSiteSetpointWriter(ForeSiteSession session)
{
    public const string CommandPrefix = "SET_";
    public const string Source = "foresite:send-setpoints";

    private const int MaximumSourceBytes = 1048576;
    private const string SuccessStatus = "success";
    private const string PrimaryGroup = "SetPoints";

    /// <summary>One command per writable setpoint of the primary group.</summary>
    public static IReadOnlyList<AdapterCommandDefinition> Commands { get; } = Array.AsReadOnly([.. ForeSiteSetpointContract.Catalogue
        .Where(entry => entry.Writable && entry.Group is null)
        .Select(entry => new AdapterCommandDefinition(
            CommandPrefix + entry.ElementId, "Set " + entry.ElementId,
            $"Sends a new value for the controller setpoint {entry.ElementId} through ForeSite. ForeSite's own status is the only answer; the value is not read back.",
            entry.Quantity, entry.Unit, AdapterCommandValueKind.Number, [], AdapterCommandVerification.AcknowledgementOnly,
            null, 0, 0, 60, 120))]);

    public static string? ElementOf(string command) =>
        command.StartsWith(CommandPrefix, StringComparison.OrdinalIgnoreCase) &&
        Commands.FirstOrDefault(item => string.Equals(item.Name, command, StringComparison.OrdinalIgnoreCase)) is { } found
            ? found.Name[CommandPrefix.Length..]
            : null;

    public async Task<GatewayCommandResponse> SendAsync(GatewayCommandRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!long.TryParse(request.ExternalId, NumberStyles.None, CultureInfo.InvariantCulture, out var wellId) || wellId < 1)
            throw new ForeSiteMeasurementException("FORESITE_WELL_ID_INVALID");
        var element = ElementOf(request.Command) ?? throw new ForeSiteMeasurementException("FORESITE_COMMAND_UNKNOWN");

        var group = await ReadGroupAsync(wellId, cancellationToken);
        if (group is null || !string.Equals(Text(group, "ErrorMessage"), SuccessStatus, StringComparison.OrdinalIgnoreCase))
            return Rejected("FORESITE_SETPOINT_GROUP_UNAVAILABLE");
        if (group["IsWritable"]?.GetValueKind() == JsonValueKind.False) return Rejected("FORESITE_SETPOINT_READ_ONLY");

        var target = (group["SetPointsList"] as JsonArray)?.OfType<JsonObject>()
            .FirstOrDefault(item => string.Equals(Text(item, "ElementId"), element, StringComparison.OrdinalIgnoreCase));
        if (target is null) return Rejected("FORESITE_SETPOINT_NOT_FOUND");
        if (target["IsReadOnly"]?.GetValueKind() == JsonValueKind.True) return Rejected("FORESITE_SETPOINT_READ_ONLY");
        var unit = Text(target, "UnitKey");
        if (!string.IsNullOrWhiteSpace(request.Unit) && !string.IsNullOrWhiteSpace(unit) &&
            !string.Equals(request.Unit, unit, StringComparison.OrdinalIgnoreCase))
            return Rejected("FORESITE_SETPOINT_UNIT_MISMATCH");

        // The command takes every element of the group, so the others go back exactly as ForeSite gave them.
        target["Value"] = request.Value.ToString(CultureInfo.InvariantCulture);
        group["SendOnlyEditedValue"] = false;

        using var response = await session.PostAsync("Surveillance/SendSetPointsParams/false", group, cancellationToken);
        if (!response.IsSuccessStatusCode) throw new ForeSiteMeasurementException("FORESITE_COMMAND_RESULT_UNKNOWN");
        var status = StatusOf(await response.Content.ReadAsStringAsync(cancellationToken));
        return string.Equals(status, SuccessStatus, StringComparison.OrdinalIgnoreCase)
            ? new(GatewayCommandOutcome.Sent, null, $"foresite:{wellId}:{element}")
            : Rejected(CodeOf(status));
    }

    // ForeSite words its refusals as sentences. Only a short code leaves the adapter; the sentence stays in ForeSite's log.
    public static string CodeOf(string? status) => status switch
    {
        null or "" => "FORESITE_COMMAND_REFUSED",
        _ when status.StartsWith("Out-of-range", StringComparison.OrdinalIgnoreCase) => "FORESITE_VALUE_OUT_OF_RANGE",
        _ when status.Contains("permission", StringComparison.OrdinalIgnoreCase) ||
               status.Contains("Access level", StringComparison.OrdinalIgnoreCase) => "FORESITE_NOT_PERMITTED",
        _ when status.Contains("not configured", StringComparison.OrdinalIgnoreCase) => "FORESITE_COMMAND_NOT_CONFIGURED",
        _ when status.Contains("out of service", StringComparison.OrdinalIgnoreCase) || status.Contains("OutOfService", StringComparison.OrdinalIgnoreCase) => "FORESITE_CONTROLLER_PATH_DOWN",
        _ => "FORESITE_COMMAND_REFUSED"
    };

    // The answer is a JSON string ("success") on the wire; tolerate a bare one.
    public static string? StatusOf(string body)
    {
        var text = body.Trim();
        if (text.StartsWith('"'))
        {
            try { return JsonSerializer.Deserialize<string>(text)?.Trim(); }
            catch (JsonException) { return null; }
        }
        return text;
    }

    private async Task<JsonObject?> ReadGroupAsync(long wellId, CancellationToken cancellationToken)
    {
        using var response = await session.GetAsync(
            $"Surveillance/Well/AllSetPointParams?WellId={wellId.ToString(CultureInfo.InvariantCulture)}&scanOption=0",
            cancellationToken, HttpCompletionOption.ResponseHeadersRead);
        if (!response.IsSuccessStatusCode) throw new ForeSiteMeasurementException("FORESITE_SETPOINT_READ_FAILED");
        if (response.Content.Headers.ContentLength > MaximumSourceBytes) throw new ForeSiteMeasurementException("FORESITE_PAYLOAD_TOO_LARGE");
        await response.Content.LoadIntoBufferAsync(MaximumSourceBytes, cancellationToken);
        try
        {
            var groups = JsonNode.Parse(await response.Content.ReadAsStringAsync(cancellationToken), documentOptions: new() { MaxDepth = 16 }) as JsonArray;
            return groups?.OfType<JsonObject>().FirstOrDefault(item =>
                string.Equals(Text(item, "DataGroupType"), PrimaryGroup, StringComparison.Ordinal));
        }
        catch (JsonException) { throw new ForeSiteMeasurementException("FORESITE_SETPOINT_BODY_INVALID"); }
    }

    private static GatewayCommandResponse Rejected(string code) => new(GatewayCommandOutcome.Rejected, code, null);

    private static string? Text(JsonObject node, string name) =>
        node[name] is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;
}
