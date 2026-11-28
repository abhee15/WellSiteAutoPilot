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

    public static async Task<EngineeringValue> ReadAsync(ForeSiteSession session, string externalId, string element,
        TimeProvider clock, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(clock);
        if (externalId is not { Length: > 0 and <= 20 } ||
            !long.TryParse(externalId, NumberStyles.None, CultureInfo.InvariantCulture, out var wellId) || wellId <= 0)
            throw new ForeSiteMeasurementException("FORESITE_WELL_ID_INVALID");

        using var response = await session.GetAsync(
            $"Surveillance/Well/SetPointsParams?WellId={wellId.ToString(CultureInfo.InvariantCulture)}&dgType=SetPoints&strOrdinal=&scanOption=0",
            cancellationToken, HttpCompletionOption.ResponseHeadersRead);
        if (!response.IsSuccessStatusCode) throw new ForeSiteMeasurementException("FORESITE_SETPOINTS_READ_FAILED");
        if (response.Content.Headers.ContentLength > MaximumSourceBytes)
            throw new ForeSiteMeasurementException("FORESITE_PAYLOAD_TOO_LARGE");
        try
        {
            await response.Content.LoadIntoBufferAsync(MaximumSourceBytes, cancellationToken);
            using var document = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(cancellationToken),
                new JsonDocumentOptions { MaxDepth = 16 });
            return Select(document.RootElement, wellId, element, clock.GetUtcNow());
        }
        catch (HttpRequestException) { throw new ForeSiteMeasurementException("FORESITE_SETPOINTS_BODY_INVALID"); }
        catch (JsonException) { throw InvalidResponse(); }
    }

    private static EngineeringValue Select(JsonElement root, long wellId, string element, DateTimeOffset now)
    {
        if (root.ValueKind != JsonValueKind.Object || Text(root, "ErrorMessage") is not { } status ||
            !root.TryGetProperty("WellId", out var identity) || !identity.TryGetInt64(out var returnedWell) ||
            !root.TryGetProperty("SetPointsList", out var elements) || elements.ValueKind != JsonValueKind.Array)
            throw InvalidResponse();
        if (!string.Equals(status, "success", StringComparison.OrdinalIgnoreCase))
            throw new ForeSiteMeasurementException("FORESITE_SETPOINTS_ERROR",
                new string([.. status.Where(c => !char.IsControl(c)).Take(MaximumErrorLength)]));
        if (returnedWell != wellId) throw new ForeSiteMeasurementException("FORESITE_SETPOINT_WELL_MISMATCH");

        foreach (var item in elements.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object) throw InvalidResponse();
            if (Text(item, "ElementId") != element || item.TryGetProperty("IsHidden", out var hidden) && hidden.ValueKind == JsonValueKind.True)
                continue;
            if (!decimal.TryParse(Text(item, "Value"), NumberStyles.Float, CultureInfo.InvariantCulture, out var value))
                throw new ForeSiteMeasurementException("FORESITE_QUANTITY_UNSUPPORTED");
            if (string.IsNullOrWhiteSpace(Text(item, "UnitKey"))) throw new ForeSiteMeasurementException("FORESITE_SETPOINT_UNIT_MISSING");
            // The provider gives the configured value no timestamp or quality; it is stamped at the read and stays Uncertain.
            return new(element, value, Text(item, "UnitKey")!, now, "Uncertain", Source, now, TimestampKind);
        }
        throw new ForeSiteMeasurementException("EXECUTION_INPUT_SETPOINT_MISSING");
    }

    private static string? Text(JsonElement item, string name) =>
        item.TryGetProperty(name, out var field) && field.ValueKind == JsonValueKind.String ? field.GetString() : null;

    private static ForeSiteMeasurementException InvalidResponse() => new("FORESITE_SETPOINTS_RESPONSE_INVALID");
}
