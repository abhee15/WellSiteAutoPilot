using System.Net;
using System.Text;
using WellSiteAutoPilot.Integration.Contracts.Providers;
using WellSiteAutoPilot.Integration.ForeSite;

internal static class WellTestChecks
{
    private const string RecordedShape = """
        {"Id":7,"WellId":101,"SampleDate":"2025-02-01T10:00:00-06:00","TestEndDate":"2025-02-01T17:00:00Z",
        "Status":null,"SPTCode":9,"SPTCodeDescription":"RejectedTest","ValidationStatusCode":0,
        "ValidationStatus":"Oil rate above acceptance limit","Oil":23,"Water":0,"Gas":null,"TotalFluid":"invalid","StrokePerMinute":1e40,"LastChangedDT":"2025-02-08T17:00:00Z"}
        """;

    public static async Task RunAsync()
    {
        using var client = NewClient(RecordedShape);
        var result = await new ForeSiteLatestWellTestReader(new ForeSiteSession(client)).ReadAsync(new("101"));
        var test = result.Test;
        if (test is null || test.Id != "7" || test.Status is not null || test.Validation.ClassificationCode != "9" ||
            test.Validation.Code != "0" || test.Validation.ClassificationDescription != "RejectedTest" ||
            test.SampleDate?.Offset != TimeSpan.FromHours(-6) || test.TestEndDate?.Hour != 17 ||
            result.AssetExternalId != "101" || result.RetrievedAtUtc <= test.TestEndDate)
            throw new InvalidOperationException("Well test metadata changed provider identity, timestamps or status semantics.");

        if (test.ReportedQuantityFields is not { } fields || !fields.SequenceEqual(["Oil", "Water"]))
            throw new InvalidOperationException("Reported quantities must retain zero and exclude null, malformed and metadata fields.");

        if (test.Quantities is not { Count: 2 } quantities || quantities[0] != new WellSiteAutoPilot.Integration.Contracts.Providers.WellTestQuantity("Oil", 23m, "bbl/d") ||
            quantities[1] != new WellSiteAutoPilot.Integration.Contracts.Providers.WellTestQuantity("Water", 0m, null))
            throw new InvalidOperationException("Quantities must carry the provider value and the stated unit, and no unit when none is stated.");

        using var empty = NewClient("null");
        if ((await new ForeSiteLatestWellTestReader(new ForeSiteSession(empty)).ReadAsync(new("101"))).Test is not null)
            throw new InvalidOperationException("Null test response must remain empty.");

        using var noBody = NewClient("");
        if ((await new ForeSiteLatestWellTestReader(new ForeSiteSession(noBody)).ReadAsync(new("101"))).Test is not null)
            throw new InvalidOperationException("An empty 200 body means no reported test, not an invalid response.");

        await Refuses(RecordedShape.Replace("\"WellId\":101", "\"WellId\":102", StringComparison.Ordinal), "FORESITE_WELL_TEST_IDENTITY_MISMATCH");
        await Refuses(RecordedShape.Replace("\"Id\":7", "\"Id\":7,\"id\":8", StringComparison.Ordinal), "FORESITE_WELL_TEST_RESPONSE_INVALID");
        await Refuses(RecordedShape.Replace("-06:00", "", StringComparison.Ordinal), "FORESITE_WELL_TEST_TIMESTAMP_INVALID");
        await Refuses("[" + RecordedShape + "]", "FORESITE_WELL_TEST_RESPONSE_INVALID");
        await Refuses(new string(' ', 1048577), "FORESITE_PAYLOAD_TOO_LARGE");
        await ValueChecksAsync();
        Console.WriteLine("ForeSite latest well test: recorded shape, independent statuses, identity, date offsets, empty test, response limits and scalar reads passed.");
    }

    private static async Task ValueChecksAsync()
    {
        var accepted = RecordedShape.Replace("\"SPTCode\":9", "\"SPTCode\":3", StringComparison.Ordinal);
        using var client = NewClient(accepted);
        var provider = new ForeSiteCurrentDataProvider(new ForeSiteSession(client));
        var value = await provider.GetCurrentAsync("101", "Oil", AdapterReadRules.EngineeringWellTestCapability);
        if (value is not { Value: 23m, Unit: "bbl/d", Quality: "Uncertain" } ||
            value.TimestampUtc != new DateTimeOffset(2025, 2, 1, 16, 0, 0, TimeSpan.Zero) ||
            value.TimestampKind != ForeSiteLatestWellTestValue.TimestampKind)
            throw new InvalidOperationException("A well-test read must carry the test value, its stated unit and the sample date.");
        await ReadRefuses(accepted, "Gas", "EXECUTION_INPUT_WELL_TEST_MISSING");
        await ReadRefuses(accepted, "Water", "FORESITE_WELL_TEST_UNIT_MISSING");
        await ReadRefuses(accepted, "Pressure", "FORESITE_QUANTITY_UNSUPPORTED");
        await ReadRefuses(RecordedShape, "Oil", "EXECUTION_INPUT_WELL_TEST_NOT_VALID");
        await ReadRefuses(accepted.Replace("\"ValidationStatusCode\":0", "\"ValidationStatusCode\":2", StringComparison.Ordinal),
            "Oil", "EXECUTION_INPUT_WELL_TEST_NOT_VALID");
        await ReadRefuses("", "Oil", "EXECUTION_INPUT_WELL_TEST_MISSING");
    }

    private const string ValidRecordedShape = """
        {"Units":{"Oil":{"UnitKey":"bbl/d"},"Water":{"UnitKey":""}},
        "Value":{"Id":9,"WellId":101,"SampleDate":"2025-03-01T10:00:00-06:00","TestEndDate":"2025-03-01T17:00:00Z",
        "Status":null,"SPTCode":2,"SPTCodeDescription":"RepresentativeTest","ValidationStatusCode":1,
        "ValidationStatus":"Approved","Oil":31,"Water":0,"Gas":null}}
        """;

    public static async Task RunValidAsync()
    {
        using var client = NewValidClient(ValidRecordedShape);
        var result = await new ForeSiteLatestWellTestReader(new ForeSiteSession(client)).ReadLatestValidAsync(new("101"));
        var test = result.Test;
        if (test is null || test.Id != "9" || test.Validation.ClassificationCode != "2" || result.Source != "foresite:well-tests-valid" ||
            test.ReportedQuantityFields is not { } fields || !fields.SequenceEqual(["Oil", "Water"]) ||
            test.Quantities is not { Count: 2 } quantities ||
            quantities[0] != new WellSiteAutoPilot.Integration.Contracts.Providers.WellTestQuantity("Oil", 31m, "bbl/d"))
            throw new InvalidOperationException("Latest-valid read must unwrap {Units, Value} and parse units from the same response.");

        using var empty = NewValidClient("""{"Units":null,"Value":null}""");
        if ((await new ForeSiteLatestWellTestReader(new ForeSiteSession(empty)).ReadLatestValidAsync(new("101"))).Test is not null)
            throw new InvalidOperationException("A null Value must mean no valid test, not an error.");

        using var noContent = NewValidClient("", statusCode: HttpStatusCode.NoContent);
        if ((await new ForeSiteLatestWellTestReader(new ForeSiteSession(noContent)).ReadLatestValidAsync(new("101"))).Test is not null)
            throw new InvalidOperationException("204 must mean no valid test.");

        using var providerClient = NewValidClient(ValidRecordedShape);
        var provider = new ForeSiteCurrentDataProvider(new ForeSiteSession(providerClient));
        var value = await provider.GetCurrentAsync("101", "Oil", AdapterReadRules.EngineeringWellTestValidCapability);
        if (value is not { Value: 31m, Unit: "bbl/d", Quality: "Uncertain" })
            throw new InvalidOperationException("The latest-valid capability must dispatch to the valid-test read path.");

        await ReadValidRefuses("""{"Units":null,"Value":null}""", "Oil", "EXECUTION_INPUT_WELL_TEST_MISSING");
        await ReadValidRefuses(ValidRecordedShape, "Pressure", "FORESITE_QUANTITY_UNSUPPORTED");
        await ReadValidRefuses(ValidRecordedShape.Replace("\"ValidationStatusCode\":1", "\"ValidationStatusCode\":2", StringComparison.Ordinal),
            "Oil", "EXECUTION_INPUT_WELL_TEST_NOT_VALID");
        Console.WriteLine("ForeSite latest valid well test: wrapped shape, embedded units, empty/no-content results and capability dispatch passed.");
    }

    private static async Task ReadValidRefuses(string json, string field, string code)
    {
        using var client = NewValidClient(json);
        try { await ForeSiteLatestWellTestValue.ReadValidAsync(new ForeSiteSession(client), "101", field, CancellationToken.None); }
        catch (ForeSiteMeasurementException ex) when (ex.Code == code) { return; }
        throw new InvalidOperationException("Expected " + code + " for " + field);
    }

    private static HttpClient NewValidClient(string json, HttpStatusCode statusCode = HttpStatusCode.OK) =>
        new(new ValidFixture(json, statusCode)) { BaseAddress = new Uri("http://foresite.test/prefix/") };

    private sealed class ValidFixture(string json, HttpStatusCode statusCode) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.Method != HttpMethod.Get) throw new InvalidOperationException("Well Test read must be GET.");
            return Task.FromResult(request.RequestUri?.AbsolutePath switch
            {
                "/prefix/TokenService/CreateToken" => new HttpResponseMessage(HttpStatusCode.OK),
                "/prefix/WellTests/LatestValidWellTest/101" => new HttpResponseMessage(statusCode)
                {
                    Content = new StringContent(json, Encoding.UTF8, "application/json")
                },
                _ => throw new InvalidOperationException("Unexpected ForeSite path.")
            });
        }
    }

    private static async Task ReadRefuses(string json, string field, string code)
    {
        using var client = NewClient(json);
        try { await ForeSiteLatestWellTestValue.ReadAsync(new ForeSiteSession(client), "101", field, CancellationToken.None); }
        catch (ForeSiteMeasurementException ex) when (ex.Code == code) { return; }
        throw new InvalidOperationException("Expected " + code + " for " + field);
    }

    private static async Task Refuses(string json, string code)
    {
        using var client = NewClient(json);
        try { await new ForeSiteLatestWellTestReader(new ForeSiteSession(client)).ReadAsync(new("101")); }
        catch (ForeSiteMeasurementException ex) when (ex.Code == code) { return; }
        throw new InvalidOperationException("Expected " + code);
    }

    private static HttpClient NewClient(string json) =>
        new(new Fixture(json)) { BaseAddress = new Uri("http://foresite.test/prefix/") };

    private sealed class Fixture(string json) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.Method != HttpMethod.Get) throw new InvalidOperationException("Well Test read must be GET.");
            return Task.FromResult(request.RequestUri?.AbsolutePath switch
            {
                "/prefix/TokenService/CreateToken" => new HttpResponseMessage(HttpStatusCode.OK),
                "/prefix/WellTests/GetLatestWellTestData/101" => new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(json, Encoding.UTF8, "application/json")
                },
                "/prefix/WellTests/Get/101" => new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("""{"Units":{"Oil":{"UnitKey":"bbl/d"},"Water":{"UnitKey":""},"Gas":{"UnitKey":"mscf/d"}},"Value":[]}""", Encoding.UTF8, "application/json")
                },
                _ => throw new InvalidOperationException("Unexpected ForeSite path.")
            });
        }
    }
}
