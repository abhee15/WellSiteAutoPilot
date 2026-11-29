using System.Collections.Concurrent;
using WellSiteAutoPilot.Integration.CygNet.Adapter;

namespace WellSiteAutoPilot.Integration.CygNet;

public sealed partial class CygNetApiClient : ICygNetPointCatalogClient
{
    private static readonly ConcurrentDictionary<string, object> PointConfigurationClients = new(StringComparer.OrdinalIgnoreCase);

    public async Task<CygNetPointList> ListPointsAsync(CygNetConnection connection, string facilityId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(connection);
        cancellationToken.ThrowIfCancellationRequested();
        if (!CygNetPointCatalog.IsFacilityId(facilityId) ||
            connection.TagFor(facilityId).Length > CygNetAdapter.MaximumFacilityTagLength ||
            connection.FacilityFilter is { } filter && !CygNetAdapter.Matches(filter, facilityId))
            throw new CygNetReadException("CYGNET_FACILITY_INVALID", "The facility is outside this CygNet connection.");

        try
        {
            return await Run(connection, () =>
            {
                var runtime = CygNetRuntime.Require();
                dynamic client = PointConfigurationClients.GetOrAdd($"{connection.Domain}/{connection.SiteService}", _ =>
                    CygNetRuntime.PointConfigurationClient(runtime.AssociatedService(Service(runtime, connection), "PNT")));
                var escapedService = connection.SiteService.Replace("'", "''", StringComparison.Ordinal);
                var escapedFacility = facilityId.Replace("'", "''", StringComparison.Ordinal);
                var query = $"siteservice = '{escapedService}' AND facilityid = '{escapedFacility}'";
                var facilityTag = connection.TagFor(facilityId);
                var facility = runtime.FacilityTag(facilityTag);
                var tags = new List<(string Udc, object Tag)>();
                foreach (dynamic tag in client.GetPointTagList(query, CancellationToken.None))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (tags.Count == CygNetPointCatalog.MaximumPoints)
                        return Describe(truncated: true);
                    var udc = (string)tag.UDC;
                    if (!CygNetPointCatalog.IsUdc(udc))
                        throw new CygNetReadException("CYGNET_CATALOG_RESPONSE_INVALID", "CygNet returned an invalid point code.");

                    // Use the authorized facility to construct the record key. A provider tag must never select another facility.
                    tags.Add((udc, runtime.PointTag(facility, udc)));
                }
                return Describe(truncated: false);

                // One batch call; reading the records one by one takes about 110 ms each, over a hundred points per facility.
                CygNetPointList Describe(bool truncated)
                {
                    var points = new List<CygNetPointMetadata>(tags.Count);
                    if (tags.Count > 0)
                    {
                        var byUdc = new Dictionary<string, dynamic>(StringComparer.OrdinalIgnoreCase);
                        foreach (dynamic record in client.ReadPointRecords((dynamic)runtime.PointTagList(tags.Select(item => item.Tag)), CancellationToken.None))
                            byUdc[(string)record.Tag.UDC] = record;
                        foreach (var (udc, _) in tags)
                            points.Add(byUdc.TryGetValue(udc, out var record)
                                ? new(udc, (string?)record.Description, (string?)record.PrimaryUnits)
                                : new(udc, null, null));
                    }
                    return new CygNetPointList(facilityTag, points, truncated);
                }
            }, cancellationToken, TimeSpan.FromSeconds(15));
        }
        catch (OperationCanceledException) { throw; }
        catch (CygNetUnavailableException) { throw; }
        catch (CygNetReadException) { throw; }
        catch (UnauthorizedAccessException) { throw; }
        catch (Exception error)
        {
            throw new CygNetReadException("CYGNET_CATALOG_READ_FAILED", "CygNet could not provide facility point metadata.", inner: error);
        }
    }
}
