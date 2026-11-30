using System.Collections;
using WellSiteAutoPilot.Integration.CygNet.Adapter;

namespace WellSiteAutoPilot.Integration.CygNet;

public sealed partial class CygNetApiClient : ICygNetAlarmClient
{
    public async Task<CygNetPointAlarmBatch> ReadPointAlarmsAsync(CygNetConnection connection, CygNetFacilityTag facility, string udc,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(connection);
        cancellationToken.ThrowIfCancellationRequested();
        if (!connection.Allows(facility) || !CygNetPointCatalog.IsUdc(udc))
            throw new CygNetReadException("CYGNET_ALARM_SCOPE_INVALID", "The point is outside this CygNet connection.");

        var facilityTag = facility.ToString();
        try
        {
            return await Run(connection, () =>
            {
                var (_, records) = GetPointAlarmRecords(connection, facility, udc);
                var alarms = new List<CygNetPointAlarm>();
                foreach (dynamic record in records)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (alarms.Count == CygNetActiveAlarms.MaximumRecords)
                        return new CygNetPointAlarmBatch(facilityTag, udc, alarms, Truncated: true);

                    object tag = record.Tag;
                    if (!string.Equals((string)((dynamic)tag).UDC, udc, StringComparison.OrdinalIgnoreCase) ||
                        !CygNetActiveAlarms.MatchesScopedPointTag(facilityTag, udc, tag.ToString()))
                        throw new CygNetReadException("CYGNET_ALARM_IDENTITY_MISMATCH", "CAS returned a record for an unverified point.");

                    alarms.Add(new((bool)record.IsSet, (int)record.AlarmPriority, (DateTime)record.ReportedTime));
                }
                return new CygNetPointAlarmBatch(facilityTag, udc, alarms, Truncated: false);
            }, cancellationToken, TimeSpan.FromSeconds(15), facility.SiteService);
        }
        catch (OperationCanceledException) { throw; }
        catch (CygNetUnavailableException) { throw; }
        catch (CygNetReadException) { throw; }
        catch (UnauthorizedAccessException) { throw; }
        catch (Exception error)
        {
            throw new CygNetReadException("CYGNET_CAS_READ_FAILED", "CygNet CAS could not provide the requested point records.", inner: error);
        }
    }

    private static (object Requested, IEnumerable Records) GetPointAlarmRecords(CygNetConnection connection, CygNetFacilityTag facility, string udc)
    {
        var runtime = CygNetRuntime.Require();
        var requested = runtime.PointTag(runtime.FacilityTag(facility.ToString()), udc);
        dynamic alarms = CygNetRuntime.AlarmClient(runtime.AssociatedService(Service(runtime, facility, connection.Domain), "CAS"));
        return (requested, (IEnumerable)alarms.GetAlarmsForPoints((dynamic)runtime.PointTagList([requested])));
    }
}
