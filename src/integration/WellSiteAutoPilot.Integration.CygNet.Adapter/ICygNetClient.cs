using WellSiteAutoPilot.Integration.Contracts.Providers;

namespace WellSiteAutoPilot.Integration.CygNet.Adapter;

/// <summary>The CygNet point (UDC on the facility) that serves one logical quantity, and its engineering unit.</summary>
public sealed record CygNetPointMapping(string Udc, string Unit);

/// <summary>A facility's full CygNet tag, SITE.SERVICE::FACILITYID: the facility service that owns it and its id there.</summary>
public readonly record struct CygNetFacilityTag(string Site, string Service, string Id)
{
    /// <summary>CygNet's own spelling of the owning service, for example SITE1.UIS.</summary>
    public string SiteService => Site + "." + Service;

    public override string ToString() => SiteService + "::" + Id;

    /// <summary>Reads SITE.SERVICE::FACILITYID. False for anything else, including an id with separators, wildcards or control characters.</summary>
    public static bool TryParse(string? text, out CygNetFacilityTag tag)
    {
        tag = default;
        if (text is null || text.Length > CygNetAdapter.MaximumFacilityTagLength) return false;
        var split = text.IndexOf("::", StringComparison.Ordinal);
        if (split < 0) return false;
        var service = text[..split].Split('.');
        var id = text[(split + 2)..];
        if (service.Length != 2 || !CygNetAdapter.IsName(service[0]) || !CygNetAdapter.IsName(service[1]) || !CygNetPointCatalog.IsFacilityId(id))
            return false;
        tag = new CygNetFacilityTag(service[0], service[1], id);
        return true;
    }
}

/// <summary>
/// A CygNet domain, optionally narrowed to one facility service (<see cref="Site"/> and <see cref="Service"/> both set or both null).
/// Without that scope every facility service the domain reports is read. <see cref="PointMap"/> optionally overrides which point
/// serves a quantity for this connection.
/// </summary>
public sealed record CygNetConnection(
    int Domain, string? Site = null, string? Service = null, string? FacilityFilter = null,
    IReadOnlyDictionary<string, CygNetPointMapping>? PointMap = null)
{
    /// <summary>The one facility service this connection is limited to, for example SITE1.UIS, or null for the whole domain.</summary>
    public string? ScopeSiteService => Site is null || Service is null ? null : Site + "." + Service;

    /// <summary>The tag when it names a facility this connection may read: inside its service scope and matching its facility filter.</summary>
    public bool TryResolve(string? externalId, out CygNetFacilityTag tag) =>
        CygNetFacilityTag.TryParse(externalId, out tag) && Allows(tag);

    public bool Allows(CygNetFacilityTag tag) =>
        CygNetAdapter.IsName(tag.Site) && CygNetAdapter.IsName(tag.Service) && CygNetPointCatalog.IsFacilityId(tag.Id) &&
        (ScopeSiteService is null || string.Equals(ScopeSiteService, tag.SiteService, StringComparison.OrdinalIgnoreCase)) &&
        (FacilityFilter is not { } filter || CygNetAdapter.Matches(filter, tag.Id));
}

/// <summary>A facility as CygNet reports it. Only the tag is required; <see cref="Category"/> is the CygNet facility category, used to group assets.</summary>
public sealed record CygNetFacility(CygNetFacilityTag Tag, string? Description = null, string? Type = null, string? Category = null);

/// <summary><see cref="Truncated"/> is true when the client stopped before the end of the service's facilities.</summary>
public sealed record CygNetFacilityList(IReadOnlyList<CygNetFacility> Facilities, bool Truncated = false, IReadOnlyList<string>? UnreadableServices = null);

/// <summary>
/// The CygNet libraries sit behind this seam, so everything above it is built and tested without them. Implementations
/// throw <see cref="CygNetUnavailableException"/> (worded for a person), <see cref="UnauthorizedAccessException"/> or
/// <see cref="CygNetReadException"/>; anything else is treated as an unexplained failure and never shown verbatim.
/// </summary>
public interface ICygNetClient
{
    /// <summary>Reaches the domain's facility services (or the connection's one service). Throws when it cannot.</summary>
    /// <remarks>Returns some facility tags (after the connection's filter) for the caller to sample reads on.</remarks>
    Task<IReadOnlyList<CygNetFacilityTag>> CheckAsync(CygNetConnection connection, CancellationToken cancellationToken);

    Task<CygNetFacilityList> ListFacilitiesAsync(CygNetConnection connection, CancellationToken cancellationToken);

    /// <summary>Reads one current value. <paramref name="quantity"/> is the logical quantity; the client decides which point serves it.</summary>
    Task<EngineeringValue> ReadCurrentAsync(
        CygNetConnection connection, CygNetFacilityTag facility, string quantity, CancellationToken cancellationToken);
}

/// <summary>A reason the connection cannot be used that is already worded for a person.</summary>
public class CygNetUnavailableException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>The CygNet system could not be reached from this Gateway (network, timeout or no answer).</summary>
public sealed class CygNetConnectionException(int domain, string? siteService = null, Exception? inner = null) : CygNetUnavailableException(
    siteService is null
        ? $"Connection error: a connection to CygNet domain {domain} cannot be established from this Integration Gateway. " +
          "Check that the CygNet server is running and reachable from this machine."
        : $"Connection error: a connection to {siteService} in CygNet domain {domain} cannot be established from this Integration Gateway. " +
          $"Check that the CygNet server is running and reachable from this machine, that domain {domain} is registered on this machine, " +
          "and that the site.service name is correct.", inner);

/// <summary>CygNet is not installed on the machine running this Gateway, so no CygNet domain can be reached from it.</summary>
public sealed class CygNetNotInstalledException(string? folder = null, Exception? inner = null) : CygNetUnavailableException(
    folder is null
        ? "CygNet is not installed on the server running this Integration Gateway, so it cannot connect to a CygNet domain. " +
          "Install the CygNet client components on that server (WSA does not install CygNet). If CygNet is installed in a non-standard folder, " +
          "set CygNet:LibraryPath for the Gateway (or CYGNET_LIBRARY_PATH) to the folder that holds the CygNet API."
        : $"The CygNet API found in {folder} on the server running this Integration Gateway could not be loaded, so it cannot connect to a CygNet domain. " +
          "Check that the CygNet client components are installed completely and are 64-bit.", inner);

/// <summary>A failed read with a stable code and a fixed safe sentence.</summary>
public sealed class CygNetReadException(string code, string message, bool retryable = false, Exception? inner = null)
    : Exception(message, inner)
{
    public string Code { get; } = code;
    public bool Retryable { get; } = retryable;
}

/// <summary>Used where CygNet cannot run at all (a non-Windows Gateway): every call says so, plainly.</summary>
public sealed class CygNetUnconfiguredClient : ICygNetClient
{
    public const string Message =
        "CygNet connections need an Integration Gateway running on Windows on a server that has CygNet installed. " +
        "This Gateway cannot reach a CygNet domain.";

    public Task<IReadOnlyList<CygNetFacilityTag>> CheckAsync(CygNetConnection connection, CancellationToken cancellationToken) =>
        Task.FromException<IReadOnlyList<CygNetFacilityTag>>(new CygNetUnavailableException(Message));

    public Task<CygNetFacilityList> ListFacilitiesAsync(CygNetConnection connection, CancellationToken cancellationToken) =>
        Task.FromException<CygNetFacilityList>(new CygNetUnavailableException(Message));

    public Task<EngineeringValue> ReadCurrentAsync(
        CygNetConnection connection, CygNetFacilityTag facility, string quantity, CancellationToken cancellationToken) =>
        Task.FromException<EngineeringValue>(new CygNetReadException("CYGNET_BACKEND_UNCONFIGURED", Message));
}
