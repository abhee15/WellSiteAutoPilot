using System.Collections.Concurrent;
using System.Text.RegularExpressions;

namespace WellSiteAutoPilot.Integration.Contracts.Providers;

/// <summary>
/// A family of readings an adapter serves by name rather than from a fixed list: any quantity whose whole name matches
/// <paramref name="Pattern"/>, read with capability <paramref name="CapabilityId"/>. CygNet reads any point a facility names, and
/// ForeSite any field of its daily record and the count of one alarm type, so the provider, not shared code, says which names exist.
/// </summary>
public sealed record AdapterQuantityName(string CapabilityId, string Pattern);

/// <summary>
/// How a quantity-name pattern is checked. A pattern is a regular expression that must match the whole name; it is written in the
/// subset .NET, JavaScript and Python share (no inline options, no \z, no possessive quantifiers), so the offline kit can check the
/// same names. Matching is ordinal, culture-invariant and bounded in time.
/// </summary>
public static class AdapterQuantityNames
{
    public const int MaximumPatternLength = 200;
    public const int MaximumQuantityLength = 128;

    private const int MaximumCachedPatterns = 256;
    private static readonly TimeSpan MatchTimeout = TimeSpan.FromMilliseconds(100);
    private static readonly ConcurrentDictionary<string, Regex?> Compiled = new(StringComparer.Ordinal);

    /// <summary>True when <paramref name="pattern"/> is short enough and compiles.</summary>
    public static bool IsValidPattern(string? pattern) =>
        pattern is { Length: > 0 and <= MaximumPatternLength } && Compile(pattern) is not null;

    /// <summary>True when the whole of <paramref name="quantity"/> matches <paramref name="pattern"/>.</summary>
    public static bool Matches(string? pattern, string? quantity)
    {
        if (pattern is null || quantity is not { Length: > 0 and <= MaximumQuantityLength } || Compile(pattern) is not { } regex)
            return false;
        try
        {
            return regex.IsMatch(quantity);
        }
        catch (RegexMatchTimeoutException)
        {
            return false;
        }
    }

    /// <summary>True when any of <paramref name="names"/> for this capability matches the whole quantity.</summary>
    public static bool Serves(IReadOnlyList<AdapterQuantityName>? names, string? capabilityId, string? quantity) =>
        names?.Any(name => name.CapabilityId == capabilityId && Matches(name.Pattern, quantity)) == true;

    private static Regex? Compile(string pattern)
    {
        if (pattern.Length is 0 or > MaximumPatternLength) return null;
        if (Compiled.TryGetValue(pattern, out var known)) return known;
        Regex? regex;
        try
        {
            // The pattern must stand alone; it is then anchored at both ends, as Python's fullmatch would, so an alternation
            // such as "a|ab" matches the whole of "ab" too.
            _ = new Regex(pattern, RegexOptions.CultureInvariant, MatchTimeout);
            regex = new Regex(@"\A(?:" + pattern + @")\z", RegexOptions.CultureInvariant, MatchTimeout);
        }
        catch (ArgumentException) { regex = null; }
        // Descriptors declare a handful of patterns; a stub file could name more, so the cache stays bounded.
        if (Compiled.Count < MaximumCachedPatterns) Compiled.TryAdd(pattern, regex);
        return regex;
    }
}
