using WellSiteAutoPilot.Failures;
using WellSiteAutoPilot.Integration.Contracts.Providers;
using WellSiteAutoPilot.Integration.CygNet;
using WellSiteAutoPilot.Integration.CygNet.Adapter;
using WellSiteAutoPilot.Tests.Shared;

/// <summary>
/// CygNet DDS data-group setpoint checks: the pure transaction/template XML parsing (<see cref="CygNetDataGroupSetpoint"/>),
/// and the adapter's dispatch and error mapping using the offline <see cref="StubCygNetClient"/> (no native CygNet calls).
/// </summary>
internal static class CygNetSetpointChecks
{
    private const string TransactionXml =
        """<dgData><POLoadSP type="ui1">82</POLoadSP><HiLim type="ui2">950</HiLim><IdealPF type="ui1">80</IdealPF></dgData>""";

    private const string TemplateXml =
        """
        <template>
          <dataGroups>
            <SetPoints>
              <POLoadSP desc="Pumpoff Load Setpoint" paramID="23" type="ui1" units="%" rangeLow="0" rangeHigh="100"/>
              <HiLim desc="High Load Limit" paramID="211" type="ui2" units="lb"/>
            </SetPoints>
          </dataGroups>
        </template>
        """;

    public static async Task RunAsync()
    {
        // Pure parsing: the declared element's value out of a transaction, and its unit out of a device template.
        Expect(CygNetDataGroupSetpoint.TryReadElementValue(TransactionXml, "POLoadSP", out var load) && load == 82m,
            "reads a declared element's numeric value from transaction data");
        Expect(!CygNetDataGroupSetpoint.TryReadElementValue(TransactionXml, "NotThere", out _),
            "an element the transaction does not have fails, rather than guessing");
        Expect(!CygNetDataGroupSetpoint.TryReadElementValue(null, "POLoadSP", out _) &&
            !CygNetDataGroupSetpoint.TryReadElementValue("not xml", "POLoadSP", out _),
            "missing or malformed transaction data fails cleanly, never throws");
        Expect(CygNetDataGroupSetpoint.FindElementUnit(TemplateXml, "SetPoints", "POLoadSP") == "%" &&
            CygNetDataGroupSetpoint.FindElementUnit(TemplateXml, "SetPoints", "HiLim") == "lb",
            "reads the unit a device template states for a declared group and element");
        Expect(CygNetDataGroupSetpoint.FindElementUnit(TemplateXml, "SetPoints", "NoSuchElement") is null &&
            CygNetDataGroupSetpoint.FindElementUnit(TemplateXml, "NoSuchGroup", "POLoadSP") is null &&
            CygNetDataGroupSetpoint.FindElementUnit(null, "SetPoints", "POLoadSP") is null,
            "a group, element or template the device does not have reports no unit, rather than guessing one");

        // Read rule: CygNet now declares the same generic setpoint capability ForeSite does.
        var rule = ShippedReadRules.Find(AdapterReadRules.CygNetKey)!;
        Expect(rule.ServesSetpoints && rule.ServesSetpoint("SetPoints:POLoadSP", AdapterReadRules.EngineeringSetpointCapability) &&
            !rule.ServesSetpoint("not valid", AdapterReadRules.EngineeringSetpointCapability) &&
            !rule.ServesSetpoint("SetPoints:POLoadSP", AdapterReadRules.EngineeringCurrentCapability),
            "CygNet's read rule serves any valid Group:Element / Group#Ordinal:Element declaration under the setpoint capability only");

        // End-to-end dispatch through CygNetAdapter.ReadSetpointAsync, using the offline stub (no native CygNet calls).
        var client = new StubCygNetClient();
        var connection = new CygNetConnection(27212, "CYG_DEMO", "UIS");
        var value = await CygNetAdapter.ReadSetpointAsync(client, connection, "CYG_DEMO.UIS::WELL_001", "SetPoints:POLoadSP");
        Expect(value is { Value: 82m, Unit: "%", Quality: "Uncertain", Source: CygNetDataGroupSetpoint.Source, TimestampKind: CygNetDataGroupSetpoint.TimestampKind },
            "a declared setpoint reads through the Gateway data provider to the installed DDS backend");

        await ExpectFailure("CYGNET_SETPOINT_QUANTITY_INVALID",
            () => CygNetAdapter.ReadSetpointAsync(client, connection, "CYG_DEMO.UIS::WELL_001", "Not Valid"),
            "an unparseable setpoint declaration is refused before any CygNet call");
        await ExpectFailure("CYGNET_FACILITY_INVALID",
            () => CygNetAdapter.ReadSetpointAsync(client, connection, "WELL_001", "SetPoints:POLoadSP"),
            "an external id that is not a facility tag this connection can read is refused");
        await ExpectFailure("CYGNET_SETPOINT_DEVICE_NOT_FOUND",
            () => CygNetAdapter.ReadSetpointAsync(client, connection, "CYG_DEMO.UIS::WELL_006", "SetPoints:POLoadSP"),
            "a facility with no DDS device fails with a stable code, not a crash");
        await ExpectFailure("EXECUTION_INPUT_SETPOINT_MISSING",
            () => CygNetAdapter.ReadSetpointAsync(client, connection, "CYG_DEMO.UIS::WELL_001", "SetPoints:Missing"),
            "a declared element the data group does not have is reported as missing, not as an error");
        await ExpectFailure("CYGNET_SETPOINT_UNSUPPORTED",
            () => CygNetAdapter.ReadSetpointAsync(new CygNetUnconfiguredClient(), connection, "CYG_DEMO.UIS::WELL_001", "SetPoints:POLoadSP"),
            "a backend without data-group support is refused, never silently answered with a current-value read");

        // Descriptor: the capability and operation only appear once an installed backend actually offers data groups.
        Expect(!CygNetAdapter.Describe(client: null).ReadOperations().Any(operation => operation.Key == CygNetAdapter.SetpointOperationKey),
            "no backend means no setpoint operation is advertised");
        Expect(CygNetAdapter.Describe(client).ReadOperations().Any(operation =>
                operation.Key == CygNetAdapter.SetpointOperationKey && operation.CapabilityId == AdapterReadRules.EngineeringSetpointCapability),
            "an installed data-group backend advertises the generic setpoint read");

        Console.WriteLine("CygNet setpoints: transaction/template parsing, the shared read rule and Gateway dispatch (happy path and every declared error) passed offline.");
    }

    private static async Task ExpectFailure(string code, Func<Task> act, string message)
    {
        try
        {
            await act();
        }
        catch (WellSiteAutoPilotException error)
        {
            if (error.Code == code) return;
            throw new InvalidOperationException($"CygNet setpoint check failed: {message} (expected code {code}, got {error.Code})");
        }
        throw new InvalidOperationException($"CygNet setpoint check failed: {message} (expected code {code}, but it succeeded)");
    }

    private static void Expect(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException("CygNet setpoint check failed: " + message);
    }
}
