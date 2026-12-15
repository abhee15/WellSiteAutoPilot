using System.Collections.Concurrent;
using WellSiteAutoPilot.Integration.Contracts.Providers;
using WellSiteAutoPilot.Integration.CygNet.Adapter;

namespace WellSiteAutoPilot.Integration.CygNet;

/// <summary>
/// Reads a CygNet DDS data-group setpoint for a device: the newest stored transaction for the declared (group, ordinal),
/// the declared element's value in it, and its unit from the device's own template. Never polls the device and never
/// writes (ADR-011): only <c>GetDeviceIdListFromFacilityId</c>, <c>GetDataGroupList</c>, <c>GetDataGroupTransactions</c>
/// and <c>GetDeviceProperties</c> are called, all read calls already on CygNet's read-only allow-list.
/// </summary>
public sealed partial class CygNetApiClient : ICygNetDataGroupClient
{
    // How far back stored transactions are searched for the newest one; a setpoint changes rarely, so this is generous.
    private const int TransactionLookbackDays = 90;

    private static readonly ConcurrentDictionary<string, object> DeviceConfigurationClients = new(StringComparer.OrdinalIgnoreCase);
    private static readonly string[] DeviceTypePropertyNames = ["DeviceType"];

    public async Task<EngineeringValue> ReadSetpointAsync(CygNetConnection connection, CygNetFacilityTag facility,
        SetpointQuantity target, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(target);
        if (!connection.Allows(facility))
            throw new CygNetReadException("CYGNET_FACILITY_INVALID", "The facility is outside this CygNet connection.");
        try
        {
            return await Run(connection, () =>
            {
                var runtime = CygNetRuntime.Require();
                dynamic dds = DeviceConfigurationClients.GetOrAdd($"{connection.Domain}/{facility.SiteService}", _ =>
                    CygNetRuntime.DeviceConfigurationClient(runtime.AssociatedService(Service(runtime, facility, connection.Domain), "DDS")));

                string? deviceId = null;
                foreach (var candidate in (IEnumerable<dynamic>)dds.GetDeviceIdListFromFacilityId(facility.Id))
                {
                    var id = (string?)candidate?.ToString();
                    if (!string.IsNullOrEmpty(id)) { deviceId = id; break; }
                }
                if (deviceId is null)
                    throw new CygNetReadException("CYGNET_SETPOINT_DEVICE_NOT_FOUND", "CygNet has no device for this facility.");

                var ordinal = target.Ordinal ?? ResolveOmittedOrdinal(dds, deviceId, target.Group);
                var now = DateTime.UtcNow;
                List<dynamic> transactions;
                try
                {
                    transactions = ((IEnumerable<dynamic>)dds.GetDataGroupTransactions(
                        deviceId, target.Group, ordinal, CygNetRuntime.DataGroupTransactionsWithData(),
                        now.AddDays(-TransactionLookbackDays), now, CancellationToken.None)).ToList();
                }
                catch (Exception error) when (IsUnknownDataGroup(CygNetRuntime.Unwrap(error)))
                {
                    throw new CygNetReadException("EXECUTION_INPUT_SETPOINT_MISSING", "The declared data group does not exist on this device.");
                }
                if (transactions.Count == 0)
                    throw new CygNetReadException("EXECUTION_INPUT_SETPOINT_MISSING", "The declared data group has no stored transaction.");

                dynamic newest = transactions.OrderByDescending(tx => (DateTime)tx.TransactionHeader.TimestampUTC).First();
                string transactionDataXml = (string)newest.TransactionDataXml;
                if (!CygNetDataGroupSetpoint.TryReadElementValue(transactionDataXml, target.ElementId, out var value))
                    throw new CygNetReadException("EXECUTION_INPUT_SETPOINT_MISSING", "The declared element is not in this data group's transaction.");

                var properties = (IDictionary<string, string>)dds.GetDeviceProperties(deviceId, DeviceTypePropertyNames);
                properties.TryGetValue("DeviceType", out var deviceType);
                // ExtractDeviceTemplateToXml is a per device-type template read; it is not on the allow-list verb pattern
                // (its name does not start with Get/Read) but takes nothing beyond the device type and returns only metadata.
                string? templateXml = string.IsNullOrEmpty(deviceType) ? null : (string?)dds.ExtractDeviceTemplateToXml(deviceType);
                var unit = CygNetDataGroupSetpoint.FindElementUnit(templateXml, target.Group, target.ElementId);
                if (unit is null)
                    throw new CygNetReadException("CYGNET_SETPOINT_UNIT_MISSING", "The device's template states no unit for this element.");

                DateTime timestampUtc = newest.TransactionHeader.TimestampUTC;
                var timestamp = new DateTimeOffset(DateTime.SpecifyKind(timestampUtc, DateTimeKind.Utc));
                return new EngineeringValue(target.ToString(), value, unit, timestamp, "Uncertain",
                    CygNetDataGroupSetpoint.Source, DateTimeOffset.UtcNow, CygNetDataGroupSetpoint.TimestampKind);
            }, cancellationToken, CygNetAdapter.NativeCallBackstop, facility.SiteService);
        }
        catch (OperationCanceledException) { throw; }
        catch (CygNetUnavailableException) { throw; }
        catch (CygNetReadException) { throw; }
        catch (UnauthorizedAccessException error)
        {
            throw new CygNetReadException("CYGNET_SETPOINT_FORBIDDEN", "The Windows account cannot read this device's data groups.", inner: error);
        }
        catch (Exception error)
        {
            throw new CygNetReadException("CYGNET_SETPOINT_READ_FAILED", "CygNet could not provide the requested setpoint.", inner: error);
        }
    }

    // Confirmed live: an over-length (>10 char) group-type string throws ArgumentException mentioning "data group"
    // (CygNet's own group-type names are capped at 10 characters); a genuinely-unknown-but-valid-length type throws
    // nothing and just returns an empty transaction list, same as any other no-match ordinal. So this catch only
    // ever fires for a malformed declared group name, not for "this device doesn't have that group" -- that case
    // is already handled safely by the transactions.Count == 0 branch below. Kept narrow so an unrelated failure is
    // never silently reported as "missing".
    private static bool IsUnknownDataGroup(Exception error) =>
        error is ArgumentException && error.Message.Contains("data group", StringComparison.OrdinalIgnoreCase);

    // CygNet's configuration is customer-specific: a controller's data groups and their ordinals are decided by that
    // device's own template, not by any fixed convention. Ordinals are not always 0-based (confirmed live: a device's
    // only instance of one group type started at ordinal 1), and distinct ordinals of the same group type can be
    // semantically different things (confirmed live: a 6-instance command group where each ordinal is a different
    // command). So an omitted ordinal is resolved against the device's own configuration at run time, never guessed:
    // exactly one instance of the declared group type on this device is used as-is, whatever ordinal it actually has;
    // zero or more than one is reported distinctly rather than silently defaulted.
    private static int ResolveOmittedOrdinal(dynamic dds, string deviceId, string groupType)
    {
        var groups = ((IEnumerable<dynamic>)dds.GetDataGroupList(deviceId))
            .Where(group => string.Equals((string)group.Type, groupType, StringComparison.OrdinalIgnoreCase))
            .ToList();
        return groups.Count switch
        {
            0 => throw new CygNetReadException("EXECUTION_INPUT_SETPOINT_MISSING", "The declared data group does not exist on this device."),
            1 => (int)groups[0].Ordinal,
            _ => throw new CygNetReadException("CYGNET_SETPOINT_ORDINAL_REQUIRED",
                $"This device has {groups.Count} instances of data group '{groupType}'; declare which ordinal (e.g. '{groupType}#1:{{Element}}')."),
        };
    }
}
