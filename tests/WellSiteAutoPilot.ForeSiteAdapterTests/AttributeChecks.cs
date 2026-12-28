using System.Net;
using System.Text;
using WellSiteAutoPilot.Integration.Contracts.Providers;
using WellSiteAutoPilot.Integration.ForeSite;
using WellSiteAutoPilot.Tests.Shared;

/// <summary>
/// The well's device type and well type, read as asset attributes: resolved the way discovery resolves them, stamped at the read,
/// and refused with the adapter's own no-value code when ForeSite does not know them.
/// </summary>
internal static class AttributeChecks
{
    private const string Mapped = """{"Id":776,"Name":"Well 776","AssetId":28,"WellType":1,"PrincipalDeviceType":"OldPanel"}""";
    private const string Rows = """{"Units":null,"Values":[{"WellId":777,"DeviceType":"LufkinSam"},{"WellId":776,"DeviceType":"WellPilotRPOC"}]}""";

    public static async Task RunAsync()
    {
        // The autonomous-control device type wins over the well's principal device type, as discovery records it, and the call
        // is scoped to the well's own asset.
        var fixture = new Fixture(Mapped, Rows);
        var value = await Read(fixture, ForeSiteAssetAttributes.DeviceType);
        Check(value is { Text: "WellPilotRPOC", Value: null, Unit: "", Quality: "Uncertain", Source: "foresite:well-details",
            TimestampKind: "RetrievalTime" } && value.StructuredValue is null && MeasurementPayloadLimits.IsValid(value) &&
            fixture.DeviceTypeBody == """{"assetIds":[28]}""", "The device type must be read as text from the well's asset scope: " + value.Text + " " + fixture.DeviceTypeBody);

        // No autonomous-control row (or a blank one): the well's principal device type. A well with no asset is ForeSite's asset 0.
        fixture = new Fixture("""{"Id":776,"Name":"Well 776","AssetId":null,"WellType":1,"PrincipalDeviceType":"OldPanel"}""",
            """{"Units":null,"Values":[{"WellId":776,"DeviceType":" "}]}""");
        value = await Read(fixture, ForeSiteAssetAttributes.DeviceType);
        Check(value.Text == "OldPanel" && fixture.DeviceTypeBody == """{"assetIds":[0]}""", "The principal device type is the fallback: " + value.Text);

        // Neither: the adapter's own no-value code, which its descriptor declares, so an optional input is left out.
        await Fails(new Fixture("""{"Id":776,"Name":"Well 776","AssetId":28,"WellType":1}""", """{"Units":null,"Values":[]}"""),
            ForeSiteAssetAttributes.DeviceType, ForeSiteAssetAttributes.Missing);
        Check(AdapterReadFailures.Meaning(ForeSiteAdapter.Descriptor, ForeSiteAssetAttributes.Missing) == AdapterReadFailureMeaning.NoValue,
            "A device type ForeSite does not know must mean no value.");
        // A failed or unreadable device-type call fails the read; it never silently falls back.
        await Fails(new Fixture(Mapped, Rows, HttpStatusCode.InternalServerError), ForeSiteAssetAttributes.DeviceType, "FORESITE_DEVICE_TYPE_READ_FAILED");
        await Fails(new Fixture(Mapped, "{\"Values\":null}"), ForeSiteAssetAttributes.DeviceType, "FORESITE_DEVICE_TYPE_INVALID");
        await Fails(new Fixture("""{"Id":776,"Name":"Well 776","AssetId":"28"}""", Rows), ForeSiteAssetAttributes.DeviceType, "FORESITE_CONFIGURATION_INVALID");
        await Fails(new Fixture("""{"Id":775,"Name":"Other well"}""", Rows), ForeSiteAssetAttributes.DeviceType, "FORESITE_CONFIGURATION_IDENTITY_MISMATCH");

        // The well type is the abbreviation the classification uses; an id ForeSite added later has no value rather than a guess.
        fixture = new Fixture(Mapped, Rows);
        value = await Read(fixture, ForeSiteAssetAttributes.WellType);
        Check(value.Text == "RRL" && fixture.DeviceTypeBody is null, "The well type must be RRL, read without the device-type call: " + value.Text);
        await Fails(new Fixture("""{"Id":776,"Name":"Well 776","WellType":11}""", Rows), ForeSiteAssetAttributes.WellType, ForeSiteAssetAttributes.Missing);
        await Fails(new Fixture(Mapped, Rows), "Field", "FORESITE_QUANTITY_UNSUPPORTED");

        // The rule the descriptor implies serves exactly these attributes, by their capability alone, and never as numbers.
        var rule = ShippedReadRules.Find("foresite")!;
        Check(rule.ServesAttribute("DeviceType", AdapterReadRules.AssetAttributeCapability) &&
            rule.ServesAttribute("WellType", AdapterReadRules.AssetAttributeCapability) &&
            !rule.ServesAttribute("Field", AdapterReadRules.AssetAttributeCapability) &&
            !rule.ServesAttribute("DeviceType", AdapterReadRules.EngineeringCurrentCapability) &&
            rule.AllowsCurrentRead("DeviceType", AdapterReadRules.AssetAttributeCapability, null) &&
            !rule.AllowsCurrentRead("DeviceType", null, null) &&
            !rule.AllowsScalarCurrentDeclaration("DeviceType", AdapterReadRules.AssetAttributeCapability, "number") &&
            ShippedReadRules.Find("cygnet")?.ServesAttribute("DeviceType", AdapterReadRules.AssetAttributeCapability) != true,
            "ForeSite serves its device type and well type as attributes, and only as attributes.");
        var examples = ForeSiteAdapter.Descriptor.ReadOperations().Single(operation => operation.Quantity == "WellType" &&
            operation.CapabilityId == AdapterReadRules.AssetAttributeCapability).ValueExamples!;
        Check(examples.SequenceEqual(ForeSiteWellTypes.Classification.Classes.Select(item => item.Key)) &&
            AdapterDescriptionCheck.Problems(ForeSiteAdapter.Descriptor).Count == 0,
            "The well type attribute suggests the classification's own classes, and the descriptor has no problems.");
        Console.WriteLine("ForeSite asset attributes: device type resolution, fallback, no value, failures, well type and served rules passed.");
    }

    private static async Task<EngineeringValue> Read(Fixture fixture, string quantity)
    {
        using var client = new HttpClient(fixture) { BaseAddress = new Uri("http://foresite.test/prefix/") };
        return await new ForeSiteCurrentDataProvider(new ForeSiteSession(client))
            .GetCurrentAsync("776", quantity, AdapterReadRules.AssetAttributeCapability);
    }

    private static async Task Fails(Fixture fixture, string quantity, string code)
    {
        try { await Read(fixture, quantity); }
        catch (ForeSiteMeasurementException ex) when (ex.Code == code) { return; }
        throw new InvalidOperationException($"Reading {quantity} must fail with {code}.");
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private sealed class Fixture(string well, string deviceTypes, HttpStatusCode deviceStatus = HttpStatusCode.OK) : HttpMessageHandler
    {
        public string? DeviceTypeBody { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            switch (request.RequestUri?.AbsolutePath)
            {
                case "/prefix/TokenService/CreateToken":
                    return new HttpResponseMessage(HttpStatusCode.OK);
                case "/prefix/Wells/Well/776" when request.Method == HttpMethod.Get:
                    return Json(HttpStatusCode.OK, well);
                case "/prefix/WellConfig/GetWellAutonomousControlGroupData" when request.Method == HttpMethod.Post:
                    DeviceTypeBody = await request.Content!.ReadAsStringAsync(cancellationToken);
                    return Json(deviceStatus, deviceTypes);
                default:
                    throw new InvalidOperationException("Unexpected ForeSite request " + request.RequestUri);
            }
        }

        private static HttpResponseMessage Json(HttpStatusCode status, string body) =>
            new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
    }
}
