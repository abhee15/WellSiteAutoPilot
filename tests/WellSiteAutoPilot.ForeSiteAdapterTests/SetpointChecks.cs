using System.Net;
using System.Text;
using WellSiteAutoPilot.Integration.Contracts.Providers;
using WellSiteAutoPilot.Integration.ForeSite;
using WellSiteAutoPilot.IntegrationGateway.Providers;
using WellSiteAutoPilot.Tests.Shared;

/// <summary>
/// There is no fixed setpoint catalogue: a module declares "Group:Element" or "Group#Ordinal:Element", and every read
/// goes to the single-group endpoint, which the real asset confirms or refuses (there is no browse/discovery here).
/// </summary>
internal static class SetpointChecks
{
    // Elements keep the recorded shape; the hidden one is added to cover the skip rule.
    private const string Recorded = """
        {"WellId":776,"DataGroupType":"SetPoints","DataGroupName":"Basic SetPoints Configuration","DataGroupOrdinal":null,"SetPointsList":[
        {"ElementId":"POLoadSP","Description":"Pumpoff Load Setpoint","OriginalUnitKey":"%","UnitKey":"%","Precision":2,"RangeLow":0,"RangeHigh":100,"Value":"30","OriginalValue":"30","Enum":[],"IsHidden":false,"IsReadOnly":false},
        {"ElementId":"IdleTime","Description":"Idle Time Following Pump Off","OriginalUnitKey":"s","UnitKey":"s","Precision":null,"RangeLow":0,"RangeHigh":4294967295,"Value":"00:01:00","OriginalValue":"60","Enum":[],"IsHidden":false,"IsReadOnly":false},
        {"ElementId":"HiLim","Description":"High Load Limit","OriginalUnitKey":"lb","UnitKey":"lb","Precision":0,"RangeLow":0,"RangeHigh":65535,"Value":"22000","OriginalValue":"22000","Enum":[],"IsHidden":false,"IsReadOnly":false},
        {"ElementId":"VFDMinSPM","Description":"VFD Minimum SPM","OriginalUnitKey":null,"UnitKey":null,"Precision":null,"RangeLow":0,"RangeHigh":655.35,"Value":"0","OriginalValue":"0","Enum":[],"IsHidden":false,"IsReadOnly":false},
        {"ElementId":"VFDMaxSPM","Description":"VFD Maximum SPM","OriginalUnitKey":null,"UnitKey":"spm","Precision":null,"RangeLow":0,"RangeHigh":655.35,"Value":"10.5","OriginalValue":"10.5","Enum":[],"IsHidden":false,"IsReadOnly":false},
        {"ElementId":"LoLim","Description":"Low Load Limit","OriginalUnitKey":"lb","UnitKey":"lb","Precision":0,"RangeLow":0,"RangeHigh":65535,"Value":"7000","OriginalValue":"7000","Enum":[],"IsHidden":true,"IsReadOnly":false}],
        "TransactionTimeStamp":"2026-11-28T22:46:08.5220000Z","ErrorMessage":"success","IsWritable":true,"DeviceType":"WellPilotRPOC"}
        """;

    // A group with an ordinal, confirming strOrdinal is sent and a different group name is read.
    private const string Ordinal = """
        {"WellId":776,"DataGroupType":"VSD_SPEED_CFG_2","DataGroupName":"Speed 2","DataGroupOrdinal":2,"SetPointsList":[
        {"ElementId":"Sec4ScaSpd","Value":"8","UnitKey":null,"IsHidden":false}],"ErrorMessage":"success","IsWritable":true,"DeviceType":"WellPilotRPOC"}
        """;

    public static async Task RunAsync()
    {
        var clock = new FixedClock(new DateTimeOffset(2026, 11, 28, 23, 0, 0, TimeSpan.Zero));
        using var client = NewClient(Recorded, HttpStatusCode.OK);
        var provider = new ForeSiteCurrentDataProvider(new ForeSiteSession(client));
        var value = await provider.GetCurrentAsync("776", "SetPoints:POLoadSP", AdapterReadRules.EngineeringSetpointCapability);
        if (value is not { Value: 30m, Unit: "%", Quality: "Uncertain", Quantity: "SetPoints:POLoadSP" } ||
            value.TimestampKind != ForeSiteSetpointValue.TimestampKind ||
            value.TimestampUtc.Offset != TimeSpan.Zero || DateTimeOffset.UtcNow - value.TimestampUtc > TimeSpan.FromMinutes(1))
            throw new InvalidOperationException("A setpoint read must carry the configured value, the stated unit and the read time.");
        var decimalValue = await ForeSiteSetpointValue.ReadAsync(new ForeSiteSession(client), "776", "SetPoints:VFDMaxSPM", clock, CancellationToken.None);
        if (decimalValue is not { Value: 10.5m, Unit: "spm" } || decimalValue.TimestampUtc != clock.GetUtcNow() || decimalValue.RetrievedAtUtc != clock.GetUtcNow())
            throw new InvalidOperationException("A setpoint must parse invariant decimals and use the injected clock.");

        await Refuses(Recorded, "SetPoints:IdleTime", "FORESITE_QUANTITY_UNSUPPORTED");
        await Refuses(Recorded.Replace("\"UnitKey\":\"%\"", "\"UnitKey\":null", StringComparison.Ordinal), "SetPoints:POLoadSP", "FORESITE_SETPOINT_UNIT_MISSING");
        await Refuses(Recorded, "SetPoints:VFDMinSPM", "FORESITE_SETPOINT_UNIT_MISSING");
        await Refuses(Recorded, "SetPoints:LoLim", "EXECUTION_INPUT_SETPOINT_MISSING");
        await Refuses(Recorded, "SetPoints:Nope", "EXECUTION_INPUT_SETPOINT_MISSING");
        await Refuses(Recorded.Replace("\"WellId\":776", "\"WellId\":1", StringComparison.Ordinal), "SetPoints:POLoadSP", "FORESITE_SETPOINT_WELL_MISMATCH");
        await Refuses("[" + Recorded + "]", "SetPoints:POLoadSP", "FORESITE_SETPOINTS_RESPONSE_INVALID");
        await Refuses("not json", "SetPoints:POLoadSP", "FORESITE_SETPOINTS_RESPONSE_INVALID");
        await Refuses(new string(' ', 1048577), "SetPoints:POLoadSP", "FORESITE_PAYLOAD_TOO_LARGE");
        await Refuses(Recorded, "SetPoints:POLoadSP", "FORESITE_SETPOINTS_READ_FAILED", HttpStatusCode.InternalServerError);
        await Refuses(Recorded, "SetPoints:POLoadSP", "FORESITE_WELL_ID_INVALID", wellId: "abc");

        // A quantity in a non-primary group reads that group directly, by name and ordinal, with no fallback to a catalogue unit.
        using var ordinalClient = NewClient(Ordinal, HttpStatusCode.OK, "VSD_SPEED_CFG_2", "2");
        await Refuses(Ordinal, "VSD_SPEED_CFG_2#2:Sec4ScaSpd", "FORESITE_SETPOINT_UNIT_MISSING", group: "VSD_SPEED_CFG_2", ordinal: "2");

        // Quantities that do not parse as "Group:Element" (or "Group#Ordinal:Element") are refused before any request is sent.
        foreach (var malformed in new[] { "POLoadSP", "SetPoints:", ":POLoadSP", "SetPoints::POLoadSP", "1SetPoints:POLoadSP", "SetPoints:1POLoadSP", "SetPoints#01:POLoadSP" })
            await RefusesWithoutRequest(malformed, "FORESITE_SETPOINT_QUANTITY_INVALID");

        var error = Recorded.Replace("\"ErrorMessage\":\"success\"", "\"ErrorMessage\":\"Controller not reachable\"", StringComparison.Ordinal);
        var failure = await Capture(error);
        if (failure is not { Code: "FORESITE_SETPOINTS_ERROR", ProviderMessage: "Controller not reachable" })
            throw new InvalidOperationException("A provider error message must surface as FORESITE_SETPOINTS_ERROR carrying it.");
        // Recorded from a live server whose unit could not answer: HTTP 200, no well, no list, only the message.
        const string unitFailure = """
            {"WellId":0,"DataGroupType":null,"DataGroupName":null,"DataGroupOrdinal":null,"SetPointsList":null,"TransactionTimeStamp":null,"ErrorMessage":"Failed to execute UIS command GETSPDATA on well 776 (UNIT05.UIS::AEPOC_00001).","IsWritable":false,"DeviceType":null}
            """;
        if (await Capture(unitFailure) is not { Code: "FORESITE_SETPOINTS_ERROR", ProviderMessage: { } text } || !text.StartsWith("Failed to execute UIS command GETSPDATA", StringComparison.Ordinal))
            throw new InvalidOperationException("A failed read with no well or list must surface the provider message, not a malformed response.");
        // Gap 42: the message is never cut here; the Gateway normalizes and bounds it once, at its boundary (ADR-014).
        var longStatus = "Failed to execute UIS command GETSPDATA on well 776 (UNIT05.UIS::AEPOC_00001). " + new string('d', 300) + " controller link is down";
        if (await Capture(Recorded.Replace("\"ErrorMessage\":\"success\"", "\"ErrorMessage\":\"" + longStatus + "\"", StringComparison.Ordinal))
            is not { ProviderMessage: { } whole } || whole != longStatus)
            throw new InvalidOperationException("ForeSite's whole message must reach the Gateway, not the first 200 characters.");
        await GatewayCarriesProviderMessageAsync(unitFailure);

        var rule = ShippedReadRules.Find("foresite")!;
        if (!rule.ServesSetpoint("SetPoints:POLoadSP", AdapterReadRules.EngineeringSetpointCapability) ||
            !rule.ServesSetpoint("VSD_SPEED_CFG_2#2:Sec4ScaSpd", AdapterReadRules.EngineeringSetpointCapability) ||
            rule.ServesSetpoint("POLoadSP", AdapterReadRules.EngineeringSetpointCapability) ||
            rule.ServesSetpoint("SetPoints:POLoadSP", AdapterReadRules.EngineeringCurrentCapability))
            throw new InvalidOperationException("Setpoints must be served by any syntactically valid group-qualified quantity, under their own capability only.");
        Console.WriteLine("ForeSite setpoints: typed group/ordinal/element declarations, units, non-numeric and hidden elements, provider errors and response limits passed.");
    }

    /// <summary>
    /// At the Gateway boundary a refused read keeps its stable code, gains ForeSite's own words normalized and bounded, and
    /// never gains diagnostic text: the problem a caller receives has exactly the provider message, and the safe detail.
    /// </summary>
    private static async Task GatewayCarriesProviderMessageAsync(string unitFailure)
    {
        var hostile = unitFailure.Replace("(UNIT05.UIS::AEPOC_00001).", "(UNIT05.UIS::AEPOC_00001).\\r\\n\\u202E  " + new string('z', 700),
            StringComparison.Ordinal);
        using var pool = new ForeSiteConnectionMeasurements(new GatewayFactory(hostile), TimeProvider.System);
        var request = new ConnectionMeasurementRequest(Guid.NewGuid(), 1, new() { ["baseUrl"] = "http://foresite.test/prefix" }, "776",
            "SetPoints:POLoadSP", AdapterReadRules.EngineeringSetpointCapability);
        WellSiteAutoPilot.Failures.WellSiteAutoPilotException? refused = null;
        try { await pool.ReadAsync(request, CancellationToken.None); }
        catch (WellSiteAutoPilot.Failures.WellSiteAutoPilotException error) { refused = error; }
        if (refused is not { Code: "FORESITE_SETPOINTS_ERROR", ProviderMessage: { } message } ||
            !message.StartsWith("Failed to execute UIS command GETSPDATA on well 776 (UNIT05.UIS::AEPOC_00001). zzz", StringComparison.Ordinal) ||
            message.Length != WellSiteAutoPilot.Failures.ProviderMessages.MaximumLength || !message.EndsWith('\u2026') ||
            message.Any(c => char.IsControl(c) || c == '\u202E') || refused.SafeDetail.Contains("UIS", StringComparison.Ordinal))
            throw new InvalidOperationException("The Gateway must pass ForeSite's message on normalized and bounded, beside the stable code.");

        // A refusal that only has diagnostics (an HTTP failure explained for logs) carries no provider message.
        using var failing = new ForeSiteConnectionMeasurements(new GatewayFactory(unitFailure, HttpStatusCode.InternalServerError), TimeProvider.System);
        try { await failing.ReadAsync(request, CancellationToken.None); throw new InvalidOperationException("A failed read was accepted."); }
        catch (WellSiteAutoPilot.Failures.WellSiteAutoPilotException error) when (error.Code == "FORESITE_SETPOINTS_READ_FAILED" && error.ProviderMessage is null) { }

        var problem = WellSiteAutoPilot.Http.GlobalExceptionHandler.Classify(refused);
        if (problem.ProviderMessage != message || problem.Detail != refused.SafeDetail)
            throw new InvalidOperationException("The Gateway's problem must carry the provider message beside its safe detail.");
    }

    private sealed class GatewayFactory(string json, HttpStatusCode status = HttpStatusCode.OK) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(new GatewayHandler(json, status));
    }

    private sealed class GatewayHandler(string json, HttpStatusCode status) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(request.RequestUri!.AbsolutePath.EndsWith("CreateToken", StringComparison.Ordinal)
                ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{}") }
                : new HttpResponseMessage(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") });
    }

    private static async Task RefusesWithoutRequest(string quantity, string code)
    {
        using var client = NewClient(Recorded, HttpStatusCode.OK);
        try { await ForeSiteSetpointValue.ReadAsync(new ForeSiteSession(client), "776", quantity, TimeProvider.System, CancellationToken.None); }
        catch (ForeSiteMeasurementException ex) when (ex.Code == code) { return; }
        throw new InvalidOperationException("Expected " + code + " for " + quantity);
    }

    private static async Task Refuses(string json, string quantity, string code, HttpStatusCode status = HttpStatusCode.OK, string wellId = "776",
        string group = "SetPoints", string ordinal = "")
    {
        using var client = NewClient(json, status, group, ordinal);
        try { await ForeSiteSetpointValue.ReadAsync(new ForeSiteSession(client), wellId, quantity, TimeProvider.System, CancellationToken.None); }
        catch (ForeSiteMeasurementException ex) when (ex.Code == code) { return; }
        throw new InvalidOperationException("Expected " + code + " for " + quantity);
    }

    private static async Task<ForeSiteMeasurementException?> Capture(string json)
    {
        using var client = NewClient(json, HttpStatusCode.OK);
        try { await ForeSiteSetpointValue.ReadAsync(new ForeSiteSession(client), "776", "SetPoints:POLoadSP", TimeProvider.System, CancellationToken.None); }
        catch (ForeSiteMeasurementException ex) { return ex; }
        return null;
    }

    private static HttpClient NewClient(string json, HttpStatusCode status, string group = "SetPoints", string ordinal = "") =>
        new(new Fixture(json, status, group, ordinal)) { BaseAddress = new Uri("http://foresite.test/prefix/") };

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class Fixture(string json, HttpStatusCode status, string group, string ordinal) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.Method != HttpMethod.Get) throw new InvalidOperationException("Setpoint read must be GET.");
            var uri = request.RequestUri ?? throw new InvalidOperationException("Request must have a URI.");
            var expectedQuery = $"?WellId=776&dgType={group}&strOrdinal={ordinal}&scanOption=0";
            return Task.FromResult(uri.AbsolutePath switch
            {
                "/prefix/TokenService/CreateToken" => new HttpResponseMessage(HttpStatusCode.OK),
                "/prefix/Surveillance/Well/SetPointsParams" when uri.Query == expectedQuery ||
                    !uri.Query.StartsWith("?WellId=776", StringComparison.Ordinal) =>
                    new HttpResponseMessage(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") },
                _ => throw new InvalidOperationException("Unexpected ForeSite request: " + uri.Query)
            });
        }
    }
}
