namespace WellSiteAutoPilot.Integration.Contracts.Providers;

/// <summary>
/// A request for the current value of several named readings of one object, for any adapter. The Gateway accepts only
/// readings the adapter's description names as current readings of <see cref="ResourceKind"/>, at most
/// <see cref="AdapterCurrentSnapshots.MaximumQuantities"/> of them and each once.
/// </summary>
public sealed record AdapterCurrentSnapshotRequest(Guid ConnectionId, int ConnectionRevision, Dictionary<string, string?> Settings,
    string ExternalId, string ResourceKind, IReadOnlyList<string> Quantities);

/// <summary>
/// What one object reported for each requested reading at one moment. A gap in one reading never hides the others, and a
/// value present says nothing about whether the reading applies to the object.
/// </summary>
public sealed record AdapterCurrentSnapshot(
    string AssetExternalId, IReadOnlyList<AdapterCurrentObservation> Observations, DateTimeOffset RetrievedAtUtc);

/// <summary>
/// The state of one requested reading. <see cref="Unit"/> is the unit the object reported: the declared unit when it
/// matched, the reported one when it differs, and null when there was no value.
/// </summary>
public sealed record AdapterCurrentObservation(string Quantity, string? Unit, string Status)
{
    /// <summary>A value came back in the declared unit (or the reading declares none).</summary>
    public const string Observed = "Observed";

    /// <summary>The adapter serves the reading for this object but has no value for it now.</summary>
    public const string NoValue = "NoValue";

    /// <summary>A value came back that the adapter could not accept.</summary>
    public const string Invalid = "Invalid";

    /// <summary>A value came back in another unit than the one the adapter declares. It is never converted.</summary>
    public const string UnitMismatch = "UnitMismatch";

    /// <summary>The adapter does not serve this reading for this object.</summary>
    public const string NotServed = "NotServed";

    /// <summary>The read failed for any other reason, or did not finish in time.</summary>
    public const string Unavailable = "Unavailable";
}

public static class AdapterCurrentSnapshots
{
    /// <summary>The most readings one snapshot request may name. A caller with more asks in several requests.</summary>
    public const int MaximumQuantities = 64;

    private static readonly HashSet<string> Statuses = new(StringComparer.Ordinal)
    {
        AdapterCurrentObservation.Observed, AdapterCurrentObservation.NoValue, AdapterCurrentObservation.Invalid,
        AdapterCurrentObservation.UnitMismatch, AdapterCurrentObservation.NotServed, AdapterCurrentObservation.Unavailable
    };

    /// <summary>
    /// The status a declared read failure stands for: no value, an invalid value or a reading not served. Any other
    /// failure, including one the adapter never declared, leaves the reading unavailable.
    /// </summary>
    public static string StatusFor(AdapterDescriptor? descriptor, string? failureCode) =>
        AdapterReadFailures.Meaning(descriptor, failureCode) switch
        {
            AdapterReadFailureMeaning.NoValue => AdapterCurrentObservation.NoValue,
            AdapterReadFailureMeaning.InvalidValue => AdapterCurrentObservation.Invalid,
            AdapterReadFailureMeaning.NotServed => AdapterCurrentObservation.NotServed,
            _ => AdapterCurrentObservation.Unavailable
        };

    /// <summary>
    /// True when a snapshot answers exactly this request: the same object, one observation for each requested reading and
    /// nothing else, each with a known status and a short unit, or no unit when there was no value.
    /// </summary>
    public static bool Answers(AdapterCurrentSnapshot? snapshot, string externalId, IReadOnlyCollection<string> quantities)
    {
        ArgumentNullException.ThrowIfNull(quantities);
        if (snapshot?.Observations is null || snapshot.AssetExternalId != externalId ||
            snapshot.Observations.Count != quantities.Count)
            return false;
        var expected = quantities.ToHashSet(StringComparer.Ordinal);
        return snapshot.Observations.All(item => item is not null && expected.Remove(item.Quantity) &&
                   item.Status is not null && Statuses.Contains(item.Status) &&
                   (item.Unit is null || item.Unit.Length is > 0 and <= 32 && !item.Unit.Any(char.IsControl)) &&
                   (item.Unit is null || item.Status is AdapterCurrentObservation.Observed or AdapterCurrentObservation.UnitMismatch)) &&
               expected.Count == 0;
    }
}
