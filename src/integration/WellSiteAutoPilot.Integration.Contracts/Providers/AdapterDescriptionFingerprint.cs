using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;

namespace WellSiteAutoPilot.Integration.Contracts.Providers;

/// <summary>
/// A fingerprint of what module authoring learns from a descriptor (<see cref="AdapterDescriptor.DescriptionVersion"/>): its asset
/// types and their classifications, its reads (capability, quantity, resource kind, unit, schema and the classes each applies to),
/// its read groups, its external sources and its asset noun. Wording that only helps people (descriptions, documentation, labels
/// of reads) is left out, so rewording a read needs no new version. CI records the fingerprint of every description version and
/// fails when a descriptor's surface changes without a new version.
/// </summary>
public static class AdapterDescriptionFingerprint
{
    /// <summary>The surface, as canonical JSON with every list in a fixed order.</summary>
    public static string Surface(AdapterDescriptor descriptor)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        static JsonArray Sorted(IEnumerable<string>? values) =>
            new((values ?? []).Order(StringComparer.Ordinal).Select(value => (JsonNode?)value).ToArray());
        static JsonObject Noun(AdapterAssetNoun noun) => new() { ["singular"] = noun.Singular, ["plural"] = noun.Plural };
        var surface = new JsonObject
        {
            ["key"] = descriptor.Key,
            ["assetNoun"] = Noun(descriptor.AssetNoun ?? AdapterAssetNoun.Well),
            ["externalSources"] = new JsonArray((descriptor.ExternalSources ?? []).OrderBy(source => source.Key, StringComparer.Ordinal)
                .Select(source => (JsonNode?)new JsonObject { ["key"] = source.Key, ["displayName"] = source.DisplayName }).ToArray()),
            ["assetTypes"] = new JsonArray(descriptor.AuthoringAssetTypes().Select(type => (JsonNode?)new JsonObject
            {
                ["resourceKind"] = type.ResourceKind,
                ["noun"] = Noun(type.Noun),
                ["classification"] = type.Classification is not { } classification ? null : new JsonObject
                {
                    ["attributeKey"] = classification.AttributeKey,
                    ["label"] = classification.Label,
                    ["classes"] = new JsonArray(classification.Classes.Select(item =>
                        (JsonNode?)new JsonObject { ["key"] = item.Key, ["displayName"] = item.DisplayName }).ToArray())
                }
            }).ToArray()),
            ["reads"] = new JsonArray(descriptor.ReadOperations().OrderBy(operation => operation.Key, StringComparer.Ordinal)
                .Select(operation => (JsonNode?)new JsonObject
                {
                    ["key"] = operation.Key,
                    ["capability"] = operation.Capability.ToString(),
                    ["capabilityId"] = operation.CapabilityId,
                    ["contractVersion"] = operation.ContractVersion,
                    ["quantity"] = operation.Quantity,
                    ["resourceKind"] = operation.ResourceKind,
                    ["unit"] = operation.Unit,
                    ["structuredSchemaId"] = operation.StructuredSchemaId,
                    ["appliesTo"] = operation.AppliesTo is null ? null : Sorted(operation.AppliesTo)
                }).ToArray()),
            ["readGroups"] = new JsonArray(descriptor.ReadCapabilityGroups().OrderBy(group => group.Key, StringComparer.Ordinal)
                .Select(group => (JsonNode?)new JsonObject
                {
                    ["key"] = group.Key,
                    ["contractVersion"] = group.ContractVersion,
                    ["operationKeys"] = Sorted(group.OperationKeys)
                }).ToArray())
        };
        return surface.ToJsonString();
    }

    /// <summary>The SHA-256 of <see cref="Surface"/>, as lower-case hex.</summary>
    public static string Of(AdapterDescriptor descriptor) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(Surface(descriptor))));
}
