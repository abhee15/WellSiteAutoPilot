using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using WellSiteAutoPilot.Application.Logic;
using WellSiteAutoPilot.Domain.Logic;
using WellSiteAutoPilot.Persistence;
using WellSiteAutoPilot.Persistence.Logic;

internal static class ConfiguredShadowE2e
{
    public static async Task RunAsync()
    {
        var connection = Environment.GetEnvironmentVariable("WSA_DATABASE_CONNECTION_STRING")!;
        var options = new DbContextOptionsBuilder<WellSiteAutoPilotDbContext>().UseNpgsql(connection).Options;
        await using var db = new WellSiteAutoPilotDbContext(options);
        var typeKey = "shadow-e2e-" + Guid.NewGuid().ToString("N");
        var manifest = (await File.ReadAllTextAsync("modules/samples/sample-shadow-read.manifest.json"))
            .Replace("\"requiredAssetTypeKey\": \"well\"", $"\"requiredAssetTypeKey\": \"{typeKey}\"", StringComparison.Ordinal);
        // CI-only trusted built-in fixture. Production import does not self-approve packages.
        await new LogicModuleCatalogService(new LogicModuleCatalogRepository(db), TimeProvider.System)
            .RegisterAsync(new RegisterLogicModuleCommand(manifest, new string('b', 64), LogicModuleTrustStatus.TrustedPublisher));
        using var client = new HttpClient { BaseAddress = new Uri("http://127.0.0.1:5080") };
        client.DefaultRequestHeaders.Add("X-WSA-Test-Identity", @"CI\wsa-admin");
        client.DefaultRequestHeaders.Add("X-Correlation-ID", "ci-configured-shadow-e2e");
        client.DefaultRequestHeaders.TryAddWithoutValidation("If-Match", "\"0\"");
        var type = await Read(await client.PostAsJsonAsync("/api/v1/asset-types", new
        { key = typeKey, displayName = "Configured Shadow E2E", attributeSchemaJson = "{\"type\":\"object\"}" }), HttpStatusCode.Created);
        var asset = await Read(await client.PostAsJsonAsync("/api/v1/assets", new
        { assetTypeId = type.GetProperty("id").GetGuid(), name = "Configured Shadow E2E", parentAssetId = (Guid?)null, attributeValuesJson = "{}" }), HttpStatusCode.Created);
        var assetId = asset.GetProperty("id").GetGuid();
        object Configuration(string provider) => new
        {
            name = "Configured Shadow E2E", moduleManifestJson = manifest, parametersJson = "{}",
            assetBindings = new[] { new { role = "well", assetId, parameterOverridesJson = "{}" } },
            dataBindings = new[] { new { requirementId = "pump-fillage", assetId, providerId = provider,
                providerAssetExternalId = "WELL-101", providerMappingJson = "{}" } }, schedule = (object?)null
        };
        var definition = await Read(await client.PostAsJsonAsync("/api/v1/configured-logic", Configuration("simulator")), HttpStatusCode.Created);
        var id = definition.GetProperty("id").GetGuid();
        var revision = definition.GetProperty("revisions")[0].GetProperty("id").GetGuid();
        var path = $"/api/v1/configured-logic/{id}/revisions/{revision}";
        // Gap 65: a readable configuration with no autonomy policy is a normal state, answered 204 with no body; only a
        // configuration that is missing or unreadable is 404, so the page that asks for every non-Shadow revision logs nothing.
        using (var noPolicy = await client.GetAsync($"/api/v1/control/policies/{id}"))
            if (noPolicy.StatusCode != HttpStatusCode.NoContent || (await noPolicy.Content.ReadAsByteArrayAsync()).Length != 0)
                throw new InvalidOperationException("A configuration without a policy must answer 204: " + noPolicy.StatusCode);
        using (var missing = await client.GetAsync($"/api/v1/control/policies/{Guid.NewGuid()}"))
            if (missing.StatusCode != HttpStatusCode.NotFound)
                throw new InvalidOperationException("A missing configuration's policy must answer 404: " + missing.StatusCode);
        await Read(await client.PostAsync(path + "/validate", null), HttpStatusCode.OK);
        await Activate(client, path + "/activate", "none");
        var requestId = Guid.NewGuid();
        var receipts = await Task.WhenAll(Enumerable.Range(0, 4).Select(async _ =>
        {
            using var response = await client.PostAsJsonAsync(path + "/shadow", new { requestId });
            if (response.StatusCode == HttpStatusCode.Conflict) return (Guid?)null;
            return SingleReceipt(await Read(response, HttpStatusCode.OK)).GetProperty("executionId").GetGuid();
        }));
        var committedIds = receipts.Where(id => id is not null).Select(id => id!.Value).ToArray();
        if (committedIds.Length == 0 || committedIds.Distinct().Count() != 1)
            throw new InvalidOperationException("Concurrent requests lost a receipt or created multiple executions.");
        var executionId = committedIds[0];
        if (SingleReceipt(await Send(client, path + "/shadow", requestId)).GetProperty("executionId").GetGuid() != executionId)
            throw new InvalidOperationException("Explicit replay did not recover the committed execution.");
        var completed = await AwaitTerminal(client, executionId);
        if (completed.GetProperty("status").GetString() != "Completed" || completed.GetProperty("mode").GetString() != "Shadow")
            throw new InvalidOperationException("Configured V2 Shadow execution failed: " + completed);
        using var output = JsonDocument.Parse(completed.GetProperty("outputJson").GetString()!);
        var observation = output.RootElement.GetProperty("inputObservations")[0];
        if (observation.GetProperty("quality").GetString() != "Good" ||
            observation.GetProperty("assetId").GetGuid() != assetId ||
            observation.GetProperty("value").GetDecimal() != 82 ||
            string.IsNullOrEmpty(observation.GetProperty("source").GetString()) ||
            observation.GetProperty("timestampUtc").GetDateTimeOffset().Offset != TimeSpan.Zero ||
            output.RootElement.GetProperty("controlIntents").GetArrayLength() != 0)
            throw new InvalidOperationException("Input provenance or Shadow isolation was lost.");
        if (await db.Executions.CountAsync(e => e.Id == executionId) != 1 ||
            await db.OutboxMessages.CountAsync(m => m.Payload.Contains(executionId.ToString())) != 1 ||
            await db.AuditEvents.CountAsync(a => a.TargetId == executionId.ToString() && a.Action == "EXECUTION_SHADOW_REQUESTED") != 1 ||
            !await db.InboxMessages.AnyAsync(m => m.Consumer == "wsa-server-execution-results-v2"))
            throw new InvalidOperationException("Request/outbox/audit/inbox persistence did not remain atomic and singular.");
        var failedRevision = await Read(await client.PostAsJsonAsync($"/api/v1/configured-logic/{id}/revisions", Configuration("unavailable-provider")), HttpStatusCode.Created);
        var failedId = failedRevision.GetProperty("id").GetGuid();
        var failedPath = $"/api/v1/configured-logic/{id}/revisions/{failedId}";
        await Read(await client.PostAsync(failedPath + "/validate", null), HttpStatusCode.OK);
        await Activate(client, failedPath + "/activate", revision.ToString());
        var recovered = SingleReceipt(await Send(client, path + "/shadow", requestId));
        if (recovered.GetProperty("executionId").GetGuid() != executionId)
            throw new InvalidOperationException("Recovery after revision drift did not return canonical execution.");
        var stale = await client.PostAsJsonAsync(path + "/shadow", new { requestId = Guid.NewGuid() });
        if (stale.StatusCode != HttpStatusCode.Conflict) throw new InvalidOperationException("Stale reviewed revision executed.");
        var failedReceipt = SingleReceipt(await Send(client, failedPath + "/shadow", Guid.NewGuid()));
        var failed = await AwaitTerminal(client, failedReceipt.GetProperty("executionId").GetGuid());
        if (failed.GetProperty("status").GetString() != "Failed" || string.IsNullOrEmpty(failed.GetProperty("failureCode").GetString()))
            throw new InvalidOperationException("Provider failure was not durably inspectable.");
        Console.WriteLine("Configured Shadow V2 real HTTP/PostgreSQL/JetStream/simulator journey, request recovery, provenance and failure checks passed.");
        await VerifyGuidedAsync(client, await ImportForeSiteWellAsync(client), pressure: false);
        using var simulator = new HttpClient { BaseAddress = new Uri("http://127.0.0.1:5091") };
        using (var reset = await simulator.PostAsJsonAsync("/api/sim/v1/scenarios/reset", new { scenario = "pressure-differential" }))
            reset.EnsureSuccessStatusCode();
        try
        {
            await VerifyGuidedAsync(client, await ImportCygNetWellAsync(client), pressure: true);
            var commands = await Read(await simulator.GetAsync("/api/sim/v1/commands/log"), HttpStatusCode.OK);
            if (commands.GetProperty("received").GetInt32() != 0)
                throw new InvalidOperationException("Guided pressure Shadow execution sent a provider command.");
        }
        finally
        {
            using var reset = await simulator.PostAsJsonAsync("/api/sim/v1/scenarios/reset", new { scenario = "rod-pump-normal" });
            reset.EnsureSuccessStatusCode();
        }
    }

    /// <summary>Imports well 101 through a ForeSite connection (the simulator serves a ForeSite-shaped stand-in) and returns its asset.</summary>
    private static Task<Guid> ImportForeSiteWellAsync(HttpClient client) =>
        ImportAsync(client, "foresite", new { baseUrl = "http://127.0.0.1:5091/foresite" }, "foresite.well", "101");

    /// <summary>Imports facility WELL-102 through a CygNet connection (the Gateway reads the simulator's CygNet stand-in).</summary>
    private static Task<Guid> ImportCygNetWellAsync(HttpClient client) =>
        ImportAsync(client, "cygnet", new { domain = "1", siteService = "SIM.UIS" }, "cygnet.facility", "SIM.UIS::WELL-102");

    private static async Task<Guid> ImportAsync(HttpClient client, string adapterKey, object settings, string kind, string externalId)
    {
        var connection = await Read(await client.PostAsJsonAsync("/api/v1/connections", new
        {
            name = $"Guided E2E {adapterKey} " + Guid.NewGuid().ToString("N")[..8], adapterKey, settings
        }), HttpStatusCode.Created);
        return (await ImportAsync(client, connection.GetProperty("id").GetGuid(), [externalId]))[0];
    }

    /// <summary>Discovers what the connection holds and imports the named objects; returns their assets in the same order.</summary>
    internal static async Task<Guid[]> ImportAsync(HttpClient client, Guid connectionId, string[] externalIds)
    {
        var found = await Read(await client.PostAsync($"/api/v1/connections/{connectionId}/discover", null), HttpStatusCode.OK);
        if (!found.GetProperty("complete").GetBoolean()) throw new InvalidOperationException("Discovery was incomplete: " + found);
        var chosen = externalIds.Select(externalId => found.GetProperty("items").EnumerateArray()
            .Single(item => item.GetProperty("externalId").GetString() == externalId)).ToArray();
        var request = new
        {
            levels = Array.Empty<string>(), snapshotId = found.GetProperty("snapshotId").GetGuid(),
            objects = chosen.Select(item => new
            {
                kind = item.GetProperty("kind").GetString(), externalId = item.GetProperty("externalId").GetString()
            }).ToArray()
        };
        var plan = await Read(await client.PostAsJsonAsync($"/api/v1/connections/{connectionId}/import/preview", request), HttpStatusCode.OK);
        await Read(await client.PostAsJsonAsync($"/api/v1/connections/{connectionId}/import", new
        {
            request.levels, expectedFingerprint = plan.GetProperty("fingerprint").GetString(), request.snapshotId, request.objects
        }), HttpStatusCode.OK);
        var assets = await Read(await client.GetAsync("/api/v1/assets?limit=500"), HttpStatusCode.OK);
        return chosen.Select(item => assets.EnumerateArray().Single(asset =>
            asset.GetProperty("name").GetString() == item.GetProperty("displayName").GetString() &&
            asset.TryGetProperty("ownerConnectionId", out var owner) && owner.ValueKind == JsonValueKind.String &&
            owner.GetGuid() == connectionId).GetProperty("id").GetGuid()).ToArray();
    }

    private static async Task VerifyGuidedAsync(HttpClient client, Guid assetId, bool pressure)
    {
        client.DefaultRequestHeaders.Remove("X-Correlation-ID");
        client.DefaultRequestHeaders.Add("X-Correlation-ID", "ci-guided-shadow-e2e");
        // Guided authoring builds rules modules only. The CygNet pressure check starts from its shipped sample;
        // the ForeSite fillage check is written from scratch, so both ways into a draft reach a configured run.
        var draft = pressure
            ? await Read(await client.PostAsync("/api/v1/guided-module-samples/cygnet-pressure-differential/start", null), HttpStatusCode.OK)
            : await Read(await client.PostAsJsonAsync("/api/v1/guided-module-drafts", new
            {
                manifestJson = FillageManifest("ci.guided-" + Guid.NewGuid().ToString("N")),
                rulesJson = FillageRules
            }), HttpStatusCode.OK);
        var manifestJson = draft.GetProperty("manifestJson").GetString()!;
        // ADR-016: a sample start is its own module with an opaque id, and the sample is recorded as where it came from.
        if (pressure)
        {
            using var started = JsonDocument.Parse(manifestJson);
            var startedId = started.RootElement.GetProperty("moduleId").GetString()!;
            if (!startedId.StartsWith("authoring.", StringComparison.Ordinal) || startedId.Contains("cygnet", StringComparison.OrdinalIgnoreCase) ||
                draft.GetProperty("origin").GetProperty("kind").GetString() != "Sample" ||
                draft.GetProperty("origin").GetProperty("sourceId").GetString() != "cygnet-pressure-differential")
                throw new InvalidOperationException("A sample start must have an opaque module id and the sample as its origin: " + draft);
        }
        else if (draft.TryGetProperty("origin", out _))
            throw new InvalidOperationException("A module written from scratch has no origin: " + draft);
        var draftPath = "/api/v1/guided-module-drafts/" + draft.GetProperty("id").GetGuid();
        var revision = draft.GetProperty("revision").GetInt32();
        (string Name, decimal Value)[] reading = pressure ? [("Casing", 400), ("Tubing", 120)] : [("Fillage", 82)];
        var expectedOutcome = pressure ? "DIFFERENTIAL_NORMAL" : "LOW_FILLAGE";

        // The author's hand-entered reading and the live reading from the imported well give the same answer.
        var preview = await Read(await client.PostAsJsonAsync(draftPath + "/rules-preview", new
        {
            expectedRevision = revision, values = reading.Select(item => new { name = item.Name, value = item.Value })
        }), HttpStatusCode.OK);
        var live = await Read(await client.PostAsJsonAsync(draftPath + "/rules-live-preview",
            new { expectedRevision = revision, assetId }), HttpStatusCode.OK);
        if (preview.GetProperty("outcomeCode").GetString() != expectedOutcome ||
            live.GetProperty("failureCode").ValueKind != JsonValueKind.Null ||
            live.GetProperty("result").GetProperty("outcomeCode").GetString() != expectedOutcome ||
            !live.GetProperty("readings").EnumerateArray().Select(item => item.GetProperty("value").GetDecimal()).Order()
                .SequenceEqual(reading.Select(item => item.Value).Order()))
            throw new InvalidOperationException("Rules preview and live preview disagree with the simulator reading: " + preview + " " + live);
        if (pressure && CalculationValue(preview, "Differential") != 280)
            throw new InvalidOperationException("The pressure differential calculation is wrong: " + preview);

        // Scenarios on each side of the limits travel with the submission as review evidence.
        object[] cases = pressure
            ? [Case("Simulator", ("Casing", 400), ("Tubing", 120)), Case("Over limit", ("Casing", 450), ("Tubing", 120)),
                Case("Inverted", ("Casing", 100), ("Tubing", 120))]
            : [Case("Simulator", ("Fillage", 82)), Case("Healthy", ("Fillage", 95))];
        var submission = await Read(await client.PostAsJsonAsync(draftPath + "/rules-submit",
            new { expectedRevision = revision, cases }), HttpStatusCode.OK);
        var packageSha256 = submission.GetProperty("packageSha256").GetString();
        var review = await Read(await client.GetAsync($"{draftPath}/submissions/{revision}"), HttpStatusCode.OK);
        using (var evidence = JsonDocument.Parse(review.GetProperty("rulesEvidenceJson").GetString()!))
        {
            var outcomes = evidence.RootElement.EnumerateArray().Select(item => item.GetProperty("outcomeCode").GetString()).ToArray();
            string[] expectedOutcomes = pressure
                ? ["DIFFERENTIAL_NORMAL", "DIFFERENTIAL_HIGH", "PRESSURES_INVERTED"]
                : ["LOW_FILLAGE", "FILLAGE_NORMAL"];
            if (review.GetProperty("packageSha256").GetString() != packageSha256 ||
                string.IsNullOrWhiteSpace(review.GetProperty("rulesJson").GetString()) || !outcomes.SequenceEqual(expectedOutcomes))
                throw new InvalidOperationException("The review lost its rules or scenario evidence: " + review);
        }
        var approved = await Read(await client.PostAsJsonAsync($"{draftPath}/submissions/{revision}/approve",
            new { packageSha256, reason = "Simulator rules evidence reviewed" }), HttpStatusCode.OK);
        if (!approved.GetProperty("isEnabled").GetBoolean() || approved.GetProperty("packageSha256").GetString() != packageSha256)
            throw new InvalidOperationException("The reviewed package was not enabled in the catalog.");
        var moduleId = approved.GetProperty("moduleId").GetString();
        var version = approved.GetProperty("version").GetString();
        await AwaitPackagePublication(client, $"/api/v1/logic-modules/{moduleId}/{version}/package-state");

        // An approved version is immutable: it refuses edits, and a new version of the same module starts from its content.
        using var editApproved = await client.PutAsJsonAsync(draftPath, new { expectedRevision = revision, manifestJson });
        if (editApproved.StatusCode != HttpStatusCode.Conflict)
            throw new InvalidOperationException("An approved version accepted an edit: " + editApproved.StatusCode);
        var next = await Read(await client.PostAsync(draftPath + "/new-version", null), HttpStatusCode.OK);
        using var nextManifest = JsonDocument.Parse(next.GetProperty("manifestJson").GetString()!);
        if (nextManifest.RootElement.GetProperty("moduleId").GetString() != moduleId ||
            nextManifest.RootElement.GetProperty("version").GetString() != "1.0.1" ||
            next.GetProperty("id").GetGuid() == draft.GetProperty("id").GetGuid())
            throw new InvalidOperationException("The new version did not continue the approved module: " + next);
        // Gap 11, ADR-016: a copy is a new, separate module (new opaque id, version 1.0.0, its own name) that records what it
        // was copied from, while the new version above stays the same module.
        var copy = await Read(await client.PostAsync(draftPath + "/copy", null), HttpStatusCode.OK);
        using (var copyManifest = JsonDocument.Parse(copy.GetProperty("manifestJson").GetString()!))
        {
            var copyId = copyManifest.RootElement.GetProperty("moduleId").GetString()!;
            var origin = copy.GetProperty("origin");
            if (copyId == moduleId || !copyId.StartsWith("authoring.", StringComparison.Ordinal) ||
                copyManifest.RootElement.GetProperty("version").GetString() != "1.0.0" ||
                copy.GetProperty("id").GetGuid() == next.GetProperty("id").GetGuid() ||
                origin.GetProperty("kind").GetString() != "Module" || origin.GetProperty("sourceId").GetString() != moduleId ||
                origin.GetProperty("sourceVersion").GetString() != version ||
                copy.TryGetProperty("latestReview", out var copyReview) && copyReview.ValueKind != JsonValueKind.Null)
                throw new InvalidOperationException("A copy must be a new module that records the one it was copied from: " + copy);
        }
        var approvedManifest = approved.GetProperty("manifestJson").GetString();
        // A keyed module takes its bindings from the imported asset's own connection, exactly as the web does.
        var resolution = await Read(await client.PostAsJsonAsync("/api/v1/configured-logic/resolve-inputs", new
        {
            moduleManifestJson = approvedManifest,
            assetBindings = new[] { new { role = "well", assetId, parameterOverridesJson = "{}" } }
        }), HttpStatusCode.OK);
        // Each input's readiness travels as a closed value beside the bindings; this module's inputs are all readable.
        var inputChecks = resolution.GetProperty("inputs");
        if (inputChecks.GetArrayLength() == 0 || inputChecks.EnumerateArray().Any(input => input.GetProperty("readiness").GetString() != "Ready"))
            throw new InvalidOperationException("Input resolution did not report every input Ready: " + resolution);
        var dataBindings = resolution.GetProperty("dataBindings");
        var configuration = await Read(await client.PostAsJsonAsync("/api/v1/configured-logic", new
        {
            name = "Guided Shadow E2E", moduleManifestJson = approvedManifest, parametersJson = "{}",
            assetBindings = new[] { new { role = "well", assetId, parameterOverridesJson = "{}" } },
            dataBindings, schedule = (object?)null
        }), HttpStatusCode.Created);
        var configurationId = configuration.GetProperty("id").GetGuid();
        var configurationRevision = configuration.GetProperty("revisions")[0].GetProperty("id").GetGuid();
        var path = $"/api/v1/configured-logic/{configurationId}/revisions/{configurationRevision}";
        await Read(await client.PostAsync(path + "/validate", null), HttpStatusCode.OK);
        await Activate(client, path + "/activate", "none");
        var receipt = SingleReceipt(await Send(client, path + "/shadow", Guid.NewGuid()));
        var result = await AwaitTerminal(client, receipt.GetProperty("executionId").GetGuid());
        if (result.GetProperty("status").GetString() != "Completed" || result.GetProperty("mode").GetString() != "Shadow" ||
            result.GetProperty("correlationId").GetString() != "ci-guided-shadow-e2e" ||
            result.GetProperty("resultCode").GetString() != expectedOutcome)
            throw new InvalidOperationException("The configured worker execution diverged from the guided preview: " + result);
        using var output = JsonDocument.Parse(result.GetProperty("outputJson").GetString()!);
        var observations = output.RootElement.GetProperty("inputObservations").EnumerateArray().ToArray();
        decimal[] expected = pressure ? [120, 400] : [82];
        if (observations.Any(item => item.GetProperty("assetId").GetGuid() != assetId) ||
            !observations.Select(item => item.GetProperty("value").GetDecimal()).Order().SequenceEqual(expected) ||
            output.RootElement.GetProperty("controlIntents").GetArrayLength() != 0)
            throw new InvalidOperationException("The guided run lost input provenance or emitted a control intent.");
        if (pressure && output.RootElement.GetProperty("engineeringResults").EnumerateArray()
                .Single(item => item.GetProperty("id").GetString() == "Differential").GetProperty("value").GetDecimal() != 280)
            throw new InvalidOperationException("Pressure differential diverged from preview: " + output.RootElement);
        if (pressure)
        {
            using var simulator = new HttpClient { BaseAddress = new Uri("http://127.0.0.1:5091") };
            using var changed = await simulator.PutAsJsonAsync("/api/sim/v1/assets/WELL-102/current/CasingPressure",
                new { value = 400, unit = "psi", quality = "Bad" });
            changed.EnsureSuccessStatusCode();
            var badReceipt = SingleReceipt(await Send(client, path + "/shadow", Guid.NewGuid()));
            var badRun = await AwaitTerminal(client, badReceipt.GetProperty("executionId").GetGuid());
            if (badRun.GetProperty("status").GetString() != "Failed" ||
                badRun.GetProperty("failureCode").GetString() != "EXECUTION_INPUT_QUALITY_REJECTED")
                throw new InvalidOperationException("The worker accepted a bad pressure reading: " + badRun);
        }
        Console.WriteLine($"Guided rules draft, live preview, review, approval and configured Shadow execution passed for {(pressure ? "pressure differential" : "pump fillage")}.");
    }

    internal static object Case(string name, params (string Name, decimal Value)[] values) =>
        new { name, values = values.Select(item => new { name = item.Name, value = item.Value }) };

    private static decimal? CalculationValue(JsonElement preview, string name) =>
        preview.GetProperty("calculations").EnumerateArray()
            .FirstOrDefault(item => item.GetProperty("name").GetString() == name) is { ValueKind: JsonValueKind.Object } found
            ? found.GetProperty("value").GetDecimal() : null;

    /// <summary>A ForeSite pump fillage module written from scratch: one current input, read through ForeSite.</summary>
    private static string FillageManifest(string moduleId) => JsonSerializer.Serialize(new
    {
        manifestVersion = 2, moduleId, version = "1.0.0", displayName = "Guided pump fillage", publisher = "WellSite AutoPilot",
        runtime = "DotNet", executionProfile = "ScheduledOneShot", entryPoint = "contract.unset", minimumSdkVersion = "1.2.0",
        requiredAdapterKey = "foresite",
        assetRequirements = new[] { new { role = "well", minimumCount = 1, maximumCount = 1, requiredTraits = Array.Empty<string>() } },
        dataRequirements = new[] { new { id = "fillage", assetRole = "well", quantity = "PumpFillage", access = "Current",
            canonicalUnit = "%", maximumAgeSeconds = 60, allowUncertainQuality = false,
            valueSchema = new { schemaId = "authoring.fillage.number/v1", schema = new { type = "number" } },
            requiredCapability = "engineering.current", alias = "Fillage" } },
        commandRequirements = Array.Empty<object>(), outputRequirements = Array.Empty<object>()
    });

    private const string FillageRules = """
        {
          "parameters": [{ "id": "LowFillage", "unit": "%", "default": 90, "minimum": 0, "maximum": 100, "assignable": true }],
          "constraints": [],
          "calculations": [],
          "rules": [
            { "id": "Low", "when": "Fillage < LowFillage", "reason": "Pump fillage ({Fillage} %) is below {LowFillage} %.",
              "reasonCode": "FILLAGE_BELOW_LIMIT", "outcomeCode": "LOW_FILLAGE", "title": "Low pump fillage", "recommend": null },
            { "id": "Normal", "when": "true", "reason": "Pump fillage ({Fillage} %) is within the limit.",
              "reasonCode": "FILLAGE_WITHIN_LIMIT", "outcomeCode": "FILLAGE_NORMAL", "title": "Pump fillage is normal", "recommend": null }
          ]
        }
        """;

    internal static async Task AwaitPackagePublication(HttpClient client, string path)
    {
        JsonElement state = default;
        for (var attempt = 0; attempt < 60; attempt++)
        {
            state = await Read(await client.GetAsync(path), HttpStatusCode.OK);
            if (state.GetProperty("publicationRecorded").GetBoolean() && state.GetProperty("objectAvailable").GetBoolean()) return;
            await Task.Delay(500);
        }
        throw new InvalidOperationException("The approved package did not reach the object store: " + state);
    }

    internal static async Task Activate(HttpClient client, string path, string reviewedActiveRevision)
    {
        using var message = new HttpRequestMessage(HttpMethod.Post, path);
        message.Headers.TryAddWithoutValidation("If-Match", "\"" + reviewedActiveRevision + "\"");
        await Read(await client.SendAsync(message), HttpStatusCode.OK);
    }
    /// <summary>A single-well configuration's run starts exactly one execution; returns its receipt.</summary>
    internal static JsonElement SingleReceipt(JsonElement run)
    {
        var receipts = run.GetProperty("receipts");
        if (receipts.GetArrayLength() != 1)
            throw new InvalidOperationException("A single-well Shadow run did not return exactly one receipt.");
        return receipts[0];
    }
    internal static async Task<JsonElement> Send(HttpClient client, string path, Guid requestId)
    {
        // Requests are Serializable, so a replay can lose to the worker updating the same execution's status and
        // come back as a transient conflict. The documented client behaviour is to reload and retry; a conflict that
        // persists still fails the check.
        for (var attempt = 1; ; attempt++)
        {
            var response = await client.PostAsJsonAsync(path, new { requestId });
            if (response.StatusCode != HttpStatusCode.Conflict || attempt == 6) return await Read(response, HttpStatusCode.OK);
            response.Dispose();
            await Task.Delay(250);
        }
    }
    internal static async Task<JsonElement> AwaitTerminal(HttpClient client, Guid executionId)
    {
        for (var attempt = 0; attempt < 60; attempt++)
        {
            var result = await Read(await client.GetAsync("/api/v1/executions/" + executionId), HttpStatusCode.OK);
            if (result.GetProperty("status").GetString() is "Completed" or "Failed") return result;
            await Task.Delay(500);
        }
        throw new InvalidOperationException("Configured Shadow execution did not complete.");
    }
    internal static async Task<JsonElement> Read(HttpResponseMessage response, HttpStatusCode expected)
    {
        using (response)
        {
            var body = await response.Content.ReadAsStringAsync();
            if (response.StatusCode != expected) throw new InvalidOperationException($"Expected {expected}, got {response.StatusCode}: {body}");
            using var document = JsonDocument.Parse(body);
            return document.RootElement.Clone();
        }
    }
}
