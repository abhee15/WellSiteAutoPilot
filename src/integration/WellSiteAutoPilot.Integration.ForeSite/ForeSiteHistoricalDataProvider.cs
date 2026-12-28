using System.Globalization;
using System.Text.Json;
using WellSiteAutoPilot.Integration.Contracts.Providers;

namespace WellSiteAutoPilot.Integration.ForeSite;

/// <summary>Selectively reconciled from the time-range POC. Uses the existing authenticated session.</summary>
public sealed class ForeSiteHistoricalDataProvider(ForeSiteSession session) : IBoundedHistoricalDataProvider
{
    public async ValueTask<HistoricalReadResult> ReadHistoryAsync(HistoricalReadRequest request, CancellationToken cancellationToken = default)
    {
        HistoricalReadLimits.Validate(request);
        cancellationToken.ThrowIfCancellationRequested();
        // Keep the whole-second route format established by the time-range POC. Refuse unsupported
        // precision rather than silently rounding requested bounds or guessing a new ForeSite route format.
        if (request.StartUtc.Ticks % TimeSpan.TicksPerSecond != 0 || request.EndUtc.Ticks % TimeSpan.TicksPerSecond != 0)
            throw new ForeSiteMeasurementException("FORESITE_HISTORY_PRECISION_UNSUPPORTED");
        if (!long.TryParse(request.AssetExternalId, NumberStyles.None, CultureInfo.InvariantCulture, out var wellId) || wellId <= 0)
            throw new ForeSiteMeasurementException("FORESITE_WELL_ID_INVALID");
        // "SPM" is the name the first history operation used for CurrentSPM; modules written against it keep working.
        var catalogued = ForeSiteSurveillanceCatalogue.Find(request.Quantity == "SPM" ? "CurrentSPM" : request.Quantity)
            ?? throw new ForeSiteMeasurementException("FORESITE_QUANTITY_UNSUPPORTED");
        var sourceQuantity = catalogued.Field;
        static string Iso(DateTimeOffset time) => time.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);
        using var response = await session.PostAsync(
            $"Surveillance/CygNetTrends/{wellId}/{Iso(request.StartUtc)}/{Iso(request.EndUtc)}", new[] { sourceQuantity }, cancellationToken, HttpCompletionOption.ResponseHeadersRead);
        if (!response.IsSuccessStatusCode) throw new ForeSiteMeasurementException("FORESITE_READ_FAILED");
        try
        {
            // Bound the stream before parsing, including chunked responses without a Content-Length.
            if (response.Content.Headers.ContentLength > HistoricalReadLimits.MaximumSourceBytes)
                throw new ForeSiteMeasurementException("FORESITE_PAYLOAD_TOO_LARGE");
            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            using var body = new MemoryStream();
            var buffer = new byte[8192];
            int count;
            while ((count = await stream.ReadAsync(buffer, cancellationToken)) != 0)
            {
                if (body.Length + count > HistoricalReadLimits.MaximumSourceBytes)
                    throw new ForeSiteMeasurementException("FORESITE_PAYLOAD_TOO_LARGE");
                body.Write(buffer, 0, count);
            }
            var bytes = body.ToArray();
            using var document = JsonDocument.Parse(bytes, new JsonDocumentOptions { MaxDepth = 16 });
            var root = document.RootElement;
            RejectDuplicates(root);
            if (root.ValueKind != JsonValueKind.Array || root.GetArrayLength() != 1)
                throw new ForeSiteMeasurementException("FORESITE_RESPONSE_INVALID");
            var item = root[0];
            if (item.ValueKind == JsonValueKind.Object && Text(item, "ErrorMessage") is { } absent &&
                absent.StartsWith("No trend data", StringComparison.OrdinalIgnoreCase))
                // The point is not trended for this well. That is an empty series, not a provider failure.
                return new HistoricalReadResult(request.Quantity, "foresite:trends", Text(item, "PointUDC"), "Raw",
                    request.StartUtc.ToUniversalTime(), request.EndUtc.ToUniversalTime(), [], false, ["NO_TREND_DATA"]);
            if (item.ValueKind != JsonValueKind.Object || Text(item, "ErrorMessage") is not { } status)
                throw new ForeSiteMeasurementException("FORESITE_TREND_FAILED");
            if (!string.Equals(status, "Success", StringComparison.OrdinalIgnoreCase))
                throw ForeSiteMeasurementException.Reported("FORESITE_TREND_FAILED", status);
            var reported = Text(item, "Units");
            if (reported is { Length: > 64 }) throw new ForeSiteMeasurementException("FORESITE_UNIT_MISSING");
            var (unit, scale) = ReconcileUnit(catalogued, reported);
            if (!item.TryGetProperty("PointValues", out var points) || points.ValueKind != JsonValueKind.Array)
                throw new ForeSiteMeasurementException("FORESITE_RESPONSE_INVALID");
            var samples = new List<EngineeringValue>();
            var retrieved = DateTimeOffset.UtcNow;
            foreach (var point in points.EnumerateArray())
            {
                cancellationToken.ThrowIfCancellationRequested();
                var stamp = point.ValueKind == JsonValueKind.Object ? Text(point, "Timestamp") : null;
                if (stamp is null || !(stamp.EndsWith('Z') || stamp.Length >= 25 && stamp[^6] is '+' or '-' && stamp[^3] == ':') ||
                    !DateTimeOffset.TryParse(stamp, CultureInfo.InvariantCulture, DateTimeStyles.None, out var time))
                    throw new ForeSiteMeasurementException("FORESITE_TIMESTAMP_INVALID");
                if (!point.TryGetProperty("Value", out var number) || number.ValueKind != JsonValueKind.Number || !number.TryGetDecimal(out var value))
                    throw new ForeSiteMeasurementException("FORESITE_MEASUREMENT_INVALID");
                if (time < request.StartUtc || time >= request.EndUtc) continue;
                // The recorded trend contract has no quality field. Do not invent Good.
                samples.Add(new(request.Quantity, value * scale, unit, time.ToUniversalTime(), "Unknown", "foresite:trends", retrieved, "HistorianSample"));
            }
            var ordered = samples.OrderBy(sample => sample.TimestampUtc).ToArray();
            var (page, next) = Page(ordered, request.MaximumSamples);
            var truncated = page.Length < ordered.Length;
            var result = new HistoricalReadResult(request.Quantity, "foresite:trends", Text(item, "PointUDC"), "Raw",
                request.StartUtc.ToUniversalTime(), request.EndUtc.ToUniversalTime(), page, truncated,
                truncated ? ["SOURCE_QUALITY_UNAVAILABLE", "SAMPLE_LIMIT_REACHED"] : ["SOURCE_QUALITY_UNAVAILABLE"], next);
            if (JsonSerializer.SerializeToUtf8Bytes(result).Length > MeasurementPayloadLimits.MaximumReplyBytes)
                throw new ForeSiteMeasurementException("FORESITE_PAYLOAD_TOO_LARGE");
            return result;
        }
        catch (JsonException) { throw new ForeSiteMeasurementException("FORESITE_RESPONSE_INVALID"); }
    }

    public async ValueTask<IReadOnlyCollection<EngineeringValue>> GetHistoryAsync(string assetExternalId, string quantity,
        DateTimeOffset startUtc, DateTimeOffset endUtc, CancellationToken cancellationToken = default)
    {
        var result = await ReadHistoryAsync(new(assetExternalId, quantity, startUtc, endUtc), cancellationToken);
        if (result.Truncated) throw new ForeSiteMeasurementException("FORESITE_HISTORY_TRUNCATED");
        return result.Samples;
    }

    /// <summary>
    /// The trend reports its own unit, which must be the catalogue's so a history reads like the current value.
    /// Observed on live wells: elapsed times trend in hours and counts carry no unit; anything else that differs is refused.
    /// </summary>
    private static (string Unit, decimal Scale) ReconcileUnit(ForeSiteSurveillanceQuantity catalogued, string? reported)
    {
        if (string.IsNullOrWhiteSpace(reported))
            return catalogued.Unit == ForeSiteSurveillanceQuantity.CountUnit
                ? (catalogued.Unit, 1m) : throw new ForeSiteMeasurementException("FORESITE_UNIT_MISSING");
        if (reported == catalogued.Unit) return (reported, 1m);
        if (reported == "h" && catalogued.Unit == "s") return ("s", 3600m);
        throw new ForeSiteMeasurementException("FORESITE_UNIT_MISMATCH");
    }

    /// <summary>
    /// The route takes whole-second bounds, so a page ends before the first whole second that no kept sample shares.
    /// The next page starts there and neither repeats nor skips a sample.
    /// </summary>
    private static (EngineeringValue[] Page, DateTimeOffset? NextStartUtc) Page(EngineeringValue[] ordered, int limit)
    {
        if (ordered.Length <= limit) return (ordered, null);
        for (var cut = limit; cut > 0; cut--)
        {
            var ticks = ordered[cut].TimestampUtc.UtcTicks;
            var next = new DateTimeOffset(ticks - ticks % TimeSpan.TicksPerSecond, TimeSpan.Zero);
            if (next > ordered[cut - 1].TimestampUtc) return (ordered[..cut], next);
        }
        return (ordered[..limit], null);
    }

    private static void RejectDuplicates(JsonElement value)
    {
        if (value.ValueKind == JsonValueKind.Object)
        {
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var property in value.EnumerateObject())
            {
                if (!names.Add(property.Name)) throw new ForeSiteMeasurementException("FORESITE_RESPONSE_INVALID");
                RejectDuplicates(property.Value);
            }
        }
        else if (value.ValueKind == JsonValueKind.Array)
            foreach (var item in value.EnumerateArray()) RejectDuplicates(item);
    }

    private static string? Text(JsonElement item, string name) =>
        item.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
}
