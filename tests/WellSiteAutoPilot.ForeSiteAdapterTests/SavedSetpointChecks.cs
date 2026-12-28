using System.Net;
using System.Text;
using WellSiteAutoPilot.Integration.ForeSite;

/// <summary>Saved setpoint groups: the recorded shape projects, and a group ForeSite refused carries ForeSite's own words.</summary>
internal static class SavedSetpointChecks
{
    private const string Recorded = """
        [{"WellId":776,"DataGroupType":"SetPoints","DataGroupName":"Basic SetPoints Configuration","DataGroupOrdinal":null,"SetPointsList":[
        {"ElementId":"IdleTime","Description":"Idle Time Following Pump Off","OriginalUnitKey":"s","UnitKey":"s","RangeLow":0,"RangeHigh":4294967295,"Value":"00:01:00","OriginalValue":"60","IsHidden":false,"IsReadOnly":false},
        {"ElementId":"LoLim","Description":"Low Load Limit","UnitKey":"lb","Value":"7000","IsHidden":true}],
        "TransactionTimeStamp":"2022-09-29T16:31:27.863Z","ErrorMessage":"success","IsWritable":true,"DeviceType":"WellPilotRPOC"}]
        """;

    public static async Task RunAsync()
    {
        var result = await ReadAsync(Recorded);
        if (result.Groups is not [{ Type: "SetPoints", DeviceType: "WellPilotRPOC", Setpoints: [{ ElementId: "IdleTime", OriginalValue: "60" }] }])
            throw new InvalidOperationException("Saved setpoints must project visible elements of the recorded shape.");

        const string refusal = "Invalid transaction for data group SetPoints";
        try
        {
            await ReadAsync(Recorded.Replace("\"ErrorMessage\":\"success\"", "\"ErrorMessage\":\"" + refusal + "\"", StringComparison.Ordinal));
            throw new InvalidOperationException("A refused group was accepted.");
        }
        catch (ForeSiteMeasurementException error) when (error is { Code: "FORESITE_SETPOINT_GROUP_FAILED", ProviderMessage: refusal }) { }

        try
        {
            await ReadAsync(Recorded.Replace("\"ErrorMessage\":\"success\"", "\"ErrorMessage\":7", StringComparison.Ordinal));
            throw new InvalidOperationException("A non-text status was accepted.");
        }
        catch (ForeSiteMeasurementException error) when (error is { Code: "FORESITE_SETPOINT_RESPONSE_INVALID", ProviderMessage: null }) { }
        Console.WriteLine("ForeSite saved setpoints: recorded shape and refused groups with ForeSite's own message passed.");
    }

    private static async Task<ForeSiteSavedSetpointResult> ReadAsync(string json)
    {
        using var client = new HttpClient(new Fixture(json)) { BaseAddress = new Uri("http://foresite.test/prefix/") };
        return await new ForeSiteSavedSetpointReader(new ForeSiteSession(client)).ReadAsync(new("776"), CancellationToken.None);
    }

    private sealed class Fixture(string json) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(request.RequestUri!.AbsolutePath switch
            {
                "/prefix/TokenService/CreateToken" => new HttpResponseMessage(HttpStatusCode.OK),
                "/prefix/Surveillance/Well/AllSavedSetPointParams" when request.RequestUri.Query == "?WellId=776&scanOption=0" &&
                    request.Method == HttpMethod.Get =>
                    new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") },
                _ => throw new InvalidOperationException("Unexpected ForeSite request: " + request.RequestUri)
            });
    }
}
