using System.Net;
using System.Text;
using WellSiteAutoPilot.Integration.Contracts.Providers;
using WellSiteAutoPilot.Integration.ForeSite;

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

    public static async Task RunAsync()
    {
        var clock = new FixedClock(new DateTimeOffset(2026, 11, 28, 23, 0, 0, TimeSpan.Zero));
        using var client = NewClient(Recorded, HttpStatusCode.OK);
        var provider = new ForeSiteCurrentDataProvider(new ForeSiteSession(client));
        var value = await provider.GetCurrentAsync("776", "POLoadSP", AdapterReadRules.EngineeringSetpointCapability);
        if (value is not { Value: 30m, Unit: "%", Quality: "Uncertain" } || value.TimestampKind != ForeSiteSetpointValue.TimestampKind ||
            value.TimestampUtc.Offset != TimeSpan.Zero || DateTimeOffset.UtcNow - value.TimestampUtc > TimeSpan.FromMinutes(1))
            throw new InvalidOperationException("A setpoint read must carry the configured value, the stated unit and the read time.");
        var decimalValue = await ForeSiteSetpointValue.ReadAsync(new ForeSiteSession(client), "776", "VFDMaxSPM", clock, CancellationToken.None);
        if (decimalValue is not { Value: 10.5m, Unit: "spm" } || decimalValue.TimestampUtc != clock.GetUtcNow() || decimalValue.RetrievedAtUtc != clock.GetUtcNow())
            throw new InvalidOperationException("A setpoint must parse invariant decimals and use the injected clock.");

        await Refuses(Recorded, "IdleTime", "FORESITE_QUANTITY_UNSUPPORTED");
        await Refuses(Recorded.Replace("\"UnitKey\":\"%\"", "\"UnitKey\":null", StringComparison.Ordinal), "POLoadSP", "FORESITE_SETPOINT_UNIT_MISSING");
        var fallback = await ForeSiteSetpointValue.ReadAsync(new ForeSiteSession(client), "776", "VFDMinSPM", clock, CancellationToken.None);
        if (fallback is not { Value: 0m, Unit: "spm" })
            throw new InvalidOperationException("A catalogued setpoint without a source unit must take the catalogue unit.");
        await GroupChecks(clock);
        await Refuses(Recorded, "LoLim", "EXECUTION_INPUT_SETPOINT_MISSING");
        await Refuses(Recorded, "Nope", "EXECUTION_INPUT_SETPOINT_MISSING");
        await Refuses(Recorded.Replace("\"WellId\":776", "\"WellId\":1", StringComparison.Ordinal), "POLoadSP", "FORESITE_SETPOINT_WELL_MISMATCH");
        await Refuses("[" + Recorded + "]", "POLoadSP", "FORESITE_SETPOINTS_RESPONSE_INVALID");
        await Refuses("not json", "POLoadSP", "FORESITE_SETPOINTS_RESPONSE_INVALID");
        await Refuses(new string(' ', 1048577), "POLoadSP", "FORESITE_PAYLOAD_TOO_LARGE");
        await Refuses(Recorded, "POLoadSP", "FORESITE_SETPOINTS_READ_FAILED", HttpStatusCode.InternalServerError);
        await Refuses(Recorded, "POLoadSP", "FORESITE_WELL_ID_INVALID", wellId: "abc");

        var error = Recorded.Replace("\"ErrorMessage\":\"success\"", "\"ErrorMessage\":\"Controller not reachable\"", StringComparison.Ordinal);
        var failure = await Capture(error);
        if (failure is not { Code: "FORESITE_SETPOINTS_ERROR", Message: "Controller not reachable" })
            throw new InvalidOperationException("A provider error message must surface as FORESITE_SETPOINTS_ERROR carrying it.");
        // Recorded from a live server whose unit could not answer: HTTP 200, no well, no list, only the message.
        const string unitFailure = """
            {"WellId":0,"DataGroupType":null,"DataGroupName":null,"DataGroupOrdinal":null,"SetPointsList":null,"TransactionTimeStamp":null,"ErrorMessage":"Failed to execute UIS command GETSPDATA on well 776 (UNIT05.UIS::AEPOC_00001).","IsWritable":false,"DeviceType":null}
            """;
        if (await Capture(unitFailure) is not { Code: "FORESITE_SETPOINTS_ERROR", Message: { } text } || !text.StartsWith("Failed to execute UIS command GETSPDATA", StringComparison.Ordinal))
            throw new InvalidOperationException("A failed read with no well or list must surface the provider message, not a malformed response.");
        var rule = AdapterReadRules.Find("foresite")!;
        if (!ForeSiteSetpointContract.Quantities.All(name => rule.ServesSetpoint(name, AdapterReadRules.EngineeringSetpointCapability)) ||
            rule.ServesSetpoint("IdleTime", AdapterReadRules.EngineeringSetpointCapability) ||
            rule.ServesSetpoint("POLoadSP", AdapterReadRules.EngineeringCurrentCapability))
            throw new InvalidOperationException("Setpoints must be served by their capability and the standard element list only.");
        Console.WriteLine("ForeSite setpoints: recorded shape, units, non-numeric and hidden elements, provider errors and response limits passed.");
    }

    // Groups come from AllSavedSetPointParams, a list of groups; the fixture serves one body for both routes.
    private const string Groups = """
        [{"WellId":776,"DataGroupType":"UNICO","DataGroupName":"Unico","DataGroupOrdinal":null,"ErrorMessage":"success","SetPointsList":[
        {"ElementId":"UMINSPM","Value":"2.5","UnitKey":null,"IsHidden":false},
        {"ElementId":"TPMPFIL","Value":"70","UnitKey":"%","IsHidden":false}]},
        {"WellId":776,"DataGroupType":"VSD_SPEED_CFG_2","DataGroupName":"Speed 2","DataGroupOrdinal":null,"ErrorMessage":"success","SetPointsList":[
        {"ElementId":"Sec4ScaSpd","Value":"8","UnitKey":null,"IsHidden":false},
        {"ElementId":"Sec4StkLoc","Value":"1-Downstroke","UnitKey":null,"IsHidden":false},
        {"ElementId":"Sec5StkLoc","Value":"7-Other","UnitKey":null,"IsHidden":false}]}]
        """;

    private static async Task GroupChecks(TimeProvider clock)
    {
        using var client = NewClient(Groups, HttpStatusCode.OK);
        var session = new ForeSiteSession(client);
        var unico = await ForeSiteSetpointValue.ReadAsync(session, "776", "UNICO:UMINSPM", clock, CancellationToken.None);
        if (unico is not { Value: 2.5m, Unit: "spm", Quantity: "UNICO:UMINSPM" })
            throw new InvalidOperationException("A group-qualified setpoint must be read from its group with the catalogue unit.");
        var stated = await ForeSiteSetpointValue.ReadAsync(session, "776", "UNICO:TPMPFIL", clock, CancellationToken.None);
        if (stated is not { Value: 70m, Unit: "%" })
            throw new InvalidOperationException("The unit the source states wins over the catalogue.");
        await RefusesGroup("VSD_SPEED_CFG_2:Sec4ScaSpd", "FORESITE_SETPOINT_UNIT_MISSING");
        await RefusesGroup("UNICO:UMINSPM", "EXECUTION_INPUT_SETPOINT_MISSING", Groups.Replace("\"UNICO\"", "\"OTHER\"", StringComparison.Ordinal));

        var choices = new[] { "0-Upstroke", "1-Downstroke" };
        ForeSiteSetpointEntry Enum(string element) => new("VSD_SPEED_CFG_2:" + element, element, "VSD_SPEED_CFG_2", null,
            ForeSiteSetpointContract.EnumKind, choices, false, true);
        var choice = await ForeSiteSetpointValue.ReadAsync(session, "776", "VSD_SPEED_CFG_2:Sec4StkLoc", Enum("Sec4StkLoc"), clock, CancellationToken.None);
        if (choice is not { Value: null, Text: "1-Downstroke", Quantity: "VSD_SPEED_CFG_2:Sec4StkLoc", Quality: "Uncertain" } ||
            !MeasurementPayloadLimits.IsValid(choice))
            throw new InvalidOperationException("An enum setpoint must be returned as its text.");
        try { await ForeSiteSetpointValue.ReadAsync(session, "776", "VSD_SPEED_CFG_2:Sec5StkLoc", Enum("Sec5StkLoc"), clock, CancellationToken.None); }
        catch (ForeSiteMeasurementException ex) when (ex.Code == "FORESITE_SETPOINT_ENUM_VALUE_UNKNOWN") { return; }
        throw new InvalidOperationException("An enum setpoint outside its declared values must fail the read.");
    }

    private static async Task RefusesGroup(string quantity, string code, string? body = null)
    {
        using var client = NewClient(body ?? Groups, HttpStatusCode.OK);
        try { await ForeSiteSetpointValue.ReadAsync(new ForeSiteSession(client), "776", quantity, TimeProvider.System, CancellationToken.None); }
        catch (ForeSiteMeasurementException ex) when (ex.Code == code) { return; }
        throw new InvalidOperationException("Expected " + code + " for " + quantity);
    }

    private static async Task Refuses(string json, string element, string code, HttpStatusCode status = HttpStatusCode.OK, string wellId = "776")
    {
        using var client = NewClient(json, status);
        try { await ForeSiteSetpointValue.ReadAsync(new ForeSiteSession(client), wellId, element, TimeProvider.System, CancellationToken.None); }
        catch (ForeSiteMeasurementException ex) when (ex.Code == code) { return; }
        throw new InvalidOperationException("Expected " + code + " for " + element);
    }

    private static async Task<ForeSiteMeasurementException?> Capture(string json)
    {
        using var client = NewClient(json, HttpStatusCode.OK);
        try { await ForeSiteSetpointValue.ReadAsync(new ForeSiteSession(client), "776", "POLoadSP", TimeProvider.System, CancellationToken.None); }
        catch (ForeSiteMeasurementException ex) { return ex; }
        return null;
    }

    private static HttpClient NewClient(string json, HttpStatusCode status) =>
        new(new Fixture(json, status)) { BaseAddress = new Uri("http://foresite.test/prefix/") };

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class Fixture(string json, HttpStatusCode status) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.Method != HttpMethod.Get) throw new InvalidOperationException("Setpoint read must be GET.");
            return Task.FromResult(request.RequestUri?.AbsolutePath switch
            {
                "/prefix/TokenService/CreateToken" => new HttpResponseMessage(HttpStatusCode.OK),
                "/prefix/Surveillance/Well/SetPointsParams" when request.RequestUri.Query == "?WellId=776&dgType=SetPoints&strOrdinal=&scanOption=0" =>
                    new HttpResponseMessage(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") },
                "/prefix/Surveillance/Well/AllSavedSetPointParams" when request.RequestUri.Query == "?WellId=776&scanOption=0" =>
                    new HttpResponseMessage(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") },
                _ => throw new InvalidOperationException("Unexpected ForeSite request.")
            });
        }
    }
}
