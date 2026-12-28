using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using static ConfiguredShadowE2e;

/// <summary>
/// A provider the product has never heard of, end to end. CI runs the Gateway with the made-up test bench adapter added to its
/// composition (tests/WellSiteAutoPilot.TestAdapterGateway), and this check takes it through everything an author and an
/// engineer do with a real provider: connect, test, discover, import, author a module pinned to it, preview with typed and live
/// values, check which equipment can run the module, read history, download and import the project, review, approve, configure
/// and run in Shadow mode. Nothing here names a shipped adapter, so anything that still assumes ForeSite, CygNet or the
/// simulator fails here.
/// </summary>
internal static class TestBenchE2e
{
    private const string Adapter = "testbench";
    private const string CompressorKind = "testbench.compressor";
    private const string Role = "compressor";
    private const string ClassUnsupported = "GUIDED_LIVE_WELL_TYPE_UNSUPPORTED";
    // TestBenchAdapter.EmptyMessageShown: the bench's own words for its empty discharge gauge, as the author must see them.
    private const string DischargeMessageShown = "Discharge gauge on CMP-2 is out of service. Replace the transmitter.";
    private static readonly string[] BenchObjects = ["CMP-1", "CMP-2", "TNK-1"];
    private static readonly string[] BenchSuggestions = ["north", "south"];
    private static readonly string[] CompressorClasses = ["gas", "electric"];
    private static readonly string[] ElectricOnly = ["electric"];
    private static readonly string[] ScenarioOutcomes = ["MOTOR_HOT", "SERVICE_DUE", "COMPRESSOR_NORMAL", "DISCHARGE_HIGH", "COMPRESSOR_NORMAL"];
    private static readonly decimal[] ElectricReadings = [40m, 210m, 300m];
    private const string ElectricPanel = "PLC-B";
    // TestBenchAdapter.EmptyCode and UnknownCode: the bench's own read failure codes.
    private const string BenchEmptyCode = "TESTBENCH_READING_EMPTY";
    private const string BenchUnknownCode = "TESTBENCH_READING_UNKNOWN";
    // The lists of an adapter file's asset type that name single readings (families, structured reads and flags aside).
    private static readonly string[] StubReadingLists =
        ["currentQuantities", "historyQuantities", "dailyQuantities", "wellTestQuantities", "alarmQuantities", "attributeQuantities"];

    public static async Task RunAsync()
    {
        using var client = new HttpClient { BaseAddress = new Uri("http://127.0.0.1:5080") };
        client.DefaultRequestHeaders.Add("X-WSA-Test-Identity", @"CI\wsa-admin");
        client.DefaultRequestHeaders.Add("X-Correlation-ID", "ci-test-adapter-e2e");
        client.DefaultRequestHeaders.TryAddWithoutValidation("If-Match", "\"0\"");

        await VerifyOfferedAsync(client);
        var (gas, electric, tank) = await ConnectAndImportAsync(client);
        await VerifyAuthoringAsync(client, gas, electric, tank);
        Console.WriteLine("Made-up adapter: connection, discovery, import, authoring, preview, project round trip, review and Shadow run passed.");
    }

    /// <summary>The added adapter is listed, described and offered for authoring exactly like a shipped one.</summary>
    private static async Task VerifyOfferedAsync(HttpClient client)
    {
        var adapter = (await Read(await client.GetAsync("/api/v1/connections/adapters"), HttpStatusCode.OK)).EnumerateArray()
            .Single(item => item.GetProperty("key").GetString() == Adapter);
        var field = adapter.GetProperty("fields").EnumerateArray().Single();
        if (!adapter.GetProperty("canDiscover").GetBoolean() || field.GetProperty("key").GetString() != "bench" ||
            !field.GetProperty("hasSuggestions").GetBoolean() ||
            adapter.GetProperty("assetNoun").GetProperty("plural").GetString() != "units")
            throw new InvalidOperationException("The test bench adapter is not described as it registered itself: " + adapter);
        var offered = await Read(await client.GetAsync($"/api/v1/connections/adapters/{Adapter}/settings/bench/suggestions"), HttpStatusCode.OK);
        if (!offered.EnumerateArray().Select(item => item.GetProperty("value").GetString()).SequenceEqual(BenchSuggestions))
            throw new InvalidOperationException("The test bench's setting values were not offered: " + offered);

        var provider = (await Read(await client.GetAsync("/api/v1/guided-module-drafts/providers"), HttpStatusCode.OK)).EnumerateArray()
            .Single(item => item.GetProperty("adapterKey").GetString() == Adapter);
        if (provider.GetProperty("currentValuesOnly").GetBoolean())
            throw new InvalidOperationException("The test bench serves history, so it is not current values only: " + provider);

        var profile = (await Read(await client.GetAsync("/api/v1/connections/adapter-operations"), HttpStatusCode.OK)).EnumerateArray()
            .Single(item => item.GetProperty("adapterKey").GetString() == Adapter);
        var types = profile.GetProperty("assetTypes").EnumerateArray().ToArray();
        var compressor = types.Single(item => item.GetProperty("resourceKind").GetString() == CompressorKind);
        var classification = compressor.GetProperty("classification");
        var operations = profile.GetProperty("operations").EnumerateArray().ToArray();
        if (types.Length != 2 || compressor.GetProperty("plural").GetString() != "compressors" ||
            classification.GetProperty("attributeKey").GetString() != "drive" ||
            !classification.GetProperty("classes").EnumerateArray().Select(item => item.GetProperty("key").GetString())
                .SequenceEqual(CompressorClasses) ||
            types.Single(item => item.GetProperty("resourceKind").GetString() == "testbench.tank")
                .GetProperty("classification").ValueKind != JsonValueKind.Null ||
            !operations.Single(item => item.GetProperty("key").GetString() == "current.motortemperature")
                .GetProperty("appliesTo").EnumerateArray().Select(item => item.GetString()).SequenceEqual(ElectricOnly) ||
            operations.Single(item => item.GetProperty("key").GetString() == "current.tag")
                .GetProperty("quantityPattern").ValueKind != JsonValueKind.String)
            throw new InvalidOperationException("The test bench's asset types, classes or reading family were lost: " + profile);
        await VerifyDescribedAsync(client, profile);
    }

    /// <summary>
    /// The Adapters page describes the bench from the same description authoring and the offline kit use: it can be authored
    /// against, its own failure codes keep their meanings beside the platform's, and its adapter file is the generated stub, whose
    /// readings are exactly the ones the page lists for each asset type, with the same classes.
    /// </summary>
    private static async Task VerifyDescribedAsync(HttpClient client, JsonElement profile)
    {
        var failures = profile.GetProperty("readFailures").EnumerateArray()
            .ToDictionary(item => item.GetProperty("code").GetString()!, item => (Meaning: item.GetProperty("meaning").GetString(),
                Platform: item.GetProperty("platform").GetBoolean()));
        if (!profile.GetProperty("authorable").GetBoolean() || profile.GetProperty("descriptionVersion").GetInt32() < 1 ||
            failures.GetValueOrDefault(BenchEmptyCode) != ("NoValue", false) || failures.GetValueOrDefault(BenchUnknownCode) != ("NotServed", false) ||
            failures.GetValueOrDefault("EXECUTION_INPUT_HISTORY_EMPTY") != ("NoValue", true))
            throw new InvalidOperationException("The test bench's description lost whether it can be authored against or its failure meanings: " + profile);

        using var file = await client.GetAsync($"/api/v1/connections/adapters/{Adapter}/adapter-file");
        if (file.StatusCode != HttpStatusCode.OK || file.Content.Headers.ContentType?.MediaType != "application/json" ||
            (file.Content.Headers.ContentDisposition?.FileNameStar ?? file.Content.Headers.ContentDisposition?.FileName?.Trim('"')) != "adapter.json")
            throw new InvalidOperationException("The test bench's adapter file did not download as adapter.json: " + file.StatusCode);
        using var stub = JsonDocument.Parse(await file.Content.ReadAsByteArrayAsync());
        if (stub.RootElement.GetProperty("adapter").GetProperty("descriptionVersion").GetInt32() != profile.GetProperty("descriptionVersion").GetInt32())
            throw new InvalidOperationException("The adapter file and the page name different description versions: " + stub.RootElement);

        // Every reading the file lists is one the page lists on the same asset type, applying to the same classes, and back again.
        var operations = profile.GetProperty("operations").EnumerateArray().ToArray();
        foreach (var type in stub.RootElement.GetProperty("assetTypes").EnumerateArray())
        {
            var kind = type.GetProperty("resourceKind").GetString();
            var reads = type.GetProperty("reads");
            var named = StubReadingLists
                .SelectMany(list => reads.TryGetProperty(list, out var values) ? values.EnumerateArray().Select(value => value.GetString()!) : [])
                .ToHashSet(StringComparer.Ordinal);
            var listed = operations.Where(operation => operation.GetProperty("resourceKind").GetString() == kind &&
                    operation.GetProperty("quantityPattern").ValueKind != JsonValueKind.String &&
                    operation.GetProperty("quantity").ValueKind == JsonValueKind.String &&
                    operation.GetProperty("structuredSchemaId").ValueKind != JsonValueKind.String)
                .Select(operation => operation.GetProperty("quantity").GetString()!).ToHashSet(StringComparer.Ordinal);
            if (!named.SetEquals(listed))
                throw new InvalidOperationException($"The adapter file and the page list different {kind} readings: file " +
                    string.Join(", ", named.Order()) + "; page " + string.Join(", ", listed.Order()));
            foreach (var applies in reads.GetProperty("applicability").EnumerateArray())
            {
                var quantity = applies.GetProperty("quantity").GetString();
                var classes = applies.GetProperty("classes").EnumerateArray().Select(item => item.GetString()).ToArray();
                if (!operations.Any(operation => operation.GetProperty("resourceKind").GetString() == kind &&
                        operation.GetProperty("quantity").GetString() == quantity &&
                        operation.GetProperty("capabilityId").GetString() == applies.GetProperty("capability").GetString() &&
                        operation.GetProperty("appliesTo").ValueKind == JsonValueKind.Array &&
                        operation.GetProperty("appliesTo").EnumerateArray().Select(item => item.GetString()).Order().SequenceEqual(classes.Order())))
                    throw new InvalidOperationException($"The page does not show {quantity} applying to the classes the adapter file names.");
            }
        }

        using var unknown = await client.GetAsync("/api/v1/connections/adapters/not-installed/adapter-file");
        if (unknown.StatusCode != HttpStatusCode.NotFound)
            throw new InvalidOperationException("An adapter that is not installed must have no adapter file: " + unknown.StatusCode);
    }

    /// <summary>An unreachable bench says so; a reachable one is tested, discovered and imported. Returns CMP-1, CMP-2 and TNK-1.</summary>
    private static async Task<(Guid Gas, Guid Electric, Guid Tank)> ConnectAndImportAsync(HttpClient client)
    {
        var offline = await CreateConnectionAsync(client, "offline");
        var down = await Read(await client.PostAsync($"/api/v1/connections/{offline}/test", null), HttpStatusCode.OK);
        var partial = await Read(await client.PostAsync($"/api/v1/connections/{offline}/discover", null), HttpStatusCode.OK);
        if (down.GetProperty("lastTest").GetProperty("outcome").GetString() != "Unreachable" ||
            partial.GetProperty("complete").GetBoolean() || partial.GetProperty("items").GetArrayLength() != 0)
            throw new InvalidOperationException("The offline bench was not reported as unreachable: " + down + " " + partial);

        var north = await CreateConnectionAsync(client, "north");
        var tested = (await Read(await client.PostAsync($"/api/v1/connections/{north}/test", null), HttpStatusCode.OK)).GetProperty("lastTest");
        if (tested.GetProperty("outcome").GetString() != "Healthy" || tested.GetProperty("actingAs").GetString() != "testbench-reader")
            throw new InvalidOperationException("The north bench test did not come back healthy as its account: " + tested);
        var imported = await ImportAsync(client, north, BenchObjects);

        // The class the adapter's classification names is kept on the asset, so applicability can be judged per asset.
        var gas = await Read(await client.GetAsync("/api/v1/assets/" + imported[0]), HttpStatusCode.OK);
        if (GuidedClass(gas) != "gas" || GuidedClass(await Read(await client.GetAsync("/api/v1/assets/" + imported[1]), HttpStatusCode.OK)) != "electric")
            throw new InvalidOperationException("The imported compressors lost how they are driven: " + gas);
        return (imported[0], imported[1], imported[2]);
    }

    private static async Task VerifyAuthoringAsync(HttpClient client, Guid gas, Guid electric, Guid tank)
    {
        var draft = await Read(await client.PostAsJsonAsync("/api/v1/guided-module-drafts", new
        {
            manifestJson = CompressorManifest("ci.testbench-" + Guid.NewGuid().ToString("N")), rulesJson = CompressorRules
        }), HttpStatusCode.OK);
        var draftId = draft.GetProperty("id").GetGuid();
        var draftPath = "/api/v1/guided-module-drafts/" + draftId;
        var revision = draft.GetProperty("revision").GetInt32();

        // Typed values and the electric compressor's live values give the same answer.
        var preview = await Read(await client.PostAsJsonAsync(draftPath + "/rules-preview", new
        {
            expectedRevision = revision,
            values = new[] { new { name = "Suction", value = 40m }, new { name = "Motor", value = 210m }, new { name = "Hours", value = 300m } },
            textValues = new[] { new { name = "Panel", value = ElectricPanel } }
        }), HttpStatusCode.OK);
        var live = await LivePreviewAsync(client, draftPath, revision, electric);
        if (preview.GetProperty("outcomeCode").GetString() != "MOTOR_HOT" || live.GetProperty("failureCode").ValueKind != JsonValueKind.Null ||
            live.GetProperty("result").GetProperty("outcomeCode").GetString() != "MOTOR_HOT" ||
            !live.GetProperty("readings").EnumerateArray().Where(item => item.GetProperty("value").ValueKind == JsonValueKind.Number)
                .Select(item => item.GetProperty("value").GetDecimal()).Order().SequenceEqual(ElectricReadings) ||
            // The control panel model is the bench's own attribute, read as text through the same route as every reading.
            live.GetProperty("readings").EnumerateArray().Single(item => item.GetProperty("inputId").GetString() == "panel")
                .GetProperty("text").GetString() != ElectricPanel)
            throw new InvalidOperationException("Typed and live previews disagree on the electric compressor: " + preview + " " + live);

        // A gas compressor has no motor: the adapter says the reading exists for electric compressors only, so the module cannot
        // run there, and a tank serves none of these readings at all.
        var onGas = await CompatibilityAsync(client, draftPath, revision, gas);
        var onTank = await CompatibilityAsync(client, draftPath, revision, tank);
        var gasLive = await LivePreviewAsync(client, draftPath, revision, gas);
        if (onGas["suction"] != ("Satisfied", null) || onGas["hours"] != ("Satisfied", null) || onGas["discharge"] != ("Satisfied", null) ||
            onGas["motor"] != ("Unsupported", ClassUnsupported) || onGas["panel"] != ("Satisfied", null) ||
            onTank.Values.Any(item => item != ("Unsupported", "GUIDED_LIVE_QUANTITY_UNREGISTERED")) ||
            gasLive.GetProperty("failureCode").GetString() != ClassUnsupported ||
            gasLive.GetProperty("result").ValueKind != JsonValueKind.Null)
            throw new InvalidOperationException("Applicability per asset class was not judged from the adapter's description: " +
                string.Join(", ", onGas) + " | " + string.Join(", ", onTank) + " | " + gasLive);

        // The electric compressor's discharge gauge has no value. The bench declares that code as "no value", so the optional
        // input is reported missing, not unavailable, and the live preview above ran without it.
        var onElectric = await CompatibilityAsync(client, draftPath, revision, electric);
        if (onElectric["discharge"] != ("Missing", "TESTBENCH_READING_EMPTY") ||
            onElectric.Where(item => item.Key != "discharge").Any(item => item.Value != ("Satisfied", null)))
            throw new InvalidOperationException("The bench's own no-value code was not understood from its description: " +
                string.Join(", ", onElectric));
        // ...and the bench's own words for it reach the author beside the code, cleaned to one line (ADR-014, gap 42).
        var dischargeCheck = (await Read(await client.PostAsJsonAsync(draftPath + "/asset-compatibility",
            new { expectedRevision = revision, assetId = electric }), HttpStatusCode.OK)).GetProperty("inputs").EnumerateArray()
            .Single(item => item.GetProperty("inputId").GetString() == "discharge");
        if (!dischargeCheck.TryGetProperty("providerMessage", out var said) || said.GetString() != DischargeMessageShown)
            throw new InvalidOperationException("The provider's own message did not reach the author: " + dischargeCheck);

        // The bench offers current values and a trend, and nothing it does not describe. Current values come through the
        // Gateway's neutral snapshot route, one reading at a time, each reported by the meaning the bench declares for its codes.
        var sources = await Read(await client.PostAsJsonAsync(draftPath + "/quantity-sources", new { expectedRevision = revision, assetId = electric }),
            HttpStatusCode.OK);
        if (!sources.GetProperty("sources").EnumerateArray().Select(item => item.GetString()).SequenceEqual(["CurrentValues", "WellTrend"]))
            throw new InvalidOperationException("The bench's quantity sources were not taken from its description: " + sources);
        string[] electricValues = ["DischargePressure NoReading -", "MotorTemperature CurrentObserved degF", "SuctionPressure CurrentObserved psi"];
        string[] gasValues = ["DischargePressure CurrentObserved psi", "MotorTemperature NotServed -", "SuctionPressure CurrentObserved psi"];
        foreach (var (asset, expected) in new[] { (electric, electricValues), (gas, gasValues) })
        {
            var current = await Read(await client.PostAsJsonAsync(draftPath + "/quantity-discovery",
                new { expectedRevision = revision, assetId = asset, capability = "CurrentValues" }), HttpStatusCode.OK);
            if (!current.GetProperty("supported").GetBoolean() || current.GetProperty("evidenceStatus").GetString() != "ApplicabilityUnverified" ||
                !current.GetProperty("quantities").EnumerateArray().Select(item =>
                    $"{item.GetProperty("quantity").GetString()} {item.GetProperty("status").GetString()} " +
                    (item.TryGetProperty("unit", out var unit) && unit.ValueKind == JsonValueKind.String ? unit.GetString() : "-"))
                    .SequenceEqual(expected))
                throw new InvalidOperationException("The bench's current values were not read through the neutral snapshot: " + current);
        }

        // History is read through the adapter's own history operation.
        var end = DateTimeOffset.UtcNow.AddMinutes(-1);
        end = new DateTimeOffset(end.UtcTicks - end.UtcTicks % TimeSpan.TicksPerMinute, TimeSpan.Zero);
        var history = await Read(await client.PostAsJsonAsync(draftPath + "/history-preview", new
        {
            expectedRevision = revision, assetId = gas, inputId = "suction", startUtc = end.AddMinutes(-10), endUtc = end, maximumSamples = 5
        }), HttpStatusCode.OK);
        var samples = history.GetProperty("samples").EnumerateArray().ToArray();
        if (!history.GetProperty("truncated").GetBoolean() || samples.Length != 5 ||
            samples.Any(item => item.GetProperty("value").GetDecimal() != 85 || item.GetProperty("unit").GetString() != "psi"))
            throw new InvalidOperationException("The bench history was not read through the adapter: " + history);

        await VerifyProjectRoundTripAsync(client, draftId);

        object[] cases =
        [
            PanelCase("Electric compressor 2", ElectricPanel, ("Suction", 40), ("Motor", 210), ("Hours", 300)),
            PanelCase("Service due", "PLC-A", ("Suction", 85), ("Motor", 150), ("Hours", 1500)),
            PanelCase("Healthy", "PLC-A", ("Suction", 85), ("Motor", 150), ("Hours", 300)),
            PanelCase("Discharge high", "PLC-A", ("Suction", 85), ("Motor", 150), ("Hours", 300), ("Discharge", 450)),
            PanelCase("Hot motor on a panel that cannot report it", "PLC-A", ("Suction", 85), ("Motor", 210), ("Hours", 300))
        ];
        var submission = await Read(await client.PostAsJsonAsync(draftPath + "/rules-submit", new { expectedRevision = revision, cases }),
            HttpStatusCode.OK);
        var packageSha256 = submission.GetProperty("packageSha256").GetString();
        var review = await Read(await client.GetAsync($"{draftPath}/submissions/{revision}"), HttpStatusCode.OK);
        using (var evidence = JsonDocument.Parse(review.GetProperty("rulesEvidenceJson").GetString()!))
        {
            if (!evidence.RootElement.EnumerateArray().Select(item => item.GetProperty("outcomeCode").GetString())
                    .SequenceEqual(ScenarioOutcomes))
                throw new InvalidOperationException("The review lost the test bench scenarios: " + review);
        }
        var approved = await Read(await client.PostAsJsonAsync($"{draftPath}/submissions/{revision}/approve",
            new { packageSha256, reason = "Test bench rules evidence reviewed" }), HttpStatusCode.OK);
        await AwaitPackagePublication(client,
            $"/api/v1/logic-modules/{approved.GetProperty("moduleId").GetString()}/{approved.GetProperty("version").GetString()}/package-state");
        var manifest = approved.GetProperty("manifestJson").GetString()!;

        // Configuring settles every input from the asset's own connection; on a gas compressor the motor input cannot be.
        var resolved = await ResolveAsync(client, manifest, electric);
        if (resolved.GetProperty("inputs").EnumerateArray().Any(input => input.GetProperty("readiness").GetString() != "Ready"))
            throw new InvalidOperationException("The electric compressor's inputs did not all resolve: " + resolved);
        var motorOnGas = (await ResolveAsync(client, manifest, gas)).GetProperty("inputs").EnumerateArray()
            .Single(input => input.GetProperty("requirementId").GetString() == "motor");
        if (motorOnGas.GetProperty("readiness").GetString() != "Unsupported" || motorOnGas.GetProperty("reasonCode").GetString() != ClassUnsupported)
            throw new InvalidOperationException("A gas compressor was not refused a motor temperature input: " + motorOnGas);

        var configuration = await Read(await client.PostAsJsonAsync("/api/v1/configured-logic", new
        {
            name = "Test bench Shadow E2E", moduleManifestJson = manifest, parametersJson = "{}",
            assetBindings = new[] { new { role = Role, assetId = electric, parameterOverridesJson = "{}" } },
            dataBindings = resolved.GetProperty("dataBindings"), schedule = (object?)null
        }), HttpStatusCode.Created);
        var path = $"/api/v1/configured-logic/{configuration.GetProperty("id").GetGuid()}/revisions/" +
            configuration.GetProperty("revisions")[0].GetProperty("id").GetGuid();
        await Read(await client.PostAsync(path + "/validate", null), HttpStatusCode.OK);
        await Activate(client, path + "/activate", "none");
        var result = await AwaitTerminal(client, SingleReceipt(await Send(client, path + "/shadow", Guid.NewGuid()))
            .GetProperty("executionId").GetGuid());
        // The worker leaves the empty discharge reading out on the Server's word that it means "no value", as the preview did.
        if (result.GetProperty("status").GetString() != "Completed" || result.GetProperty("resultCode").GetString() != "MOTOR_HOT")
            throw new InvalidOperationException("The worker's run on the test bench diverged from the preview: " + result);
        using var output = JsonDocument.Parse(result.GetProperty("outputJson").GetString()!);
        var observations = output.RootElement.GetProperty("inputObservations").EnumerateArray().ToArray();
        static bool IsText(JsonElement item) => item.TryGetProperty("text", out var text) && text.ValueKind == JsonValueKind.String;
        if (observations.Any(item => item.GetProperty("assetId").GetGuid() != electric ||
                item.GetProperty("source").GetString() != "testbench:CMP-2") ||
            !observations.Where(item => !IsText(item)).Select(item => item.GetProperty("value").GetDecimal()).Order().SequenceEqual(ElectricReadings) ||
            // The worker read the attribute through the Server and Gateway like any input, as text.
            observations.Where(IsText).Select(item => item.GetProperty("text").GetString()).SingleOrDefault() != ElectricPanel ||
            output.RootElement.GetProperty("controlIntents").GetArrayLength() != 0)
            throw new InvalidOperationException("The test bench run lost input provenance or emitted a control intent: " + output.RootElement);
    }

    /// <summary>The downloaded project carries the adapter it was written for, and importing it gives a new draft it fully serves.</summary>
    private static async Task VerifyProjectRoundTripAsync(HttpClient client, Guid draftId)
    {
        byte[] archive;
        using (var download = await client.GetAsync($"/api/v1/guided-module-drafts/{draftId}/project"))
        {
            if (download.StatusCode != HttpStatusCode.OK || download.Content.Headers.ContentType?.MediaType != "application/zip")
                throw new InvalidOperationException("The test bench draft did not download as a project: " + download.StatusCode);
            archive = await download.Content.ReadAsByteArrayAsync();
        }

        using (var memory = new MemoryStream(archive))
        using (var zip = new ZipArchive(memory, ZipArchiveMode.Read))
        {
            var entry = zip.GetEntry("adapter.json") ?? throw new InvalidOperationException("The project has no adapter stub.");
            await using var content = entry.Open();
            using var carried = new MemoryStream();
            await content.CopyToAsync(carried);
            // The project carries exactly the adapter file the Adapters page offers: one generated stub, not two.
            var offered = await client.GetByteArrayAsync($"/api/v1/connections/adapters/{Adapter}/adapter-file");
            if (!carried.ToArray().AsSpan().SequenceEqual(offered))
                throw new InvalidOperationException("The project's adapter stub differs from the adapter file the Adapters page offers.");
            using var stub = JsonDocument.Parse(carried.ToArray());
            var compressor = stub.RootElement.GetProperty("assetTypes").EnumerateArray()
                .Single(item => item.GetProperty("resourceKind").GetString() == CompressorKind);
            if (stub.RootElement.GetProperty("adapter").GetProperty("key").GetString() != Adapter ||
                compressor.GetProperty("classification").GetProperty("attributeKey").GetString() != "drive")
                throw new InvalidOperationException("The project's adapter stub does not describe the test bench: " + stub.RootElement);
        }

        using var body = new ByteArrayContent(archive);
        body.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        var imported = await Read(await client.PostAsync("/api/v1/guided-module-drafts/import", body), HttpStatusCode.Created);
        var copy = await Read(await client.GetAsync("/api/v1/guided-module-drafts/" + imported.GetProperty("draftId").GetGuid()), HttpStatusCode.OK);
        using var copied = JsonDocument.Parse(copy.GetProperty("manifestJson").GetString()!);
        if (imported.GetProperty("unservedInputs").GetArrayLength() != 0 || copy.GetProperty("id").GetGuid() == draftId ||
            copied.RootElement.GetProperty("requiredAdapterKey").GetString() != Adapter)
            throw new InvalidOperationException("The test bench project did not import as a new draft it serves: " + imported);
    }

    private static async Task<Guid> CreateConnectionAsync(HttpClient client, string bench) =>
        (await Read(await client.PostAsJsonAsync("/api/v1/connections", new
        {
            name = $"Test bench {bench} " + Guid.NewGuid().ToString("N")[..8], adapterKey = Adapter, settings = new { bench }
        }), HttpStatusCode.Created)).GetProperty("id").GetGuid();

    private static async Task<JsonElement> LivePreviewAsync(HttpClient client, string draftPath, int revision, Guid assetId) =>
        await Read(await client.PostAsJsonAsync(draftPath + "/rules-live-preview", new { expectedRevision = revision, assetId }),
            HttpStatusCode.OK);

    private static async Task<Dictionary<string, (string? Status, string? Reason)>> CompatibilityAsync(HttpClient client,
        string draftPath, int revision, Guid assetId) =>
        (await Read(await client.PostAsJsonAsync(draftPath + "/asset-compatibility", new { expectedRevision = revision, assetId }),
            HttpStatusCode.OK)).GetProperty("inputs").EnumerateArray().ToDictionary(
            item => item.GetProperty("inputId").GetString()!,
            item => (item.GetProperty("status").GetString(),
                item.GetProperty("reasonCode").ValueKind == JsonValueKind.String ? item.GetProperty("reasonCode").GetString() : null));

    private static async Task<JsonElement> ResolveAsync(HttpClient client, string manifest, Guid assetId) =>
        await Read(await client.PostAsJsonAsync("/api/v1/configured-logic/resolve-inputs", new
        {
            moduleManifestJson = manifest, assetBindings = new[] { new { role = Role, assetId, parameterOverridesJson = "{}" } }
        }), HttpStatusCode.OK);

    private static string? GuidedClass(JsonElement asset)
    {
        using var attributes = JsonDocument.Parse(asset.GetProperty("attributeValuesJson").GetString()!);
        return attributes.RootElement.TryGetProperty("drive", out var drive) ? drive.GetString() : null;
    }

    /// <summary>
    /// A compressor check written for the test bench: suction pressure, motor temperature and run hours, read now, and an optional
    /// discharge pressure the electric compressor has no value for.
    /// </summary>
    private static string CompressorManifest(string moduleId) => JsonSerializer.Serialize(new
    {
        manifestVersion = 2, moduleId, version = "1.0.0", displayName = "Test bench compressor check", publisher = "WellSite AutoPilot",
        runtime = "DotNet", executionProfile = "ScheduledOneShot", entryPoint = "contract.unset", minimumSdkVersion = "1.2.0",
        requiredAdapterKey = Adapter,
        assetRequirements = new[] { new { role = Role, minimumCount = 1, maximumCount = 1, requiredTraits = Array.Empty<string>() } },
        dataRequirements = new[]
        {
            Input("suction", "SuctionPressure", "psi", "Suction"),
            Input("motor", "MotorTemperature", "degF", "Motor"),
            Input("hours", "RUN_HOURS", "h", "Hours"),
            Input("discharge", "DischargePressure", "psi", "Discharge", required: false),
            PanelInput
        },
        commandRequirements = Array.Empty<object>(), outputRequirements = Array.Empty<object>()
    });

    /// <summary>The bench's own attribute: the compressor's control panel model, an enum of the models the module handles.</summary>
    private static readonly object PanelInput = new
    {
        id = "panel", assetRole = Role, quantity = "PanelModel", access = "Current", canonicalUnit = (string?)null,
        maximumAgeSeconds = (int?)null, allowUncertainQuality = false, values = new[] { "PLC-A", ElectricPanel },
        valueSchema = new { schemaId = "authoring.panel.string/v1", schema = new { type = "string" } },
        requiredCapability = "asset.attribute", alias = "Panel"
    };

    private static object PanelCase(string name, string panel, params (string Name, decimal Value)[] values) =>
        new { name, values = values.Select(item => new { name = item.Name, value = item.Value }), textValues = new[] { new { name = "Panel", value = panel } } };

    private static object Input(string id, string quantity, string unit, string alias, bool required = true) => new
    {
        id, assetRole = Role, quantity, access = "Current", canonicalUnit = unit, maximumAgeSeconds = 60, allowUncertainQuality = false,
        valueSchema = new { schemaId = $"authoring.{id}.number/v1", schema = new { type = "number" } },
        requiredCapability = "engineering.current", alias, required
    };

    private const string CompressorRules = """
        {
          "parameters": [
            { "id": "HotMotor", "unit": "degF", "default": 200, "minimum": 0, "maximum": 400, "assignable": true },
            { "id": "LowSuction", "unit": "psi", "default": 50, "minimum": 0, "maximum": 500, "assignable": true },
            { "id": "ServiceHours", "unit": "h", "default": 1000, "minimum": 0, "maximum": 100000, "assignable": true },
            { "id": "HighDischarge", "unit": "psi", "default": 400, "minimum": 0, "maximum": 1000, "assignable": true }
          ],
          "constraints": [],
          "calculations": [],
          "rules": [
            { "id": "Hot", "when": "Panel == \"PLC-B\" and Motor > HotMotor", "reason": "The motor is at {Motor} degF, above {HotMotor} degF.",
              "reasonCode": "MOTOR_ABOVE_LIMIT", "outcomeCode": "MOTOR_HOT", "title": "Motor running hot", "recommend": null },
            { "id": "HighDischargeCheck", "when": "hasValue(Discharge) and Discharge > HighDischarge",
              "reason": "Discharge pressure is {Discharge} psi, above {HighDischarge} psi.",
              "reasonCode": "DISCHARGE_ABOVE_LIMIT", "outcomeCode": "DISCHARGE_HIGH", "title": "High discharge pressure", "recommend": null },
            { "id": "Starved", "when": "Suction < LowSuction", "reason": "Suction pressure ({Suction} psi) is below {LowSuction} psi.",
              "reasonCode": "SUCTION_BELOW_LIMIT", "outcomeCode": "SUCTION_LOW", "title": "Low suction pressure", "recommend": null },
            { "id": "Service", "when": "Hours > ServiceHours", "reason": "The compressor has run {Hours} h, past {ServiceHours} h.",
              "reasonCode": "SERVICE_HOURS_PASSED", "outcomeCode": "SERVICE_DUE", "title": "Service due", "recommend": null },
            { "id": "Normal", "when": "true", "reason": "The compressor is within every limit.",
              "reasonCode": "COMPRESSOR_WITHIN_LIMITS", "outcomeCode": "COMPRESSOR_NORMAL", "title": "Compressor normal", "recommend": null }
          ]
        }
        """;
}
