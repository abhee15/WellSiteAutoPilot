using System.Security;
using Microsoft.Win32;
using WellSiteAutoPilot.Integration.CygNet.Adapter;

namespace WellSiteAutoPilot.Integration.CygNet;

/// <summary>
/// Reads which domains the CygNet client on this machine already knows (the ones CygConn lists), without changing anything.
/// A domain counts only when an ARS address is on record for it. A profile this account cannot read is skipped.
/// </summary>
public static class CygNetRegistryDomains
{
    private const string DomainsPath = @"SOFTWARE\Visual Systems, Inc.\CygNet\Domains";
    private const string DomainsPath32 = @"SOFTWARE\WOW6432Node\Visual Systems, Inc.\CygNet\Domains";
    private static readonly string[] ArsValues = ["ForcedArs", "PreferredArs", "LastArsConnected"];

    public static IReadOnlyList<CygNetHostDomain> Read()
    {
        if (!OperatingSystem.IsWindows())
            return [];
        var entries = new List<CygNetDomainEntry>();
        Scan(RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64), DomainsPath, CygNetHostDomains.MachineScope, entries);
        Scan(RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry32), DomainsPath32, CygNetHostDomains.MachineScope, entries);
        Scan(Registry.CurrentUser, DomainsPath, CygNetHostDomains.UserScope, entries);
        foreach (var profile in ReadableUserProfiles())
            Scan(Registry.Users, profile + "\\" + DomainsPath, CygNetHostDomains.UserScope, entries);
        return CygNetHostDomains.Collect(entries);
    }

    private static string[] ReadableUserProfiles()
    {
        try
        {
            return [.. Registry.Users.GetSubKeyNames().Where(name => name.StartsWith("S-1-5-21", StringComparison.Ordinal) && !name.EndsWith("_Classes", StringComparison.Ordinal))];
        }
        catch (Exception error) when (error is SecurityException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    private static void Scan(RegistryKey root, string path, string scope, List<CygNetDomainEntry> entries)
    {
        try
        {
            using var domains = root.OpenSubKey(path);
            if (domains is null)
                return;
            foreach (var id in domains.GetSubKeyNames())
            {
                using var key = domains.OpenSubKey(id);
                var ars = ArsValues.Select(name => key?.GetValue(name)?.ToString()).FirstOrDefault(value => !string.IsNullOrWhiteSpace(value));
                entries.Add(new CygNetDomainEntry(scope, id, ars));
            }
        }
        catch (Exception error) when (error is SecurityException or UnauthorizedAccessException)
        {
            // This account cannot read that profile; the domains it holds are simply not offered.
        }
    }
}
