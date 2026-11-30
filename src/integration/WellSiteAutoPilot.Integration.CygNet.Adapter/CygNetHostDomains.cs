using System.Globalization;

namespace WellSiteAutoPilot.Integration.CygNet.Adapter;

/// <summary>A CygNet domain this machine's CygNet client already knows how to reach. The ARS address is not part of the answer.</summary>
/// <param name="Domain">The domain number.</param>
/// <param name="Scope"><c>machine</c> when every account on the host knows it, <c>user</c> when only a user profile does.</param>
public sealed record CygNetHostDomain(int Domain, string Scope);

/// <summary>One domain entry as the host's CygNet client configuration holds it.</summary>
public sealed record CygNetDomainEntry(string Scope, string Id, string? Ars);

public static class CygNetHostDomains
{
    public const string MachineScope = "machine";
    public const string UserScope = "user";

    /// <summary>
    /// The usable domains among the entries: a valid domain number with a known ARS. A domain known at machine level is reported
    /// as such even when a user profile also holds it. Ordered by domain number.
    /// </summary>
    public static IReadOnlyList<CygNetHostDomain> Collect(IEnumerable<CygNetDomainEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        var found = new Dictionary<int, string>();
        foreach (var entry in entries)
        {
            if (string.IsNullOrWhiteSpace(entry.Ars) ||
                !int.TryParse(entry.Id, NumberStyles.None, CultureInfo.InvariantCulture, out var domain) || domain is < 1 or > 65534)
                continue;
            if (!found.TryGetValue(domain, out var scope) || (scope == UserScope && entry.Scope == MachineScope))
                found[domain] = entry.Scope == MachineScope ? MachineScope : UserScope;
        }
        return [.. found.OrderBy(pair => pair.Key).Select(pair => new CygNetHostDomain(pair.Key, pair.Value))];
    }
}
