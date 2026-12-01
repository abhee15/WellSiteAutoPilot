using WellSiteAutoPilot.Failures;
using WellSiteAutoPilot.Integration.Contracts.Providers;
using WellSiteAutoPilot.Integration.CygNet.Adapter;

namespace WellSiteAutoPilot.Integration.CygNet;

/// <summary>Maps a logical quantity to a CygNet UDC on the facility, plus its engineering unit.</summary>
public sealed record CygNetQuantityMapping(string Udc, string Unit);

/// <summary>The domain and quantity-to-point map of one read, built from the connection. <see cref="Domain"/> null means the host's ambient CygNet domain.
/// Only quantities listed in <see cref="Quantities"/> can be read.</summary>
public sealed record CygNetProviderOptions(
    ushort? Domain,
    IReadOnlyDictionary<string, CygNetQuantityMapping> Quantities)
{
    /// <summary>
    /// Starting map using the rod-lift controller UDCs of the CygNet demo and typical RPOC wells. A connection's point map
    /// replaces or adds to it; sites whose points differ must set one. MotorAmps has no common UDC, so it is unmapped
    /// until configured and reads of it fail with CYGNET_QUANTITY_UNSUPPORTED.
    /// </summary>
    public static IReadOnlyDictionary<string, CygNetQuantityMapping> DefaultQuantities { get; } =
        new Dictionary<string, CygNetQuantityMapping>(StringComparer.OrdinalIgnoreCase)
        {
            ["PumpFillage"] = new("RRLPFILAVG", "%"),
            ["CasingPressure"] = new("PRCASXIN", "psi"),
            ["TubingPressure"] = new("PRTUBXIN", "psi"),
            ["RodLoad"] = new("RRLMXLDDLY", "lb")
        };
}

/// <summary>
/// Reads current point values from CygNet through the managed CygNet.API assemblies already installed on the host.
/// The asset external id is a facility tag, <c>SITE.SERVICE::FACILITYID</c> (for example <c>WSANET.UIS::WELL_001</c>).
/// Only quantities configured in <see cref="CygNetProviderOptions.Quantities"/> are read; an unlisted quantity is
/// refused rather than treated as a UDC name. Failures carry stable codes and a fixed safe sentence; whatever CygNet
/// said stays in the inner exception inside the Gateway.
/// </summary>
/// <remarks>
/// Used by <see cref="CygNetApiClient"/> for each read of a saved connection; it is not on the Gateway's <c>data/current</c> route.
/// </remarks>
public sealed class CygNetCurrentDataProvider(CygNetProviderOptions options) : ICurrentDataProvider
{
    private const int MaximumFacilityTagLength = 128;

    // One realtime client per service for the life of the Gateway, not one per read.
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, object> RealtimeClients =
        new(StringComparer.OrdinalIgnoreCase);

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, object> PointConfigurationClients =
        new(StringComparer.OrdinalIgnoreCase);

    public async ValueTask<EngineeringValue> GetCurrentAsync(
        string assetExternalId, string quantity, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(assetExternalId);
        ArgumentException.ThrowIfNullOrWhiteSpace(quantity);
        // A quantity with no mapping is read as the point of that name (a UDC); its unit is the one the point reports.
        var mapping = options.Quantities.TryGetValue(quantity, out var mapped) ? mapped
            : AdapterReadRules.IsPointName(quantity) ? new CygNetQuantityMapping(quantity, string.Empty)
            : throw Failure("CYGNET_QUANTITY_UNSUPPORTED", FailureKind.Validation,
                "This quantity is not a CygNet point name.");
        if (!IsFacilityTag(assetExternalId))
            throw Failure("CYGNET_FACILITY_INVALID", FailureKind.Validation,
                "The asset external id is not a CygNet facility tag (SITE.SERVICE::FACILITYID).");
        try
        {
            // The CygNet API is synchronous and cannot be cancelled. Run it off the request thread and bound the wait
            // so a call that never returns cannot hold the request open.
            var service = $"{options.Domain}/{assetExternalId[..assetExternalId.IndexOf("::", StringComparison.Ordinal)]}";
            return await CygNetCallGate.Shared.RunAsync(service, () => Read(assetExternalId, quantity, mapping), CygNetAdapter.NativeCallBackstop, cancellationToken);
        }
        catch (TimeoutException)
        {
            throw Failure("CYGNET_READ_TIMEOUT", FailureKind.DependencyTimeout,
                "CygNet did not return the value in time.");
        }
        catch (CygNetBusyException)
        {
            throw Failure("CYGNET_BUSY", FailureKind.DependencyUnavailable,
                "CygNet is not answering and too many earlier calls are still waiting. Try again shortly.");
        }
    }

    private EngineeringValue Read(string assetExternalId, string quantity, CygNetQuantityMapping mapping)
    {
        try
        {
            var runtime = CygNetRuntime.Require();
            var facility = runtime.FacilityTag(assetExternalId);
            var domain = options.Domain ?? runtime.AmbientDomain();
            var uis = runtime.ServiceOf(domain, facility);
            var pointTag = runtime.PointTag(facility, mapping.Udc);

            dynamic client = RealtimeClients.GetOrAdd(uis.ToString()!, _ => runtime.RealtimeClient(uis));
            dynamic? record = client.GetPointValueRecord((dynamic)pointTag)
                ?? throw Failure("CYGNET_POINT_NOT_FOUND", FailureKind.DependencyUnavailable,
                    "CygNet has no such point on the facility. Check the UDC in the connection's point mapping.");

            var number = CygNetValues.ParseNumber(Convert.ToString((object?)record.Value, System.Globalization.            CultureInfo.InvariantCulture), mapping.Udc);
            DateTime timestamp = record.Timestamp;
            if (timestamp == default)
                throw Failure("CYGNET_TIMESTAMP_INVALID", FailureKind.DependencyUnavailable,
                    "CygNet returned a value with no timestamp.");

            dynamic points = PointConfigurationClients.GetOrAdd(uis.ToString()!, _ =>
                CygNetRuntime.PointConfigurationClient(runtime.AssociatedService(uis, "PNT")));
            dynamic pointRecord = points.ReadPointRecord((dynamic)pointTag);
            var conversion = CygNetUnits.Reconcile(mapping.Unit, (string?)pointRecord.PrimaryUnits);
            number = conversion.Scaled(number);
            var unit = conversion.Unit;

            // Never let a flagged value read as Good: Unreliable is Bad; any other status flag is Uncertain, which a
            // module accepts only when it declares that it allows uncertain quality. Timestamp age is checked by the host.
            var quality = CygNetValues.Quality((string)record.Status.ToString());
            return new EngineeringValue(
                quantity, number, unit, new DateTimeOffset(timestamp.ToUniversalTime()), quality, "cygnet-com",
                DateTimeOffset.UtcNow);
        }
        catch (WellSiteAutoPilotException)
        {
            throw;
        }
        catch (CygNetNotInstalledException error)
        {
            throw Failure("CYGNET_NOT_INSTALLED", FailureKind.DependencyUnavailable, error.Message, error);
        }
        catch (Exception error) when (CygNetRuntime.IsMessagingFailure(error))
        {
            throw Failure("CYGNET_CONNECTION_ERROR", FailureKind.DependencyUnavailable,
                "Connection error: a connection to CygNet cannot be established from this Integration Gateway.", CygNetRuntime.Unwrap(error));
        }
        catch (Exception error)
        {
            throw Failure("CYGNET_READ_FAILED", FailureKind.DependencyUnavailable,
                "CygNet could not provide the value.", CygNetRuntime.Unwrap(error));
        }
    }

    private static bool IsFacilityTag(string value) =>
        value.Length <= MaximumFacilityTagLength && value.Contains("::", StringComparison.Ordinal) &&
        !value.Any(char.IsControl);

    private static WellSiteAutoPilotException Failure(string code, FailureKind kind, string detail, Exception? inner = null) =>
        new(code, kind, detail,
            retryable: kind is FailureKind.DependencyUnavailable or FailureKind.DependencyTimeout,
            innerException: inner);
}
