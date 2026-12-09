using System.Globalization;
using System.Text.Json;
using WellSiteAutoPilot.Integration.Contracts.Providers;

namespace WellSiteAutoPilot.Integration.ForeSite;

/// <summary>One numeric controller setpoint's configured value, read without a controller scan and timed at the read.</summary>
public static class ForeSiteSetpointValue
{
    public const string Source = "foresite:setpoints";
    public const string TimestampKind = "RetrievalTime";

    private const int MaximumSourceBytes = 1048576;
    private const int MaximumErrorLength = 200;

    public static Task<EngineeringValue> ReadAsync(ForeSiteSession session, string externalId, string element,
        TimeProvider clock, CancellationToken cancellationToken) =>
        ReadAsync(session, externalId, element, null, clock, cancellationToken);

    /// <summary>
    /// Reads one catalogued setpoint. A quantity in another group is read from the saved setpoints of every group and taken
    /// from the group of that name. An enum setpoint must be one of its declared values.
    /// </summary>
    public static async Task<EngineeringValue> ReadAsync(ForeSiteSession session, string externalId, string quantity,
        ForeSiteSetpointEntry? catalogued, TimeProvider clock, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(clock);
        if (externalId is not { Length: > 0 and <= 20 } ||
            !long.TryParse(externalId, NumberStyles.None, CultureInfo.InvariantCulture, out var wellId) || wellId <= 0)
            throw new ForeSiteMeasurementException("FORESITE_WELL_ID_INVALID");

        var entry = catalogued ?? ForeSiteSetpointContract.Find(quantity) ??
            new ForeSiteSetpointEntry(quantity, quantity, null, null, ForeSiteSetpointContract.NumberKind, null, false, false);
        var well = wellId.ToString(CultureInfo.InvariantCulture);
        using var response = await session.GetAsync(entry.Group is null
            ? $"Surveillance/Well/SetPointsParams?WellId={well}&dgType=SetPoints&strOrdinal=&scanOption=0"
            : $"Surveillance/Well/AllSavedSetPointParams?WellId={well}&scanOption=0",
            cancellationToken, HttpCompletionOption.ResponseHeadersRead);
        if (!response.IsSuccessStatusCode) throw new ForeSiteMeasurementException("FORESITE_SETPOINTS_READ_FAILED");
        if (response.Content.Headers.ContentLength > MaximumSourceBytes)
            throw new ForeSiteMeasurementException("FORESITE_PAYLOAD_TOO_LARGE");
        try
        {
            await response.Content.LoadIntoBufferAsync(MaximumSourceBytes, cancellationToken);
            using var document = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(cancellationToken),
                new JsonDocumentOptions { MaxDepth = 16 });
            var root = document.RootElement;
            if (entry.Group is not null)
            {
                if (root.ValueKind != JsonValueKind.Array) throw InvalidResponse();
                var group = root.EnumerateArray().FirstOrDefault(item => item.ValueKind == JsonValueKind.Object &&
                    string.Equals(Text(item, "DataGroupType"), entry.Group, StringComparison.OrdinalIgnoreCase));
                if (group.ValueKind != JsonValueKind.Object) throw new ForeSiteMeasurementException("EXECUTION_INPUT_SETPOINT_MISSING");
                root = group;
            }

            return Select(root, wellId, entry, clock.GetUtcNow());
        }
        catch (HttpRequestException) { throw new ForeSiteMeasurementException("FORESITE_SETPOINTS_BODY_INVALID"); }
        catch (JsonException) { throw InvalidResponse(); }
    }

    private static EngineeringValue Select(JsonElement root, long wellId, ForeSiteSetpointEntry entry, DateTimeOffset now)
    {
        if (root.ValueKind != JsonValueKind.Object || Text(root, "ErrorMessage") is not { } status) throw InvalidResponse();
        // A failed read carries only its message: no well, no list. Report that message, not a malformed response.
        if (!string.Equals(status, "success", StringComparison.OrdinalIgnoreCase))
            throw new ForeSiteMeasurementException("FORESITE_SETPOINTS_ERROR",
                new string([.. status.Where(c => !char.IsControl(c)).Take(MaximumErrorLength)]));
        if (!root.TryGetProperty("WellId", out var identity) || !identity.TryGetInt64(out var returnedWell) ||
            !root.TryGetProperty("SetPointsList", out var elements) || elements.ValueKind != JsonValueKind.Array)
            throw InvalidResponse();
        if (returnedWell != wellId) throw new ForeSiteMeasurementException("FORESITE_SETPOINT_WELL_MISMATCH");

        foreach (var item in elements.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object) throw InvalidResponse();
            if (Text(item, "ElementId") != entry.ElementId || item.TryGetProperty("IsHidden", out var hidden) && hidden.ValueKind == JsonValueKind.True)
                continue;
            // The provider gives the configured value no timestamp or quality; it is stamped at the read and stays Uncertain.
            if (entry.Kind == ForeSiteSetpointContract.EnumKind)
                return Text(item, "Value") is { } choice && entry.Values?.Contains(choice, StringComparer.Ordinal) == true
                    ? new(entry.Quantity, null, "", now, "Uncertain", Source, now, TimestampKind) { Text = choice }
                    : throw new ForeSiteMeasurementException("FORESITE_SETPOINT_ENUM_VALUE_UNKNOWN");
            if (!decimal.TryParse(Text(item, "Value"), NumberStyles.Float, CultureInfo.InvariantCulture, out var value))
                throw new ForeSiteMeasurementException("FORESITE_QUANTITY_UNSUPPORTED");
            var unit = string.IsNullOrWhiteSpace(Text(item, "UnitKey")) ? entry.Unit : Text(item, "UnitKey");
            if (string.IsNullOrWhiteSpace(unit)) throw new ForeSiteMeasurementException("FORESITE_SETPOINT_UNIT_MISSING");
            return new(entry.Quantity, value, unit, now, "Uncertain", Source, now, TimestampKind);
        }
        throw new ForeSiteMeasurementException("EXECUTION_INPUT_SETPOINT_MISSING");
    }

    private static string? Text(JsonElement item, string name) =>
        item.TryGetProperty(name, out var field) && field.ValueKind == JsonValueKind.String ? field.GetString() : null;

    private static ForeSiteMeasurementException InvalidResponse() => new("FORESITE_SETPOINTS_RESPONSE_INVALID");
}
