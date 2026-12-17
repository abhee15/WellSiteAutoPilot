using WellSiteAutoPilot.Application.Assets;
using WellSiteAutoPilot.Application.Connections;
using WellSiteAutoPilot.Application.Logic;
using WellSiteAutoPilot.Domain.Logic;
using WellSiteAutoPilot.Failures;
using WellSiteAutoPilot.Integration.Contracts.Providers;
using WellSiteAutoPilot.IntegrationGateway.Adapters;
using WellSiteAutoPilot.IntegrationGateway.Providers;

/// <summary>The descriptors are the only capability catalogue: nothing in the Server names an adapter.</summary>
internal static class AdapterCatalogueChecks
{
    private const string FakeKey = "fakeflow";
    private const string FakeResourceKind = "fakeflow.meter";

    private static readonly AdapterDescriptor Fake = new(
        FakeKey, "Fake flow", "A test-only adapter.", 1, [],
        [new ProviderCapability(ProviderCapabilityKind.CurrentData, "Current meter values")],
        Operations:
        [
            EngineeringOperationSchemas.Current("current.flow-rate", "Flow rate", "Test read.", "FlowRate", FakeResourceKind, "bbl/d",
                "UTC", "Source quality", 6)
        ],
        ExternalSources: [new("lab", "Lab results")]);

    public static async Task RunAsync()
    {
        var catalogue = new AdapterCatalog(new SimulatedCygNetClient(new HttpClient()), [new AdapterRegistration(Fake, [])]);
        var providers = new GuidedProviderCatalogue(new Gateway(catalogue.List()));

        var options = await providers.ListAsync();
        Check(options.Select(item => item.AdapterKey).Order(StringComparer.Ordinal).SequenceEqual(["cygnet", FakeKey, "foresite", "simulator"]),
            "Authoring options are not exactly the descriptors that declare current reads: " + string.Join(",", options.Select(item => item.AdapterKey)));
        var fake = options.Single(item => item.AdapterKey == FakeKey);
        Check(fake.DisplayName == "Fake flow" && fake.CurrentValuesOnly && fake.ExternalSources.Single().Key == "lab",
            "A descriptor-only adapter was not offered with its own name, capabilities and external sources.");
        Check(options.Single(item => item.AdapterKey == "foresite").CurrentValuesOnly == false &&
            options.Single(item => item.AdapterKey == "foresite").ExternalSources.Single().Key == "wami" &&
            options.Single(item => item.AdapterKey == "cygnet").CurrentValuesOnly == false,
            "Existing adapters lost their authoring capabilities.");

        var draft = new GuidedModuleDraftContent(
            new LogicModuleManifest(2, "authoring.fake", "1.0.0", "Fake", "Test", LogicRuntimeKind.DotNet,
                ExecutionProfile.ScheduledOneShot, "Entry", "1.2.0", [], [], [], RequiredAdapterKey: "FAKEFLOW"));
        Check((await providers.RequireAsync(draft)).Canonicalize(draft).Manifest.RequiredAdapterKey == FakeKey,
            "The descriptor-only adapter key was not canonicalized.");
        await RejectAsync(() => providers.RequireAsync(draft with { Manifest = draft.Manifest with { RequiredAdapterKey = "petrovisor" } }),
            "GUIDED_DRAFT_PROVIDER_UNKNOWN");
        await RejectAsync(() => providers.RequireAsync(draft with { Manifest = draft.Manifest with { RequiredAdapterKey = null } }),
            "GUIDED_DRAFT_PROVIDER_REQUIRED");

        var input = new LogicDataRequirement("flow", "well", "FlowRate", "Current", null, null, false, null, null);
        Check(GuidedInputSupport.UnsupportedReason(FakeKey, FakeKey, fake.Rules.Single(), FakeResourceKind, input) is null &&
            GuidedInputSupport.UnsupportedReason(FakeKey, FakeKey, fake.Rules.Single(), FakeResourceKind, input with { Quantity = "Other" }) ==
                GuidedInputSupport.QuantityUnregistered,
            "A descriptor-only adapter's declared quantity was not the only one accepted.");

        var now = DateTimeOffset.UtcNow;
        var connection = new ConnectionRecord(Guid.NewGuid(), "Meter", FakeKey, 1, new Dictionary<string, string>(), true, 1, now, now,
            new(AdapterTestOutcomes.Healthy, "OK", null, now, 1));
        var source = new AssetConnectionSource(Guid.NewGuid(), connection.Id, true, [new(FakeResourceKind, "M-1")]);
        var operations = AssetOperationEligibilityEvaluator.Evaluate(connection, Fake, source);
        Check(operations.Single().Key == "current.flow-rate" && operations.Single().State == AssetOperationEligibilityState.SourceCheckRequired,
            "A descriptor-only adapter's operation was not eligible.");

        foreach (var adapter in catalogue.List().Where(item => AdapterReadRules.Find(item.Key) is not null))
        {
            var fixedRule = AdapterReadRules.Find(adapter.Key)!;
            var derived = AdapterReadRule.FromDescriptor(adapter, fixedRule.ResourceKind)!;
            Check(derived.ResourceKind == fixedRule.ResourceKind && derived.CurrentQuantities.SetEquals(fixedRule.CurrentQuantities) &&
                Classes(derived.Classification) == Classes(fixedRule.Classification) &&
                Applicability(derived) == Applicability(fixedRule) &&
                derived.ServesDailyQuantities == fixedRule.ServesDailyQuantities &&
                Same(derived.HistoryQuantities, fixedRule.HistoryQuantities) && Same(derived.WellTestQuantities, fixedRule.WellTestQuantities) &&
                derived.ServesSetpoints == fixedRule.ServesSetpoints && derived.ServesAlarmCounts == fixedRule.ServesAlarmCounts &&
                Families(derived) == Families(fixedRule) && Same(derived.AlarmQuantities, fixedRule.AlarmQuantities) &&
                (derived.DailyQuantities ?? new HashSet<string>()).All(quantity => fixedRule.ServesDaily(quantity, AdapterReadRules.EngineeringDailyCapability)) &&
                (derived.StructuredCurrentReads ?? []).Select(read => read.Quantity + read.SchemaId).Order(StringComparer.Ordinal)
                    .SequenceEqual((fixedRule.StructuredCurrentReads ?? []).Select(read => read.Quantity + read.SchemaId).Order(StringComparer.Ordinal)),
                $"The descriptor of '{adapter.Key}' implies a different read rule than the registered one.");
        }

        var foresite = catalogue.Find("foresite")!;
        Check(foresite.ReadOperations().Any(item => item.Key == ForeSiteApplicableQuantitiesContract.OperationKey &&
                item.ContractVersion == ForeSiteApplicableQuantitiesContract.Version) &&
            foresite.ReadCapabilityGroups().Single(group => group.Key == "surveillance").OperationKeys
                .Contains(ForeSiteApplicableQuantitiesContract.OperationKey),
            "The live applicable-quantities read was not registered on the ForeSite adapter and grouped with surveillance.");
    }

    private static string Classes(AdapterAssetClassification? classification) => classification is null ? "" :
        classification.AttributeKey + ":" + string.Join(",", classification.Classes.Select(item => item.Key + "=" + item.DisplayName));

    private static string Applicability(AdapterReadRule rule) => string.Join(";", (rule.Applicability ?? [])
        .Select(item => item.CapabilityId + "|" + item.Quantity + "|" + string.Join(",", item.Classes.Order(StringComparer.Ordinal)))
        .Order(StringComparer.Ordinal));

    private static string Families(AdapterReadRule rule) => string.Join(";", (rule.QuantityNames ?? [])
        .Select(name => name.CapabilityId + "|" + name.Pattern).Order(StringComparer.Ordinal));

    private static bool Same(IReadOnlySet<string>? left, IReadOnlySet<string>? right) =>
        (left ?? new HashSet<string>()).SetEquals(right ?? new HashSet<string>());

    private static async Task RejectAsync(Func<Task> operation, string code)
    {
        try { await operation(); }
        catch (WellSiteAutoPilotException error) when (error.Code == code) { return; }
        throw new InvalidOperationException($"Expected failure {code}.");
    }

    private static void Check(bool valid, string message) { if (!valid) throw new InvalidOperationException(message); }

    internal sealed class Gateway(IReadOnlyList<AdapterDescriptor> descriptors) : IGatewayAdapters
    {
        public Task<IReadOnlyList<AdapterDescriptor>> ListAsync(CancellationToken cancellationToken = default) => Task.FromResult(descriptors);

        public Task<IReadOnlyList<AdapterSettingProblem>?> ValidateAsync(string adapterKey,
            IReadOnlyDictionary<string, string?> settings, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<AdapterTestResult?> TestAsync(string adapterKey, IReadOnlyDictionary<string, string?> settings,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<DiscoveryResult?> DiscoverAsync(string adapterKey, IReadOnlyDictionary<string, string?> settings,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }
}
