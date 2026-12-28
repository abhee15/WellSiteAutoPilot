using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Serialization;
using WellSiteAutoPilot.Domain.Logic;
using WellSiteAutoPilot.Failures;
using WellSiteAutoPilot.Integration.Contracts.Providers;

namespace WellSiteAutoPilot.Application.Logic.Rules;

/// <summary>
/// Turns an authored contract and its rules into the immutable package that is reviewed, approved and run.
/// The package is a declarative module (one decision, or several under the decisions entry point), so it reads
/// scalar numbers only (current readings and, by capability,
/// the latest production-day value); anything else is refused
/// here, with a reason, instead of being packaged and failing at run time.
/// </summary>
public static class RulesPackageBuilder
{
    private const string CurrentCapability = "engineering.current";
    private static readonly global::System.Text.RegularExpressions.Regex AliasPattern =
        new("^[A-Za-z_][A-Za-z0-9_]*$", global::System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    private static readonly DateTimeOffset ZipEpoch = new(1980, 1, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() }
    };

    /// <summary>
    /// The manifest a rules module runs under, after every check a submitted draft must pass: at least one input and one rule,
    /// inputs a module can read, one setpoint and unit per command, and a definition that checks against the inputs. A rules
    /// package and a module written from rules as code both start from it.
    /// </summary>
    public static async Task<LogicModuleManifest> ExecutableManifestAsync(
        LogicModuleManifest manifest, RulesDefinition definition, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        ArgumentNullException.ThrowIfNull(definition);
        cancellationToken.ThrowIfCancellationRequested();

        if (manifest.DataRequirements.Count == 0)
            throw Invalid("GUIDED_RULES_INPUT_REQUIRED", "Add at least one input before submitting.");
        if (definition.Rules.Count == 0)
            throw Invalid("GUIDED_RULES_RULE_REQUIRED", "Add at least one rule before submitting.");
        foreach (var input in manifest.DataRequirements)
        {
            if (input.Access == "History" ? input.RequiredCapability is not (null or AdapterReadRules.EngineeringHistoryCapability)
                    : input.Access != "Current" || input.RequiredCapability is not (null or CurrentCapability) &&
                        !AdapterReadRules.IsDeclaredByCapability(input.RequiredCapability))
                throw Invalid("GUIDED_RULES_INPUT_UNSUPPORTED",
                    "Only current, daily, well test, setpoint, alarm count, asset attribute and windowed history values can run in a module today. Remove '" + input.Quantity + "' or use one of those.");
        }

        var names = manifest.DataRequirements.Select(input => input.Name).ToArray();
        if (manifest.DataRequirements.Any(input => input.Alias is { } alias && !AliasPattern.IsMatch(alias)))
            throw Invalid("GUIDED_RULES_INPUT_ALIAS_INVALID",
                "An input name may use letters, digits and underscores, and must not start with a digit.");
        if (names.Distinct(StringComparer.Ordinal).Count() != names.Length)
            throw Invalid("GUIDED_RULES_INPUT_NAME_DUPLICATE",
                "Two inputs share a name. Give one of them a different name, for example a Daily prefix.");

        var conflicting = definition.Rules.SelectMany(rule => rule.Recommendations).Where(recommend => !string.IsNullOrWhiteSpace(recommend.Command))
            .GroupBy(recommend => recommend.Command!.Trim(), StringComparer.Ordinal)
            .FirstOrDefault(group => group.Select(recommend => (recommend.Setpoint.Trim(),
                string.IsNullOrWhiteSpace(recommend.Unit) ? null : recommend.Unit.Trim())).Distinct().Count() > 1);
        if (conflicting is not null)
            throw Invalid("GUIDED_RULES_COMMAND_CONFLICT",
                "The command '" + conflicting.Key + "' is sent with different setpoints or units. Use one setpoint and unit for each command.");

        var issues = RulesEngine.Validate(definition, manifest.DataRequirements.Select(RulesInput.From).ToArray())
            .Concat(RulesEngine.ValidateRequirements(definition, manifest.DataRequirements)).ToArray();
        if (issues.Length != 0)
            throw Invalid(issues[0].Code, issues[0].Message);

        using var schema = JsonDocument.Parse(DeclarativeRulesModule.ParameterSchemaJson(definition));
        var executable = manifest with
        {
            ManifestVersion = 1,
            // A module that makes several decisions runs as its own entry point and reports each decision; it and a module
            // with yes or no calculations need SDK 1.3.
            EntryPoint = definition.ModuleEntryPoint,
            MinimumSdkVersion = definition.MinimumSdkVersion,
            OutputRequirements = null,
            CommandRequirements = DeclaredCommands(manifest, definition),
            // A window a setting chooses is stated in full (the setting's unit, and its default as the window), so a run
            // resolves it from the manifest alone.
            DataRequirements = manifest.DataRequirements
                .Select(input => RulesEngine.WithWindowSetting(definition, input) with
                {
                    ValueSchema = null,
                    RequiredCapability = AdapterReadRules.IsDeclaredByCapability(input.RequiredCapability) ? input.RequiredCapability : null
                }).ToArray(),
            ParameterSchema = schema.RootElement.Clone()
        };
        await LogicModuleManifestValidator.ValidateSchemasAsync(executable, cancellationToken);
        return executable;
    }

    public static async Task<GuidedModuleArtifact> BuildAsync(
        LogicModuleManifest manifest, RulesDefinition definition, CancellationToken cancellationToken = default)
    {
        var executable = await ExecutableManifestAsync(manifest, definition, cancellationToken);

        using var buffer = new MemoryStream();
        using (var archive = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            var manifestEntry = archive.CreateEntry("manifest.json", CompressionLevel.Optimal);
            manifestEntry.LastWriteTime = ZipEpoch;
            await using (var destination = manifestEntry.Open())
                await JsonSerializer.SerializeAsync(destination, executable, Options, cancellationToken);

            var payload = archive.CreateEntry(DeclarativeRulesModule.PayloadPath, CompressionLevel.Optimal);
            payload.LastWriteTime = ZipEpoch;
            await using (var destination = payload.Open())
            await using (var writer = new StreamWriter(destination))
                // Notes are for the people who write and review the module; the run reads the logic without them.
                await writer.WriteAsync(definition.WithoutNotes().ToJson().AsMemory(), cancellationToken);
        }

        buffer.Position = 0;
        var inspected = await LogicModulePackageReader.ReadAsync(buffer, cancellationToken);
        return new GuidedModuleArtifact(buffer.ToArray(), inspected);
    }

    /// <summary>One declared command per distinct command a rule names, so the gate and a policy can see what the module may ask for.</summary>
    private static LogicCommandRequirement[] DeclaredCommands(LogicModuleManifest manifest, RulesDefinition definition) =>
        definition.Rules.SelectMany(rule => rule.Recommendations).Where(recommend => !string.IsNullOrWhiteSpace(recommend.Command))
            .GroupBy(recommend => recommend.Command!.Trim(), StringComparer.Ordinal)
            .Select(group => new LogicCommandRequirement(
                "cmd-" + group.Key.ToLowerInvariant(), manifest.DataRequirements.First().AssetRole, group.Key,
                group.First()!.Setpoint.Trim(), string.IsNullOrWhiteSpace(group.First()!.Unit) ? null : group.First()!.Unit!.Trim()))
            .ToArray();

    private static WellSiteAutoPilotException Invalid(string code, string message) =>
        new(code, FailureKind.Validation, message);
}
