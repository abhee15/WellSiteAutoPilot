using System.Globalization;
using System.Net;
using System.Text.Json;
using WellSiteAutoPilot.Integration.Contracts.Providers;

namespace WellSiteAutoPilot.Integration.ForeSite;

/// <summary>Reads the identity, source dates and provider status fields of a single reported test.</summary>
public sealed class ForeSiteLatestWellTestReader(ForeSiteSession session)
{
    internal const int MaximumSourceBytes = 1048576;

    public async Task<LatestWellTestResult> ReadAsync(LatestWellTestReadRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.AssetExternalId is not { Length: > 0 and <= 20 } ||
            !long.TryParse(request.AssetExternalId, NumberStyles.None, CultureInfo.InvariantCulture, out var id) || id <= 0)
            throw new ForeSiteMeasurementException("FORESITE_WELL_ID_INVALID");

        using var response = await session.GetAsync("WellTests/GetLatestWellTestData/" + id.ToString(CultureInfo.InvariantCulture),
            cancellationToken, HttpCompletionOption.ResponseHeadersRead);
        if (!response.IsSuccessStatusCode)
            throw new ForeSiteMeasurementException("FORESITE_WELL_TEST_READ_FAILED");

        WellTestRecord? test = null;
        if (response.StatusCode != HttpStatusCode.NoContent)
        {
            if (response.Content.Headers.ContentLength > MaximumSourceBytes)
                throw new ForeSiteMeasurementException("FORESITE_PAYLOAD_TOO_LARGE");

            try { await response.Content.LoadIntoBufferAsync(MaximumSourceBytes, cancellationToken); }
            catch (HttpRequestException) { throw new ForeSiteMeasurementException("FORESITE_WELL_TEST_BODY_INVALID"); }

            // ForeSite answers an empty 200 for a well that has no reported test; that is "no test", not a bad response.
            var bytes = await response.Content.ReadAsByteArrayAsync(cancellationToken);
            if (!bytes.AsSpan().IsEmpty && !IsBlank(bytes))
            {
                try
                {
                    using var document = JsonDocument.Parse(bytes, new JsonDocumentOptions { MaxDepth = 16 });
                    test = ReadRecord(document.RootElement, id);
                    if (test is { ReportedQuantityFields.Count: > 0 })
                        test = test with { Quantities = ReadQuantities(document.RootElement, test.ReportedQuantityFields, await ReadUnitsAsync(id, cancellationToken)) };
                }
                catch (JsonException) { throw InvalidResponse(); }
            }
        }

        return new(request.AssetExternalId, test, DateTimeOffset.UtcNow, "foresite:well-tests");
    }

    /// <summary>
    /// The latest test satisfying ForeSite's own base validity rule (see
    /// <see cref="AdapterReadRules.EngineeringWellTestValidCapability"/>): SPTCode is AllocatableTest or
    /// RepresentativeTest, sampled on or after the well's current production-start date, and type WellTest. Unlike
    /// <see cref="ReadAsync"/>, the provider wraps the record with its units in the same response, so no second
    /// request is needed to learn them.
    /// </summary>
    public async Task<LatestWellTestResult> ReadLatestValidAsync(LatestWellTestReadRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.AssetExternalId is not { Length: > 0 and <= 20 } ||
            !long.TryParse(request.AssetExternalId, NumberStyles.None, CultureInfo.InvariantCulture, out var id) || id <= 0)
            throw new ForeSiteMeasurementException("FORESITE_WELL_ID_INVALID");

        using var response = await session.GetAsync("WellTests/LatestValidWellTest/" + id.ToString(CultureInfo.InvariantCulture),
            cancellationToken, HttpCompletionOption.ResponseHeadersRead);
        if (!response.IsSuccessStatusCode)
            throw new ForeSiteMeasurementException("FORESITE_WELL_TEST_READ_FAILED");

        WellTestRecord? test = null;
        if (response.StatusCode != HttpStatusCode.NoContent)
        {
            if (response.Content.Headers.ContentLength > MaximumSourceBytes)
                throw new ForeSiteMeasurementException("FORESITE_PAYLOAD_TOO_LARGE");

            try { await response.Content.LoadIntoBufferAsync(MaximumSourceBytes, cancellationToken); }
            catch (HttpRequestException) { throw new ForeSiteMeasurementException("FORESITE_WELL_TEST_BODY_INVALID"); }

            var bytes = await response.Content.ReadAsByteArrayAsync(cancellationToken);
            if (!bytes.AsSpan().IsEmpty && !IsBlank(bytes))
            {
                try
                {
                    using var document = JsonDocument.Parse(bytes, new JsonDocumentOptions { MaxDepth = 16 });
                    if (document.RootElement.ValueKind != JsonValueKind.Object) throw InvalidResponse();
                    var valueElement = document.RootElement.TryGetProperty("Value", out var value) ? value : default;
                    if (valueElement.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null))
                    {
                        test = ReadRecord(valueElement, id);
                        if (test is { ReportedQuantityFields.Count: > 0 })
                        {
                            var units = document.RootElement.TryGetProperty("Units", out var block) && block.ValueKind == JsonValueKind.Object
                                ? ParseUnits(block) : new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                            test = test with { Quantities = ReadQuantities(valueElement, test.ReportedQuantityFields, units) };
                        }
                    }
                }
                catch (JsonException) { throw InvalidResponse(); }
            }
        }

        return new(request.AssetExternalId, test, DateTimeOffset.UtcNow, "foresite:well-tests-valid");
    }

    private static WellTestQuantity[] ReadQuantities(JsonElement root, IReadOnlyList<string> names, IReadOnlyDictionary<string, string> units) =>
        [.. names.Select(name => new WellTestQuantity(name, root.GetProperty(name).GetDecimal(), units.GetValueOrDefault(name)))];

    private static Dictionary<string, string> ParseUnits(JsonElement block)
    {
        var units = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var name in ForeSiteLatestWellTestContract.QuantityFields)
            if (block.TryGetProperty(name, out var unit) && unit.ValueKind == JsonValueKind.Object &&
                unit.TryGetProperty("UnitKey", out var key) && key.ValueKind == JsonValueKind.String &&
                key.GetString() is { Length: > 0 and <= 64 } text && !text.Any(char.IsControl))
                units[name] = text;
        return units;
    }

    // Units come from the same service's test listing, which pairs them with the values; a failed or unexpected answer leaves units unstated.
    private async Task<IReadOnlyDictionary<string, string>> ReadUnitsAsync(long wellId, CancellationToken cancellationToken)
    {
        var units = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using var response = await session.GetAsync("WellTests/Get/" + wellId.ToString(CultureInfo.InvariantCulture),
                cancellationToken, HttpCompletionOption.ResponseHeadersRead);
            if (!response.IsSuccessStatusCode || response.Content.Headers.ContentLength > MaximumSourceBytes) return units;
            await response.Content.LoadIntoBufferAsync(MaximumSourceBytes, cancellationToken);
            using var document = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(cancellationToken),
                new JsonDocumentOptions { MaxDepth = 16 });
            if (document.RootElement is not { ValueKind: JsonValueKind.Object } root ||
                !root.TryGetProperty("Units", out var block) || block.ValueKind != JsonValueKind.Object) return units;
            return ParseUnits(block);
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or InvalidOperationException) { }
        return units;
    }

    private static bool IsBlank(byte[] bytes)
    {
        foreach (var value in bytes)
            if (value is not (0x20 or 0x09 or 0x0A or 0x0D)) return false;
        return true;
    }

    private static WellTestRecord? ReadRecord(JsonElement root, long wellId)
    {
        if (root.ValueKind == JsonValueKind.Null) return null;
        if (root.ValueKind != JsonValueKind.Object) throw InvalidResponse();
        var fields = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var property in root.EnumerateObject())
            if (!fields.Add(property.Name)) throw InvalidResponse();

        if (!root.TryGetProperty("WellId", out var well) || well.ValueKind != JsonValueKind.Number ||
            !well.TryGetInt64(out var returnedWell) || returnedWell != wellId)
            throw new ForeSiteMeasurementException("FORESITE_WELL_TEST_IDENTITY_MISMATCH");

        if (!root.TryGetProperty("Id", out var record) || record.ValueKind != JsonValueKind.Number ||
            !record.TryGetInt64(out var testId) || testId <= 0)
            throw InvalidResponse();

        var quantities = ForeSiteLatestWellTestContract.QuantityFields.Where(name =>
            root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number &&
            value.TryGetDecimal(out _)).ToArray();

        return new(testId.ToString(CultureInfo.InvariantCulture), ReadDate("SampleDate"), ReadDate("TestEndDate"),
            ReadField("Status", allowCode: true),
            new(ReadField("SPTCode", allowCode: true), ReadField("SPTCodeDescription"),
                ReadField("ValidationStatusCode", allowCode: true), ReadField("ValidationStatus")))
        {
            ReportedQuantityFields = quantities
        };

        DateTimeOffset? ReadDate(string name)
        {
            if (ReadField(name) is not { } text) return null;
            if ((text.EndsWith('Z') || text.Length >= 25 && text[^6] is '+' or '-' && text[^3] == ':') &&
                DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) && date != default)
                return date;
            throw new ForeSiteMeasurementException("FORESITE_WELL_TEST_TIMESTAMP_INVALID");
        }

        string? ReadField(string name, bool allowCode = false)
        {
            if (!root.TryGetProperty(name, out var value) || value.ValueKind == JsonValueKind.Null) return null;
            var text = value.ValueKind switch
            {
                JsonValueKind.String => value.GetString(),
                JsonValueKind.Number when allowCode && value.TryGetInt64(out _) => value.GetRawText(),
                _ => throw InvalidResponse()
            };
            if (text is { Length: > 512 } || text?.Any(char.IsControl) == true) throw InvalidResponse();
            return text;
        }
    }

    private static ForeSiteMeasurementException InvalidResponse() => new("FORESITE_WELL_TEST_RESPONSE_INVALID");
}
