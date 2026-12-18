using System.Net;
using System.Text;
using WellSiteAutoPilot.Integration.Contracts.Providers;
using WellSiteAutoPilot.Integration.ForeSite;
using WellSiteAutoPilot.Tests.Shared;

internal static class AlarmCountChecks
{
    private const string Alarms = """
        [{"Id":1,"WellId":776,"AlarmTypeId":12,"StartTime":"2026-11-28T10:00:00Z"},
         {"Id":2,"WellId":776,"AlarmTypeId":12,"StartTime":"2026-11-28T11:00:00Z"},
         {"Id":3,"WellId":776,"AlarmTypeId":5,"StartTime":"2026-11-28T12:00:00Z"}]
        """;

    public static async Task RunAsync()
    {
        await Expect("ActiveAlarmCount", Alarms, 3m);
        await Expect("ActiveAlarmCount:12", Alarms, 2m);
        await Expect("ActiveAlarmCount:99", Alarms, 0m);
        await Expect("ActiveAlarmCount", "[]", 0m);

        using var client = NewClient(Alarms, HttpStatusCode.InternalServerError);
        try { await Read(client, "ActiveAlarmCount"); }
        catch (ForeSiteMeasurementException ex) when (ex.Code == "FORESITE_ALARM_READ_FAILED") { goto served; }
        throw new InvalidOperationException("A failed alarm read must fail the input, never count as zero.");

    served:
        var rule = ShippedReadRules.Find("foresite")!;
        if (!rule.ServesAlarmCount("ActiveAlarmCount", AdapterReadRules.EngineeringAlarmCapability) ||
            !rule.ServesAlarmCount("ActiveAlarmCount:12", AdapterReadRules.EngineeringAlarmCapability) ||
            rule.ServesAlarmCount("ActiveAlarmCount:0", AdapterReadRules.EngineeringAlarmCapability) ||
            rule.ServesAlarmCount("ActiveAlarmCount:012", AdapterReadRules.EngineeringAlarmCapability) ||
            rule.ServesAlarmCount("ActiveAlarmCount:x", AdapterReadRules.EngineeringAlarmCapability) ||
            rule.ServesAlarmCount("ActiveAlarmCount", AdapterReadRules.EngineeringCurrentCapability) ||
            ShippedReadRules.Find("cygnet")!.ServesAlarmCount("ActiveAlarmCount", AdapterReadRules.EngineeringAlarmCapability))
            throw new InvalidOperationException("The alarm count is served by its capability, for ForeSite only, with a positive type id.");
        if (ForeSiteAdapter.Descriptor.ReadOperations().All(operation => operation.CapabilityId != AdapterReadRules.EngineeringAlarmCapability))
            throw new InvalidOperationException("The ForeSite descriptor must publish the alarm count so the guided catalogue finds it.");
        Console.WriteLine("ForeSite alarm count: whole well, per type, empty, failed read and served-quantity rules passed.");
    }

    private static async Task Expect(string quantity, string body, decimal count)
    {
        using var client = NewClient(body, HttpStatusCode.OK);
        var value = await Read(client, quantity);
        if (value is not { Unit: "count", Quality: "Uncertain" } || value.Value != count || value.TimestampKind != "RetrievalTime")
            throw new InvalidOperationException(quantity + " must read " + count + " alarms with unit count: " + value.Value);
    }

    private static ValueTask<EngineeringValue> Read(HttpClient client, string quantity) =>
        new ForeSiteCurrentDataProvider(new ForeSiteSession(client)).GetCurrentAsync("776", quantity, AdapterReadRules.EngineeringAlarmCapability);

    private static HttpClient NewClient(string json, HttpStatusCode status) =>
        new(new Fixture(json, status)) { BaseAddress = new Uri("http://foresite.test/prefix/") };

    private sealed class Fixture(string json, HttpStatusCode status) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(request.RequestUri?.AbsolutePath switch
            {
                "/prefix/TokenService/CreateToken" => new HttpResponseMessage(HttpStatusCode.OK),
                "/prefix/Alarms/CurrentAlarms/776" => new HttpResponseMessage(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") },
                _ => throw new InvalidOperationException("Unexpected ForeSite request.")
            });
    }
}
