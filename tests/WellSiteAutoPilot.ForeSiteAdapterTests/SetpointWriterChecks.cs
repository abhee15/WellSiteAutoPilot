using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using WellSiteAutoPilot.Integration.Contracts.Providers;
using WellSiteAutoPilot.Integration.ForeSite;

/// <summary>
/// ForeSite's status string is the whole result of a setpoint write: exactly "success" is Sent, a known refusal is
/// Rejected with a short code, and anything it cannot say definitely is thrown so the caller treats it as unknown.
/// The command carries every element of the group, because a partial write fails on the controller path.
/// </summary>
internal static class SetpointWriterChecks
{
    private const string Group = """
        [{"WellId":1,"DataGroupType":"SetPoints","ErrorMessage":"success","IsWritable":true,"SetPointsList":[
          {"ElementId":"POLoadSP","Value":"30","UnitKey":"%","IsReadOnly":false},
          {"ElementId":"IdleTime","Value":"60","UnitKey":"s","IsReadOnly":false}]}]
        """;

    public static async Task RunAsync()
    {
        var command = ForeSiteSetpointWriter.Commands.Single(item => item.Name == "SET_POLoadSP");
        if (command.Verification != AdapterCommandVerification.AcknowledgementOnly || command.ReadbackQuantity is not null)
            throw new InvalidOperationException("ForeSite setpoint commands rest on ForeSite's status alone.");
        if (ForeSiteSetpointWriter.Commands.Any(item => item.Name.Contains("Idle", StringComparison.Ordinal)))
            throw new InvalidOperationException("Only writable primary-group setpoints become commands.");

        var sent = await Send("\"success\"", "SET_POLoadSP", 42m);
        Require(sent.Response is { Outcome: GatewayCommandOutcome.Sent, Reference: "foresite:1:POLoadSP" } && sent.Posts == 1, "success is Sent, once");
        var body = JsonNode.Parse(sent.Body!)!;
        Require(body["SendOnlyEditedValue"]!.GetValue<bool>() == false, "the whole group is sent");
        var values = body["SetPointsList"]!.AsArray().ToDictionary(item => item!["ElementId"]!.GetValue<string>(), item => item!["Value"]!.GetValue<string>());
        Require(values["POLoadSP"] == "42" && values["IdleTime"] == "60", "only the target element changes");

        var range = await Send("\"Out-of-range parameters in 'Basic SetPoints Configuration' Datagroup: 'Pumpoff Load Setpoint' (POLoadSP).\"", "SET_POLoadSP", 250m);
        Require(range.Response is { Outcome: GatewayCommandOutcome.Rejected, Code: "FORESITE_VALUE_OUT_OF_RANGE" }, "out of range is Rejected");
        var failed = await Send("\"Exception caught while executing C_SETPOINT command to UIS for wellId 1.\"", "SET_POLoadSP", 42m);
        Require(failed.Response is { Outcome: GatewayCommandOutcome.Rejected, Code: "FORESITE_COMMAND_REFUSED" }, "any other status is Rejected, not Sent");
        var unit = await Send("\"success\"", "SET_POLoadSP", 42m, unit: "psi");
        Require(unit.Response?.Code == "FORESITE_SETPOINT_UNIT_MISMATCH" && unit.Posts == 0, "a unit ForeSite does not hold is refused before sending");

        var error = await Send("oops", "SET_POLoadSP", 42m, status: HttpStatusCode.InternalServerError);
        Require(error.Failure is ForeSiteMeasurementException { Code: "FORESITE_COMMAND_RESULT_UNKNOWN" } && error.Posts == 1, "an HTTP error is unknown, never retried");
        var unknown = await Send("\"success\"", "SET_NOPE", 1m);
        Require(unknown.Failure is ForeSiteMeasurementException { Code: "FORESITE_COMMAND_UNKNOWN" } && unknown.Posts == 0, "an undefined command is never sent");
        Console.WriteLine("ForeSite setpoint writer: status mapping, whole-group send, unit and unknown-command checks passed.");
    }

    private static async Task<Result> Send(string answer, string command, decimal value, string? unit = null, HttpStatusCode status = HttpStatusCode.OK)
    {
        var handler = new Handler(answer, status);
        using var client = new HttpClient(handler) { BaseAddress = new Uri("http://foresite.test/prefix/") };
        var request = new GatewayCommandRequest(Guid.NewGuid(), 1, new(), "1", command, "req-1", value, unit, new());
        try { return new(await new ForeSiteSetpointWriter(new ForeSiteSession(client)).SendAsync(request, CancellationToken.None), null, handler.Posts, handler.Body); }
        catch (Exception error) { return new(null, error, handler.Posts, handler.Body); }
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private sealed record Result(GatewayCommandResponse? Response, Exception? Failure, int Posts, string? Body);

    private sealed class Handler(string answer, HttpStatusCode status) : HttpMessageHandler
    {
        public int Posts { get; private set; }
        public string? Body { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            switch (request.RequestUri?.AbsolutePath)
            {
                case "/prefix/TokenService/CreateToken":
                    return new(HttpStatusCode.OK);
                case "/prefix/Surveillance/Well/AllSetPointParams":
                    return new(HttpStatusCode.OK) { Content = new StringContent(Group, Encoding.UTF8, "application/json") };
                case "/prefix/Surveillance/SendSetPointsParams/false":
                    Posts++;
                    Body = await request.Content!.ReadAsStringAsync(cancellationToken);
                    return new(status) { Content = new StringContent(answer, Encoding.UTF8, "application/json") };
                default:
                    throw new InvalidOperationException("Unexpected ForeSite request.");
            }
        }
    }
}
