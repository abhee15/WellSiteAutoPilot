using System.Collections.Concurrent;
using System.Runtime.ExceptionServices;
using WellSiteAutoPilot.Integration.Contracts.Providers;
using WellSiteAutoPilot.Integration.CygNet.Adapter;
using ICygNetClient = WellSiteAutoPilot.Integration.CygNet.Adapter.ICygNetClient;

namespace WellSiteAutoPilot.Integration.CygNet;

/// <summary>
/// <see cref="ICygNetClient"/> over the CygNet API installed on the Gateway's server (see <see cref="CygNetRuntime"/>).
/// The connection may name one owning facility service (for example UIS); without one, every facility service in the domain is used. The facility records live in the FAC service
/// associated with each. Current values come from the realtime client through <see cref="CygNetCurrentDataProvider"/>, with the
/// domain and the point map taken from the connection. A server without CygNet reports <see cref="CygNetNotInstalledException"/>.
/// </summary>
public sealed partial class CygNetApiClient : ICygNetClient
{
    /// <summary>Facilities read in one discovery. A larger service is reported as truncated, never as complete.</summary>
    private const int MaximumFacilities = 5000;
    private const int PageSize = 250;
    private static readonly TimeSpan Budget = TimeSpan.FromSeconds(60);

    // The FAC service behind a connection's owning service does not change while the Gateway runs.
    private static readonly ConcurrentDictionary<string, object> FacilityClients = new(StringComparer.OrdinalIgnoreCase);

    public Task<IReadOnlyList<CygNetFacilityTag>> CheckAsync(CygNetConnection connection, CancellationToken cancellationToken) =>
        Run(connection, () =>
        {
            // Proves the facility service answers and the site.service pair has facilities, not just that FAC resolves.
            var tags = new List<CygNetFacilityTag>();
            Exception? failure = null;
            foreach (var service in Services(connection))
            {
                try { tags.AddRange(FacilityTags(connection, service)); }
                catch (Exception error) when (connection.ScopeSiteService is null && error is not OperationCanceledException) { failure = error; }
            }
            // A domain lists services that may be unreachable from here; only a domain where none answered is a failed check.
            if (tags.Count == 0 && failure is not null) ExceptionDispatchInfo.Capture(failure).Throw();
            if (tags.Count == 0)
                throw new CygNetUnavailableException($"{connection.ScopeSiteService ?? "The facility services"} has no facilities in domain {connection.Domain}. Check the site and service.");
            return (IReadOnlyList<CygNetFacilityTag>)CygNetFreshness.Pick(
                tags.OrderBy(tag => tag.ToString(), StringComparer.OrdinalIgnoreCase).ToArray());
        }, cancellationToken);

    public Task<CygNetFacilityList> ListFacilitiesAsync(CygNetConnection connection, CancellationToken cancellationToken) =>
        Run(connection, () =>
        {
            var runtime = CygNetRuntime.Require();
            var result = new List<CygNetFacility>();
            var truncated = false;
            var unreadable = new List<string>();
            Exception? failure = null;
            foreach (var service in Services(connection))
            {
                cancellationToken.ThrowIfCancellationRequested();
                List<CygNetFacilityTag> wanted;
                dynamic client;
                try
                {
                    client = FacilityClient(connection.Domain, service.SiteService);
                    wanted = FacilityTags(connection, service).Where(connection.Allows).ToList();
                }
                catch (Exception error) when (connection.ScopeSiteService is null && error is not OperationCanceledException)
                {
                    failure = error;
                    unreadable.Add(service.SiteService);
                    continue;
                }
                var room = MaximumFacilities - result.Count;
                truncated |= wanted.Count > room;
                foreach (var page in wanted.Take(room).Chunk(PageSize))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    foreach (dynamic record in client.ReadFacilityRecords(
                                 (dynamic)runtime.FacilityTagList(page.Select(tag => runtime.FacilityTag(tag.SiteService + "::" + tag.Id))), CancellationToken.None))
                        result.Add(new CygNetFacility(new CygNetFacilityTag(service.Site, service.Service, (string)record.Tag.FacilityId),
                            (string?)record.Description, (string?)record.Type, (string?)record.Category));
                }
            }
            if (result.Count == 0 && failure is not null) ExceptionDispatchInfo.Capture(failure).Throw();
            return new CygNetFacilityList(result, truncated, unreadable);
        }, cancellationToken);

    public async Task<EngineeringValue> ReadCurrentAsync(
        CygNetConnection connection, CygNetFacilityTag facility, string quantity, CancellationToken cancellationToken)
    {
        var quantities = new Dictionary<string, CygNetQuantityMapping>(CygNetProviderOptions.DefaultQuantities, StringComparer.OrdinalIgnoreCase);
        foreach (var (name, mapping) in connection.PointMap ?? new Dictionary<string, CygNetPointMapping>())
            quantities[name] = new CygNetQuantityMapping(mapping.Udc, mapping.Unit);
        return await new CygNetCurrentDataProvider(new CygNetProviderOptions((ushort)connection.Domain, quantities))
            .GetCurrentAsync(facility.ToString(), quantity, cancellationToken);
    }

    // The scoped service, or every facility service the domain's directory lists.
    private static List<(string Site, string Service, string SiteService)> Services(CygNetConnection connection)
    {
        if (connection.Site is { } site && connection.Service is { } service)
            return [(site, service, $"{site}.{service}")];
        var services = CygNetRuntime.Require().FacilityServices((ushort)connection.Domain);
        return services.Select(entry => (entry.Site, entry.Service, $"{entry.Site}.{entry.Service}")).ToList();
    }

    private static IEnumerable<CygNetFacilityTag> FacilityTags(CygNetConnection connection, (string Site, string Service, string SiteService) service)
    {
        // Site and service come from the CygNet directory or from settings restricted to letters, digits, underscore and hyphen.
        var query = $"facility_site = '{service.Site}' AND facility_service = '{service.Service}'";
        return ((IEnumerable<dynamic>)FacilityClient(connection.Domain, service.SiteService).GetFacilityTagList(query, CancellationToken.None))
            .Select(tag => new CygNetFacilityTag(service.Site, service.Service, (string)tag.FacilityId));
    }

    private static dynamic FacilityClient(int domain, string siteService)
    {
        var runtime = CygNetRuntime.Require();
        return FacilityClients.GetOrAdd($"{domain}/{siteService}", _ =>
            runtime.FacilityClient(runtime.AssociatedService(Service(runtime, domain, siteService), "FAC")));
    }

    private static object Service(CygNetRuntime runtime, int domain, string siteService)
    {
        var parts = siteService.Split('.');
        return runtime.Service((ushort)domain, parts[0], parts[1]);
    }

    private static object Service(CygNetRuntime runtime, CygNetFacilityTag facility, int domain) =>
        runtime.Service((ushort)domain, facility.Site, facility.Service);
    // The CygNet API is synchronous and cannot be cancelled: run it off the caller's thread and bound the wait.
    // The gate keeps a call that never returns from piling up blocked threads: it holds its slot until it ends.
    private static async Task<T> Run<T>(CygNetConnection connection, Func<T> work, CancellationToken cancellationToken, TimeSpan? budget = null, string? siteService = null)
    {
        try
        {
            return await CygNetCallGate.Shared.RunAsync(
                $"{connection.Domain}/{siteService ?? connection.ScopeSiteService ?? "*"}", work, budget ?? Budget, cancellationToken);
        }
        catch (TimeoutException)
        {
            throw new CygNetConnectionException(connection.Domain);
        }
        catch (CygNetBusyException)
        {
            throw new CygNetConnectionException(connection.Domain);
        }
        catch (Exception error)
        {
            var cause = CygNetRuntime.Unwrap(error);
            // CygNet reports an unknown domain, an unknown site.service and an unreachable server alike: it cannot resolve the facility service.
            if (CygNetRuntime.IsMessagingFailure(cause))
                throw new CygNetConnectionException(connection.Domain, siteService ?? connection.ScopeSiteService, cause);
            if (cause is System.Net.Sockets.SocketException or System.IO.IOException)
                throw new CygNetConnectionException(connection.Domain);
            if (ReferenceEquals(cause, error))
                throw;
            ExceptionDispatchInfo.Capture(cause).Throw();
            throw;
        }
    }
}
