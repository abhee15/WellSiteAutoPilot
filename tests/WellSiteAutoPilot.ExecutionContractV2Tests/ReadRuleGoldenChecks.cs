using System.Security.Cryptography;
using System.Text;
using WellSiteAutoPilot.Integration.Contracts.Providers;
using WellSiteAutoPilot.Tests.Shared;

namespace WellSiteAutoPilot.ExecutionContractV2Tests;

/// <summary>
/// Pins every read decision the ForeSite and simulator rules make across a fixed probe matrix. Provider-neutral work on how rules
/// are built (descriptor-derived, per adapter) must leave these byte-identical: change the pin only when a provider's behaviour
/// is meant to change.
/// </summary>
internal static class ReadRuleGoldenChecks
{
    private const string ForeSiteFingerprint = "A767C57C32CA067C";
    private const string SimulatorFingerprint = "11522BEA8F9FBBBC";

    private static readonly string?[] Capabilities =
    [
        null, AdapterReadRules.EngineeringCurrentCapability, AdapterReadRules.EngineeringDailyCapability,
        AdapterReadRules.EngineeringWellTestCapability, AdapterReadRules.EngineeringWellTestValidCapability,
        AdapterReadRules.EngineeringSetpointCapability,
        AdapterReadRules.EngineeringHistoryCapability, AdapterReadRules.EngineeringAlarmCapability,
        AdapterReadRules.StructuredCurrentCapability, "unknown.capability"
    ];

    private static readonly string?[] SchemaIds = [null, ForeSiteSurfaceCard.SchemaId, "other/v1"];

    public static void Run()
    {
        Check("foresite", ForeSiteFingerprint);
        Check("simulator", SimulatorFingerprint);
        Console.WriteLine("Read rule golden checks passed.");
    }

    private static void Check(string adapterKey, string expected)
    {
        var rule = ShippedReadRules.Find(adapterKey) ?? throw new InvalidOperationException(adapterKey + " has no read rule.");
        var actual = Fingerprint(rule);
        if (actual != expected)
            throw new InvalidOperationException($"The {adapterKey} read rule's decisions changed (fingerprint {actual}).");
    }

    private static string Fingerprint(AdapterReadRule rule)
    {
        var text = new StringBuilder();
        text.Append(rule.AdapterKey).Append('|').Append(rule.ResourceKind).Append('|').Append(rule.CurrentValuesOnly).Append('\n');
        var quantities = ForeSiteSurveillanceCatalogue.Quantities
            .Concat(AdapterReadRules.SimulatorQuantities)
            .Concat(["SetPoints:POLoadSP", "SetPoints#1:POLoadSP", "UNICO:UMINSPM", "VSD_SPEED_CFG_2#2:Sec4ScaSpd", "POLoadSP", "SetPoints:", ":POLoadSP"])
            .Concat(ForeSiteLatestWellTestContract.QuantityFields)
            .Concat([ForeSiteSurfaceCard.Quantity, "RodLoad", "Bogus", "WellId", "Id", "", "1Bad", "Has Space", "ProducedOil_24h",
                ForeSiteAlarmContract.CountQuantity, ForeSiteAlarmContract.CountOfType(12), "ActiveAlarmCount:0", "ActiveAlarmCount:x"])
            .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
        foreach (var quantity in quantities)
        {
            text.Append(quantity).Append(':')
                .Append(rule.AllowsHistoryRead(quantity) ? 'H' : '-')
                .Append(rule.ServesDaily(quantity, AdapterReadRules.EngineeringDailyCapability) ? 'D' : '-')
                .Append(rule.ServesWellTest(quantity, AdapterReadRules.EngineeringWellTestCapability) ? 'W' : '-')
                .Append(rule.ServesWellTestValid(quantity, AdapterReadRules.EngineeringWellTestValidCapability) ? 'V' : '-')
                .Append(rule.ServesSetpoint(quantity, AdapterReadRules.EngineeringSetpointCapability) ? 'S' : '-')
                .Append(rule.ServesAlarmCount(quantity, AdapterReadRules.EngineeringAlarmCapability) ? 'A' : '-');
            foreach (var capability in Capabilities)
            {
                foreach (var schemaId in SchemaIds)
                    text.Append(rule.AllowsCurrentRead(quantity, capability, schemaId) ? '1' : '0');
                text.Append(rule.AllowsScalarCurrentDeclaration(quantity, capability, "number") ? '1' : '0')
                    .Append(rule.AllowsScalarCurrentDeclaration(quantity, capability, "object") ? '1' : '0');
            }
            text.Append('\n');
        }
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString())))[..16];
    }
}
