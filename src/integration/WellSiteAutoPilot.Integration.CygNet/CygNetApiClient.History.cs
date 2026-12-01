using WellSiteAutoPilot.Integration.Contracts.Providers;
using WellSiteAutoPilot.Integration.CygNet.Adapter;

namespace WellSiteAutoPilot.Integration.CygNet;

public sealed partial class CygNetApiClient : ICygNetHistoryClient
{
    // Validated live on CYG_DEMO.UIS RPOC_0001: 96 entries over two days at 30 minutes.
    private static class Historians
    {
        public static readonly System.Collections.Concurrent.ConcurrentDictionary<string, object> Clients =
            new(StringComparer.OrdinalIgnoreCase);
    }

    public async Task<HistoricalReadResult> ReadHistoryAsync(CygNetConnection connection, CygNetFacilityTag facility,
        HistoricalReadRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(connection);
        HistoricalReadLimits.Validate(request);
        cancellationToken.ThrowIfCancellationRequested();
        if (!AdapterReadRules.IsPointName(request.Quantity) ||
            !string.Equals(facility.ToString(), request.AssetExternalId, StringComparison.OrdinalIgnoreCase) || !connection.Allows(facility))
            throw new CygNetReadException("CYGNET_HISTORY_SCOPE_INVALID", "The history request does not match this connection and facility.");
        var mapping = connection.PointMap?.TryGetValue(request.Quantity, out var local) == true
            ? local : CygNetProviderOptions.DefaultQuantities.TryGetValue(request.Quantity, out var configured)
                ? new CygNetPointMapping(configured.Udc, configured.Unit) : new CygNetPointMapping(request.Quantity, string.Empty);
        if (mapping.Udc.Length is 0 or > 32 ||
            mapping.Udc.Any(character => !char.IsAsciiLetterOrDigit(character) && character is not '_' and not '-'))
            throw new CygNetReadException("CYGNET_QUANTITY_UNSUPPORTED", "The requested quantity has no valid point mapping.");
        try
        {
            return await Run(connection, () =>
            {
                var runtime = CygNetRuntime.Require();
                dynamic historian = Historians.Clients.GetOrAdd($"{connection.Domain}/{facility.SiteService}", _ =>
                    runtime.HistorianClient(runtime.AssociatedService(Service(runtime, facility, connection.Domain), "VHS")));
                var name = runtime.HistorianName($"{facility.SiteService}:{facility.Id}_{mapping.Udc}");
                var unit = mapping.Unit;
                if (unit.Length == 0)
                {
                    // An unmapped point reports its own unit, as a current read of it does.
                    dynamic points = PointConfigurationClients.GetOrAdd($"{connection.Domain}/{facility.SiteService}", _ =>
                        CygNetRuntime.PointConfigurationClient(runtime.AssociatedService(Service(runtime, facility, connection.Domain), "PNT")));
                    dynamic record = points.ReadPointRecord((dynamic)runtime.PointTag(runtime.FacilityTag(facility.ToString()), mapping.Udc));
                    unit = CygNetUnits.Source((string?)record.PrimaryUnits);
                }
                IEnumerable<CygNetHistoryEntry> Entries()
                {
                    foreach (dynamic entry in historian.GetHistoricalEntriesReverse(name, request.StartUtc.UtcDateTime, request.EndUtc.UtcDateTime, false))
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        var kind = (string)entry.ValueType.ToString() switch
                        {
                            "Double" => CygNetHistoryValueKind.FloatingPoint,
                            "Int64" => CygNetHistoryValueKind.SignedInteger,
                            "UTF8" => CygNetHistoryValueKind.Text,
                            _ => throw new CygNetReadException("CYGNET_HISTORY_TYPE_UNSUPPORTED", "The historian entry is not a supported numeric type.")
                        };
                        yield return new((DateTime)entry.Timestamp, kind, (byte[])entry.Value, (string)entry.BaseStatus.ToString());
                    }
                }
                return CygNetHistoryValues.ProjectReverse(request, unit, mapping.Udc, Entries(), cancellationToken: cancellationToken);
            }, cancellationToken, CygNetAdapter.NativeCallBackstop, facility.SiteService);
        }
        catch (OperationCanceledException) { throw; }
        catch (CygNetReadException) { throw; }
        catch (CygNetUnavailableException) { throw; }
        catch (UnauthorizedAccessException error)
        {
            throw new CygNetReadException("CYGNET_HISTORY_FORBIDDEN", "The Windows account cannot read this history.", inner: error);
        }
        catch (Exception error)
        {
            throw new CygNetReadException("CYGNET_HISTORY_READ_FAILED", "CygNet could not provide the requested history.", inner: error);
        }
    }
}
