using System.Collections;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Loader;
using WellSiteAutoPilot.Integration.CygNet.Adapter;

namespace WellSiteAutoPilot.Integration.CygNet;

/// <summary>
/// Late-bound access to the CygNet API installed on this machine. The libraries are loaded from the folder
/// <see cref="CygNetInstallLocator"/> finds, so the Gateway needs no CygNet files at build time and ships none.
/// Every method is synchronous and can block on the network: call it only through <see cref="CygNetCallGate"/>.
/// </summary>
internal sealed class CygNetRuntime
{
    private static readonly object Gate = new();
    private static CygNetRuntime? current;

    private readonly Type serviceInformation = Find("CygNet.API.Core.ServiceInformation", "CygNet.API.Core");
    private readonly Type domainSiteService = Find("CygNet.Data.Core.DomainSiteService", "CygNet.Data.Core");
    private readonly Type serviceStatus = Find("CygNet.Data.Core.ServiceStatus", "CygNet.Data.Core");
    private readonly Type serviceType = Find("CygNet.Data.Core.ServiceType", "CygNet.Data.Core");
    private readonly Type facilityTag = Find("CygNet.Data.Core.FacilityTag", "CygNet.Data.Core");
    private readonly Type pointTag = Find("CygNet.Data.Core.PointTag", "CygNet.Data.Core");
    private readonly Type facilityClient = Find("CygNet.API.Facilities.Client", "CygNet.API.Facilities");
    private readonly Type realtimeClient = Find("CygNet.API.Points.RealtimeClient", "CygNet.API.Points");
    private readonly Type historianClient = Find("CygNet.API.Historian.Client", "CygNet.API.Historian");
    private readonly Type historianName = Find("CygNet.Data.Historian.Name", "CygNet.Data.Historian");

    private CygNetRuntime(string folder)
    {
        Folder = folder;
    }

    public string Folder { get; }

    /// <summary>The CygNet runtime, or <see cref="CygNetNotInstalledException"/> when this machine has no CygNet API.</summary>
    public static CygNetRuntime Require()
    {
        lock (Gate)
        {
            if (current is not null)
                return current;
            var folder = CygNetInstallLocator.Locate() ?? throw new CygNetNotInstalledException();
            Attach(folder);
            try
            {
                current = new CygNetRuntime(folder);
            }
            catch (Exception error) when (error is FileNotFoundException or FileLoadException or BadImageFormatException or TypeLoadException)
            {
                throw new CygNetNotInstalledException(folder, error);
            }
            return current;
        }
    }

    // CygNet loads its "*64" assemblies and native Cx*64.dll libraries by name; they are in CygNet's folder, not ours.
    private static void Attach(string folder)
    {
        AssemblyLoadContext.Default.Resolving += (context, name) =>
        {
            var path = Path.Combine(folder, name.Name + ".dll");
            return name.Name is not null && File.Exists(path) ? context.LoadFromAssemblyPath(path) : null;
        };
        if (OperatingSystem.IsWindows())
            SetDllDirectory(folder);
    }

    [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool SetDllDirectory(string path);

    private static Type Find(string typeName, string assemblyName) =>
        Type.GetType($"{typeName}, {assemblyName}", throwOnError: true)!;

    /// <summary>The error a CygNet call raised, without the reflection wrapper.</summary>
    public static Exception Unwrap(Exception error) =>
        error is TargetInvocationException { InnerException: { } inner } ? Unwrap(inner) : error;

    /// <summary>CygNet reports an unknown domain, an unknown site.service and an unreachable server alike as a messaging failure.</summary>
    public static bool IsMessagingFailure(Exception error)
    {
        for (var type = Unwrap(error).GetType(); type is not null; type = type.BaseType)
            if (type.FullName == "CygNet.Data.Core.MessagingException")
                return true;
        return false;
    }

    /// <summary>The facility services (UIS) of a domain, as site.service names, from the domain's directory.</summary>
    public IReadOnlyList<(string Site, string Service)> FacilityServices(ushort domain)
    {
        // The directory call takes typed enumerations; the full value arrays are the typed ones, and the UIS filter is applied here.
        var listed = (IEnumerable<dynamic>)((dynamic)Activator.CreateInstance(serviceInformation)!).GetServiceList(
            domain, (dynamic)Enum.GetValues(serviceType), (dynamic)Enum.GetValues(serviceStatus));
        return listed
            .Where(entry => entry.ServiceType.ToString() == "UIS")
            .Select(entry => ((string)entry.SiteService.Site, (string)entry.SiteService.Service))
            .ToList();
    }
    public ushort AmbientDomain() => (ushort)((dynamic)Activator.CreateInstance(serviceInformation)!).GetAmbientDomain();

    public object Service(ushort domain, string site, string service) =>
        Activator.CreateInstance(domainSiteService, domain, site, service)!;

    /// <summary>The service of the given type (<c>FAC</c>, <c>PNT</c>, <c>VHS</c>, <c>CAS</c>) that belongs with the named service.</summary>
    public object AssociatedService(object service, string type) =>
        ((dynamic)Activator.CreateInstance(serviceInformation)!).GetAssociatedService((dynamic)service, (dynamic)Enum.Parse(serviceType, type));

    public dynamic FacilityClient(object facilityService) => Activator.CreateInstance(facilityClient, facilityService)!;

    public static object PointConfigurationClient(object configurationService) =>
        Activator.CreateInstance(Find("CygNet.API.Points.ConfigClient", "CygNet.API.Points"), configurationService)!;

    public static object AlarmClient(object alarmService) =>
        Activator.CreateInstance(Find("CygNet.API.Alarms.Client", "CygNet.API.Alarms"), alarmService)!;

    /// <summary>The DDS device configuration client (data groups, device templates) for a DDS service.</summary>
    public static object DeviceConfigurationClient(object deviceService) =>
        Activator.CreateInstance(Find("CygNet.API.Devices.ConfigClient", "CygNet.API.Devices"), deviceService)!;

    /// <summary><c>TransactionGetOptions.WithData</c>: data-group transaction history including each transaction's data.</summary>
    public static object DataGroupTransactionsWithData() =>
        Enum.Parse(Find("CygNet.Data.Devices.TransactionGetOptions", "CygNet.Data.Devices"), "WithData");

    public object PointTagList(IEnumerable<object> tags)
    {
        var list = (IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(pointTag))!;
        foreach (var tag in tags)
            list.Add(tag);
        return list;
    }

    public dynamic RealtimeClient(object service) => Activator.CreateInstance(realtimeClient, service)!;

    public dynamic HistorianClient(object historianService) => Activator.CreateInstance(historianClient, historianService)!;

    public object FacilityTag(string tag) => Activator.CreateInstance(facilityTag, tag)!;

    /// <summary>The service a facility tag names (its site.service) in the given domain.</summary>
    public object ServiceOf(ushort domain, object facility) =>
        Activator.CreateInstance(domainSiteService, domain, (object)((dynamic)facility).SiteService)!;

    public object PointTag(object facility, string udc) => Activator.CreateInstance(pointTag, facility, udc)!;

    public dynamic HistorianName(string id)
    {
        dynamic name = Activator.CreateInstance(historianName)!;
        name.ID = id;
        return name;
    }

    /// <summary>A <c>List&lt;FacilityTag&gt;</c>, the collection type the facility client's read methods take.</summary>
    public object FacilityTagList(IEnumerable<object> tags)
    {
        var list = (IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(facilityTag))!;
        foreach (var tag in tags)
            list.Add(tag);
        return list;
    }
}
