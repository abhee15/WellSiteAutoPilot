using System.Globalization;
using System.Net.Http;
using WellSiteAutoPilot.Failures;
using WellSiteAutoPilot.Integration.Contracts.Providers;

namespace WellSiteAutoPilot.Integration.CygNet.Adapter;

/// <summary>
/// What AutoPilot knows about a CygNet connection: a domain, optionally the site.service of one facility service (otherwise every facility service in the domain) and an optional
/// facility filter. Read-only: it never writes to CygNet. The CygNet API itself sits behind <see cref="ICygNetClient"/>.
/// </summary>
public static class CygNetAdapter
{
    public const string Key = AdapterReadRules.CygNetKey;
    public const string DomainSetting = "domain";
    public const string SiteServiceSetting = "siteService";
    public const string FacilityFilterSetting = "facilityFilter";
    public const string PointMapSetting = "pointMap";
    public const string ResourceKind = AdapterReadRules.CygNetResourceKind;

    /// <summary>The read operation key of the generic configured-setpoint read (see <see cref="CygNetSetpointOperations"/>).</summary>
    public const string SetpointOperationKey = "setpoint.read";

    /// <summary>Longest facility tag a read accepts; a longer discovered facility is not offered.</summary>
    public const int MaximumFacilityTagLength = 128;

    /// <summary>Budget of a current or history read; healthy CygNet reads take well under a second.</summary>
    public const int ReadTimeoutSeconds = 6;

    /// <summary>
    /// Longest a native call is waited on. The operation's own <c>Limits.TimeoutSeconds</c> is enforced by cancelling the
    /// read, so this only bounds a call whose caller gave no deadline.
    /// </summary>
    public static TimeSpan NativeCallBackstop { get; } = TimeSpan.FromSeconds(MeasurementReadBudgets.GatewayMaximumSeconds);

    /// <summary>The declared budget of one read operation of the installed backend; the default when the operation is not offered.</summary>
    public static TimeSpan ReadTimeout(ICygNetClient client, string operationKey) => TimeSpan.FromSeconds(
        Describe(client).ReadOperations().Where(operation => operation.Key == operationKey && operation.Limits.TimeoutSeconds is not null)
            .Select(operation => operation.Limits.TimeoutSeconds!.Value).DefaultIfEmpty(ReadTimeoutSeconds).Max());

    // Declared before Descriptor: static initializers run in order.
    /// <summary>An example point name for the point families; any UDC the facility names is read the same way.</summary>
    private const string ExamplePoint = "PRCASXIN";

    /// <summary>
    /// The current value of any point the facility names, by its UDC: a family of readings, since each facility says which points
    /// it has. A logical quantity the point map covers resolves through the map first.
    /// </summary>
    private static AdapterOperationDescriptor CurrentPoint { get; } = EngineeringOperationSchemas.Current("current.point", "Any point",
        "Current value of any point the facility names, by its CygNet UDC.", ExamplePoint, AdapterReadRules.CygNetResourceKind, null,
        "Point source timestamp in UTC; retrieval time is separate. Never substitute the current time for missing source time.",
        "Preserves point reliability; missing values are refused. The unit is the point's own.", ReadTimeoutSeconds) with
    {
        QuantityPattern = AdapterReadRules.PointNamePattern,
        Documentation = AdapterReferenceExamples.Current("SITE.UIS::EXAMPLE_WELL", ExamplePoint, "psi", "cygnet:example", "Uncertain", null) with
            { ProviderReference = "ICygNetClient.ReadCurrentAsync; a name the point map does not cover is read as the facility's UDC of that name." }
    };

    /// <summary>The history of any point the facility names, by its UDC, for an installed backend with a historian.</summary>
    private static AdapterOperationDescriptor HistoryPoint { get; } = HistoricalReadLimits.Operation("history.point", ExamplePoint,
        AdapterReadRules.CygNetResourceKind, ReadTimeoutSeconds,
        "Source historian timestamps in UTC; [start, end) instant interval.",
        "Preserves source reliability. The unit is the point's own.") with
    {
        DisplayName = "Any point history", QuantityPattern = AdapterReadRules.PointNamePattern,
        Documentation = AdapterReferenceExamples.History("SITE.UIS::EXAMPLE_WELL", ExamplePoint, "psi", "cygnet:example", "Uncertain") with
            { ProviderReference = "Installed ICygNetHistoryClient backend; a name the point map does not cover is read as the facility's UDC of that name." }
    };

    public static AdapterDescriptor Descriptor { get; } = new(
        Key, "CygNet",
        "Facilities held in the CygNet facility services of one domain. The Integration Gateway reads CygNet as the Windows account it runs as, " +
        "so that account needs a CygNet licence and access to the domain.",
        1,
        [
            new AdapterSettingField(DomainSetting, "Domain",
                "The CygNet domain number, for example 22567.", AdapterSettingKind.WholeNumber, true, 5, HasSuggestions: true),
            new AdapterSettingField(SiteServiceSetting, "Site and service",
                "Optional. Limit this connection to one facility service as SITE.SERVICE, for example WSANET.UIS. Leave empty to read every facility service in the domain.",
                AdapterSettingKind.Text, false, 65),
            new AdapterSettingField(FacilityFilterSetting, "Facility filter",
                "Optional. Only facilities whose id matches are listed. Use * for any characters and ? for one, for example WELL_*.",
                AdapterSettingKind.Text, false, 64),
            new AdapterSettingField(PointMapSetting, "Point mapping",
                "Optional. Which CygNet point serves a quantity, as Quantity=UDC|unit separated by semicolons, for example " +
                "MotorAmps=MTRAMPS|A;PumpFillage=RRLPFILCUR|%. Quantities not listed use the Gateway's defaults.",
                AdapterSettingKind.Text, false, 400)
        ],
        [
            new ProviderCapability(ProviderCapabilityKind.AssetDiscovery, "Facilities"),
            new ProviderCapability(ProviderCapabilityKind.CurrentData, "Current point values")
        ],
        [
            new DiscoveryField("category", "Category", "Uncategorised"),
            new DiscoveryField("facilityType", "Facility type", "Unspecified type")
        ], Operations: AdapterReadRules.CygNetQuantities.Order(StringComparer.Ordinal).Select(quantity =>
            EngineeringOperationSchemas.Current("current." + quantity.ToLowerInvariant(), quantity,
                "Current value of the mapped CygNet point.", quantity, AdapterReadRules.CygNetResourceKind, null,
                "Point source timestamp in UTC; retrieval time is separate. Never substitute the current time for missing source time.",
                "Preserves point reliability; missing values are refused. Units follow the configured point mapping.", ReadTimeoutSeconds) with
            { Documentation = AdapterReferenceExamples.Current("SITE.UIS::EXAMPLE_WELL", quantity, "site-unit", "cygnet:example", "Uncertain", null) with
                { ProviderReference = "ICygNetClient.ReadCurrentAsync; numeric logical quantities map to configured source UDCs and units. Source mappings are resolved at execution." } })
            .Append(CurrentPoint).ToArray(),
        OperationGroups: [new("surveillance", "Surveillance data", "Current measurements read through configured CygNet point mappings. Supported quantities and their units are described inside this capability.", "1.0",
            [.. AdapterReadRules.CygNetQuantities.Order(StringComparer.Ordinal).Select(quantity => "current." + quantity.ToLowerInvariant()), CurrentPoint.Key])],
        AssetNoun: new AdapterAssetNoun("facility", "facilities"),
        // Version 2: any point a facility names (its UDC) is declared as a family of readings, current and history.
        DescriptionVersion: 2,
        ReadFailures:
        [
            new(CygNetValues.NoValueCode, AdapterReadFailureMeaning.NoValue),
            new("CYGNET_POINT_NOT_FOUND", AdapterReadFailureMeaning.NoValue),
            new(CygNetValues.NotNumericCode, AdapterReadFailureMeaning.InvalidValue),
            new("CYGNET_TIMESTAMP_INVALID", AdapterReadFailureMeaning.InvalidValue),
            new("CYGNET_QUANTITY_UNSUPPORTED", AdapterReadFailureMeaning.NotServed)
        ]);

    /// <summary>Installed backend support, distinct from connection and individual point availability.</summary>
    public static AdapterDescriptor Describe(ICygNetClient? client)
    {
        var descriptor = client is ICygNetHistoryClient ? Descriptor with
        {
            Capabilities = Descriptor.Capabilities.Append(new ProviderCapability(ProviderCapabilityKind.HistoricalData, "Time-range point history")).ToArray(),
            Operations = (Descriptor.Operations ?? []).Concat(AdapterReadRules.CygNetQuantities.Order(StringComparer.Ordinal).Select(quantity =>
                HistoricalReadLimits.Operation("history." + quantity.ToLowerInvariant(), quantity,                 AdapterReadRules.CygNetResourceKind, ReadTimeoutSeconds,
                    "Source historian timestamps in UTC; [start, end) instant interval.",
                    "Preserves source reliability. Units come from the point mapping.") with
                    { Documentation = AdapterReferenceExamples.History("SITE.UIS::EXAMPLE_WELL", quantity, "site-unit", "cygnet:example", "Uncertain") with
                        { ProviderReference = "Installed ICygNetHistoryClient backend. The native candidate is not activated by this declaration." } }))
                .Append(HistoryPoint).ToArray(),
            OperationGroups = (Descriptor.OperationGroups ?? []).Append(new("well-trends", "Well trend data",
                "Bounded raw historian reads supported by this installed backend. This declaration is not live native validation.", "1.0",
                [.. AdapterReadRules.CygNetQuantities.Order(StringComparer.Ordinal).Select(quantity => "history." + quantity.ToLowerInvariant()), HistoryPoint.Key])).ToArray()
        } : Descriptor;
        if (client is ICygNetPointCatalogClient) descriptor = CygNetPointCatalog.Describe(descriptor);
        if (client is ICygNetAlarmClient) descriptor = CygNetActiveAlarms.Describe(descriptor);
        return client is ICygNetDataGroupClient ? CygNetSetpointOperations.Describe(descriptor) : descriptor;
    }

    /// <summary>Reads and checks the settings. Returns null with a plain-words reason when they cannot be used.</summary>
    public static CygNetConnection? ReadConnection(IReadOnlyDictionary<string, string?> settings, out string? problem)
    {
        ArgumentNullException.ThrowIfNull(settings);
        problem = null;
        settings.TryGetValue(DomainSetting, out var rawDomain);
        settings.TryGetValue(SiteServiceSetting, out var rawSiteService);
        settings.TryGetValue(FacilityFilterSetting, out var rawFilter);
        settings.TryGetValue(PointMapSetting, out var rawPointMap);
        if (!int.TryParse(rawDomain?.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var domain) || domain is < 1 or > 65534)
        {
            problem = "The domain must be a whole number from 1 to 65534.";
            return null;
        }
        var scope = (rawSiteService ?? string.Empty).Trim();
        string? site = null, service = null;
        if (scope.Length > 0)
        {
            var parts = scope.Split('.');
            if (parts.Length != 2 || !IsName(parts[0]) || !IsName(parts[1]))
            {
                problem = "The site and service must be written SITE.SERVICE, using only letters, digits, underscores and hyphens, or left empty.";
                return null;
            }
            (site, service) = (parts[0], parts[1]);
        }
        var filter = rawFilter?.Trim();
        if (!string.IsNullOrEmpty(filter) && !filter.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-' or '.' or '*' or '?'))
        {
            problem = "The facility filter may use only letters, digits, underscores, hyphens, dots, * and ?.";
            return null;
        }
        var pointMap = ParsePointMap(rawPointMap, out problem);
        if (problem is not null) return null;
        return new CygNetConnection(domain, site, service, string.IsNullOrEmpty(filter) ? null : filter, pointMap);
    }

    private static Dictionary<string, CygNetPointMapping>? ParsePointMap(string? raw, out string? problem)
    {
        problem = null;
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var map = new Dictionary<string, CygNetPointMapping>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in raw.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var pair = entry.Split('=', 2);
            var quantity = pair[0].Trim();
            var parts = (pair.Length == 2 ? pair[1] : string.Empty).Split('|');
            var canonical = AdapterReadRules.CygNetQuantities.FirstOrDefault(
                item => string.Equals(item, quantity, StringComparison.OrdinalIgnoreCase));
            if (canonical is null || parts.Length != 2 || !IsName(parts[0].Trim()) || parts[1].Trim() is not { Length: > 0 and <= 12 } unit ||
                unit.Any(char.IsControl) || !map.TryAdd(canonical, new CygNetPointMapping(parts[0].Trim(), unit)))
            {
                problem = "The point mapping must be Quantity=UDC|unit pairs separated by semicolons, each quantity once, " +
                    "using a quantity CygNet offers (" + string.Join(", ", AdapterReadRules.CygNetQuantities.Order()) + ").";
                return null;
            }
        }
        return map;
    }

    internal static bool IsName(string? value) =>
        !string.IsNullOrEmpty(value) && value.Length <= 32 &&
        value.All(character => char.IsAsciiLetterOrDigit(character) || character is '_' or '-');

    /// <summary>Tries the connection: reaches the facility service. Failures are results, never exceptions.</summary>
    public static Task<AdapterTestResult> CheckAsync(
        ICygNetClient client, CygNetConnection connection, string actingAs, CancellationToken cancellationToken = default) =>
        CheckAsync(client, connection, actingAs, null, null, cancellationToken);

    /// <summary>As above, with the clock the sampled data ages are measured against (tests pass a fixed one).</summary>
    public static async Task<AdapterTestResult> CheckAsync(
        ICygNetClient client, CygNetConnection connection, string actingAs, TimeProvider? clock, Action<Exception>? unexpected,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentException.ThrowIfNullOrWhiteSpace(actingAs);
        try
        {
            var sampleIds = await client.CheckAsync(connection, cancellationToken);
            var healthy = $"CygNet answered and this account can reach {(connection.ScopeSiteService ?? "the facility services")} in domain {connection.Domain}.";
            var report = await SampleAsync(client, connection, sampleIds, clock, cancellationToken);
            if (report is null) return new(AdapterTestOutcomes.Healthy, healthy, actingAs);
            var wrong = report.Broken.Where(quantity => connection.PointMap?.ContainsKey(quantity) == true).ToArray();
            return wrong.Length > 0
                ? new(AdapterTestOutcomes.NeedsAttention,
                    $"{healthy} The point mapping names points that were not found on the sampled facilities: {string.Join(", ", wrong)}. {report.Summary}", actingAs)
                : new(AdapterTestOutcomes.Healthy, $"{healthy} {report.Summary}", actingAs);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            return new(AdapterTestOutcomes.Unreachable, new CygNetConnectionException(connection.Domain).Message, actingAs);
        }
        catch (CygNetConnectionException exception)
        {
            return new(AdapterTestOutcomes.Unreachable, exception.Message, actingAs);
        }
        catch (CygNetUnavailableException exception)
        {
            return new(AdapterTestOutcomes.NeedsAttention, exception.Message, actingAs);
        }
        catch (UnauthorizedAccessException)
        {
            return new(AdapterTestOutcomes.NeedsAttention, AccountRefused, actingAs);
        }
        catch (HttpRequestException)
        {
            return new(AdapterTestOutcomes.Unreachable, new CygNetConnectionException(connection.Domain).Message, actingAs);
        }
        catch (Exception exception)
        {
            unexpected?.Invoke(exception);
            return new(AdapterTestOutcomes.NeedsAttention, "The CygNet check failed. See the Gateway log for what CygNet said.", actingAs);
        }
    }

    private const string AccountRefused = "CygNet did not accept this account. Check its CygNet licence and access to the domain.";

    /// <summary>
    /// Lists the facilities of the connection's service. A failure is a result, not an exception: an incomplete answer with
    /// the reason, so nothing downstream treats it as "there are no facilities".
    /// </summary>
    public static Task<DiscoveryResult> DiscoverAsync(
        ICygNetClient client, CygNetConnection connection, string actingAs, CancellationToken cancellationToken = default) =>
        DiscoverAsync(client, connection, actingAs, null, null, cancellationToken);

    /// <summary>As above, with the clock the sampled data ages are measured against.</summary>
    public static async Task<DiscoveryResult> DiscoverAsync(
        ICygNetClient client, CygNetConnection connection, string actingAs, TimeProvider? clock, Action<Exception>? unexpected,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentException.ThrowIfNullOrWhiteSpace(actingAs);
        try
        {
            var list = await client.ListFacilitiesAsync(connection, cancellationToken);
            var result = MapFacilities(connection, list, actingAs);
            if (!result.Complete && result.Items.Count == 0) return result;
            var report = await SampleAsync(client, connection, CygNetFreshness.Pick(
                [.. result.Items.Select(item => CygNetFacilityTag.TryParse(item.ExternalId, out var tag) ? tag : (CygNetFacilityTag?)null).OfType<CygNetFacilityTag>()]), clock, cancellationToken);
            return report is null ? result : result with { Warnings = [.. result.Warnings, "Data freshness. " + report.Summary] };
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            return Incomplete("CygNet did not answer before discovery timed out.", actingAs);
        }
        catch (CygNetUnavailableException exception)
        {
            return Incomplete(exception.Message, actingAs);
        }
        catch (UnauthorizedAccessException)
        {
            return Incomplete(AccountRefused, actingAs);
        }
        catch (HttpRequestException)
        {
            return Incomplete("CygNet could not be reached.", actingAs);
        }
        catch (Exception exception)
        {
            unexpected?.Invoke(exception);
            return Incomplete("CygNet facility discovery failed. See the Gateway log for what CygNet said.", actingAs);
        }
    }

    /// <summary>
    /// Turns what the client found into discovered assets. The external id is the full facility tag (SITE.SERVICE::ID),
    /// which is what a read addresses. The facility filter is applied here. A facility that cannot be used is skipped with
    /// a warning and the result is marked incomplete; duplicate identities stop everything.
    /// </summary>
    public static DiscoveryResult MapFacilities(CygNetConnection connection, CygNetFacilityList list, string actingAs)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(list);
        ArgumentException.ThrowIfNullOrWhiteSpace(actingAs);

        var warnings = new List<string>();
        var usable = new List<CygNetFacility>();
        var skipped = 0;
        foreach (var facility in list.Facilities)
        {
            if (!CygNetFacilityTag.TryParse(facility.Tag.ToString(), out _))
            {
                skipped++;
                continue;
            }
            if (!connection.Allows(facility.Tag)) continue;
            usable.Add(facility);
        }
        if (skipped > 0) warnings.Add($"{skipped} facility(ies) had no usable id and were skipped.");
        if (list.Truncated)
            warnings.Add("CygNet has more facilities than were read. Narrow the facility filter to list the rest.");
        if (list.UnreadableServices is { Count: > 0 } unreadable)
            warnings.Add($"{unreadable.Count} facility service(s) could not be read and were left out: {string.Join(", ", unreadable)}.");

        var identities = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (usable.Any(facility => !identities.Add(facility.Tag.ToString())))
            return Incomplete("CygNet returned duplicate facility identities. Nothing was imported.", actingAs);

        var mapped = usable
            .OrderBy(facility => facility.Tag.ToString(), StringComparer.OrdinalIgnoreCase)
            .Select(facility =>
            {
                var tag = facility.Tag.ToString();
                var facts = new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["domain"] = connection.Domain.ToString(CultureInfo.InvariantCulture),
                    ["site"] = facility.Tag.Site,
                    ["service"] = facility.Tag.Service,
                    ["facilityId"] = facility.Tag.Id,
                    ["facilityTag"] = tag
                };
                if (!string.IsNullOrWhiteSpace(facility.Description)) facts["description"] = facility.Description.Trim();
                if (!string.IsNullOrWhiteSpace(facility.Type)) facts["facilityType"] = facility.Type.Trim();
                if (!string.IsNullOrWhiteSpace(facility.Category)) facts["category"] = facility.Category.Trim();
                return new DiscoveredAsset(tag, facility.Tag.Id, ResourceKind, null, facts);
            }).ToArray();

        return new DiscoveryResult(skipped == 0 && !list.Truncated && list.UnreadableServices is not { Count: > 0 }, mapped, warnings, actingAs, UnavailableFields: []);
    }

    // Best effort: a failed, slow or cancelled sample never fails the check or the discovery it rides on, which already succeeded.
    private static async Task<CygNetFreshnessReport?> SampleAsync(
        ICygNetClient client, CygNetConnection connection, IReadOnlyList<CygNetFacilityTag> ids, TimeProvider? clock, CancellationToken cancellationToken)
    {
        try
        {
            return await CygNetFreshness.SampleAsync(client, connection, ids, clock ?? TimeProvider.System, cancellationToken);
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>Case-insensitive wildcard match: * any characters, ? one character.</summary>
    public static bool Matches(string pattern, string value)
    {
        ArgumentNullException.ThrowIfNull(pattern);
        ArgumentNullException.ThrowIfNull(value);
        int p = 0, v = 0, star = -1, mark = 0;
        while (v < value.Length)
        {
            if (p < pattern.Length && (pattern[p] == '?' ||
                char.ToUpperInvariant(pattern[p]) == char.ToUpperInvariant(value[v]) && pattern[p] != '*')) { p++; v++; }
            else if (p < pattern.Length && pattern[p] == '*') { star = p++; mark = v; }
            else if (star >= 0) { p = star + 1; v = ++mark; }
            else return false;
        }
        while (p < pattern.Length && pattern[p] == '*') p++;
        return p == pattern.Length;
    }

    /// <summary>
    /// Reads one current value for a saved connection. The external id must be a facility tag of this connection's
    /// service. Failures carry a stable code and a fixed sentence; what CygNet said stays in the inner exception.
    /// </summary>
    public static async Task<EngineeringValue> ReadCurrentAsync(
        ICygNetClient client, CygNetConnection connection, string externalId, string quantity, string? unit = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(connection);
        if (!AdapterReadRules.IsPointName(quantity))
            throw Failure("CYGNET_QUANTITY_UNSUPPORTED", FailureKind.Validation, "This quantity is not available from CygNet.");
        if (!connection.TryResolve(externalId, out var facility))
            throw Failure("CYGNET_FACILITY_INVALID", FailureKind.Validation,
                "The asset external id is not a facility tag this CygNet connection can read (SITE.SERVICE::FACILITYID).");
        try
        {
            var value = await client.ReadCurrentAsync(connection, facility, quantity!, cancellationToken);
            if (value.Value is null || value.TimestampUtc == default)
                throw Failure("CYGNET_VALUE_INVALID", FailureKind.DependencyUnavailable, "CygNet returned a value that cannot be used.");
            return CygNetUnits.InUnit(value, unit);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw Failure("CYGNET_READ_TIMEOUT", FailureKind.DependencyTimeout, "CygNet did not return the value in time.");
        }
        catch (WellSiteAutoPilotException)
        {
            throw;
        }
        catch (CygNetReadException error)
        {
            throw Failure(error.Code, error.Retryable ? FailureKind.DependencyUnavailable : FailureKind.Validation, error.Message, error);
        }
        catch (CygNetUnavailableException error)
        {
            throw Failure("CYGNET_UNAVAILABLE", FailureKind.DependencyUnavailable, error.Message, error);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception error)
        {
            throw Failure("CYGNET_READ_FAILED", FailureKind.DependencyUnavailable, "CygNet could not provide the value.", error);
        }
    }

    /// <summary>
    /// Reads one configured setpoint for a saved connection: a DDS data-group element, not a point. The external id
    /// must be a facility tag of this connection's service; the quantity must be a valid "Group:Element" or
    /// "Group#Ordinal:Element" declaration. Failures carry a stable code and a fixed sentence; what CygNet said stays
    /// in the inner exception.
    /// </summary>
    public static async Task<EngineeringValue> ReadSetpointAsync(
        ICygNetClient client, CygNetConnection connection, string externalId, string quantity,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(connection);
        if (!SetpointQuantity.TryParse(quantity, out var target) || target is null)
            throw Failure("CYGNET_SETPOINT_QUANTITY_INVALID", FailureKind.Validation,
                "This is not a valid \"Group:Element\" or \"Group#Ordinal:Element\" setpoint declaration.");
        if (!connection.TryResolve(externalId, out var facility))
            throw Failure("CYGNET_FACILITY_INVALID", FailureKind.Validation,
                "The asset external id is not a facility tag this CygNet connection can read (SITE.SERVICE::FACILITYID).");
        if (client is not ICygNetDataGroupClient dataGroups)
            throw Failure("CYGNET_SETPOINT_UNSUPPORTED", FailureKind.DependencyUnavailable,
                "This Integration Gateway's installed CygNet backend does not read data groups.");
        try
        {
            var value = await dataGroups.ReadSetpointAsync(connection, facility, target, cancellationToken);
            if (value.Value is null || value.TimestampUtc == default)
                throw Failure("CYGNET_VALUE_INVALID", FailureKind.DependencyUnavailable, "CygNet returned a value that cannot be used.");
            return value;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw Failure("CYGNET_READ_TIMEOUT", FailureKind.DependencyTimeout, "CygNet did not return the value in time.");
        }
        catch (WellSiteAutoPilotException)
        {
            throw;
        }
        catch (CygNetReadException error)
        {
            throw Failure(error.Code, error.Retryable ? FailureKind.DependencyUnavailable : FailureKind.Validation, error.Message, error);
        }
        catch (CygNetUnavailableException error)
        {
            throw Failure("CYGNET_UNAVAILABLE", FailureKind.DependencyUnavailable, error.Message, error);
        }
        catch (Exception error)
        {
            throw Failure("CYGNET_SETPOINT_READ_FAILED", FailureKind.DependencyUnavailable, "CygNet could not provide the setpoint.", error);
        }
    }

    private static DiscoveryResult Incomplete(string reason, string actingAs) => new(false, [], [reason], actingAs);

    private static WellSiteAutoPilotException Failure(string code, FailureKind kind, string detail, Exception? inner = null) =>
        new(code, kind, detail,
            retryable: kind is FailureKind.DependencyUnavailable or FailureKind.DependencyTimeout, innerException: inner);
}
