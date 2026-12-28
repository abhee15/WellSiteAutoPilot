namespace WellSiteAutoPilot.Integration.Contracts.Providers;

/// <summary>
/// One kind of object an adapter serves, as its discovery reports it: the resource kind on every imported binding, the words
/// people use for it, and optionally how the provider classifies such objects (ForeSite's well type). Readings are declared per
/// resource kind on the descriptor's operations, so a provider with wells and meters declares two asset types.
/// </summary>
public sealed record AdapterAssetType(string ResourceKind, AdapterAssetNoun Noun, AdapterAssetClassification? Classification = null);

/// <summary>
/// How a provider classifies the objects of one asset type, where a reading exists for some classes only. Discovery records the
/// class as the Asset attribute <paramref name="AttributeKey"/>, which must be one of the descriptor's grouping fields kept as an
/// attribute. A read operation names the classes it applies to in <see cref="AdapterOperationDescriptor.AppliesTo"/>.
/// </summary>
public sealed record AdapterAssetClassification(string AttributeKey, string Label, IReadOnlyList<AdapterAssetClass> Classes);

/// <summary>One class: <paramref name="Key"/> is the attribute value discovery records, <paramref name="DisplayName"/> the provider's own name for it.</summary>
public sealed record AdapterAssetClass(string Key, string DisplayName);

/// <summary>An asset type an adapter serves and what can be read from it.</summary>
public sealed record AdapterAssetReads(AdapterAssetType AssetType, AdapterReadRule Rule);

/// <summary>
/// What a descriptor must get right about its asset types and applicability before it is installed. The Gateway refuses to start
/// with a descriptor that has problems, so authoring, the offline stubs and execution never see an ambiguous description.
/// </summary>
public static class AdapterDescriptionCheck
{
    public const int MaximumAssetTypes = 16;
    public const int MaximumClasses = 64;

    /// <summary>Every problem with the descriptor's asset types and read applicability, in words for the adapter's author; empty when there are none.</summary>
    public static IReadOnlyList<string> Problems(AdapterDescriptor descriptor)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        var problems = new List<string>();
        var types = descriptor.AuthoringAssetTypes();
        if (types.Count > MaximumAssetTypes) problems.Add($"It declares {types.Count} asset types; at most {MaximumAssetTypes} are allowed.");
        foreach (var type in types)
        {
            if (string.IsNullOrWhiteSpace(type.ResourceKind)) problems.Add("An asset type has no resource kind.");
            if (type.Noun is null || string.IsNullOrWhiteSpace(type.Noun.Singular) || string.IsNullOrWhiteSpace(type.Noun.Plural))
                problems.Add($"Asset type '{type.ResourceKind}' needs a singular and a plural noun.");
            if (type.Classification is { } classification) problems.AddRange(ClassificationProblems(descriptor, type.ResourceKind, classification));
        }
        foreach (var kind in types.GroupBy(type => type.ResourceKind, StringComparer.Ordinal).Where(group => group.Count() > 1))
            problems.Add($"Asset type '{kind.Key}' is declared more than once.");

        var byKind = types.GroupBy(type => type.ResourceKind, StringComparer.Ordinal).ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal);
        foreach (var operation in descriptor.ReadOperations())
        {
            if (operation.ResourceKind is not null && !byKind.ContainsKey(operation.ResourceKind))
                problems.Add($"Read '{operation.Key}' is on resource kind '{operation.ResourceKind}', which is not one of the declared asset types.");
            if (operation.QuantityPattern is { } pattern) problems.AddRange(PatternProblems(operation, pattern));
            problems.AddRange(AttributeProblems(operation));
            if (operation.AppliesTo is not { } classes) continue;
            var classification = operation.ResourceKind is not null && byKind.TryGetValue(operation.ResourceKind, out var type) ? type.Classification : null;
            if (classification is null)
                problems.Add($"Read '{operation.Key}' names the classes it applies to, but its asset type has no classification.");
            else if (operation.Quantity is null)
                problems.Add($"Read '{operation.Key}' names the classes it applies to, but has no quantity to apply them to.");
            else if (classes.Count == 0 || classes.Any(item => !classification.Classes.Any(known => known.Key == item)) ||
                     classes.Distinct(StringComparer.Ordinal).Count() != classes.Count)
                problems.Add($"Read '{operation.Key}' must name one or more distinct classes of '{classification.AttributeKey}'.");
        }

        // Two reads of the same reading on one asset type must agree on where it applies, or the answer would depend on order.
        // A family's quantity is only its example, so it is not one of the named readings compared here.
        foreach (var group in descriptor.ReadOperations()
                     .Where(operation => operation.ResourceKind is not null && operation.Quantity is not null && operation.QuantityPattern is null)
                     .GroupBy(operation => (operation.ResourceKind, operation.CapabilityId, operation.Quantity)))
        {
            var sets = group.Select(operation => operation.AppliesTo is null ? "*" : string.Join(',', operation.AppliesTo.Order(StringComparer.Ordinal)))
                .Distinct(StringComparer.Ordinal).Count();
            if (sets > 1)
                problems.Add($"Reads of '{group.Key.Quantity}' ({group.Key.CapabilityId}) on '{group.Key.ResourceKind}' disagree on which classes they apply to.");
        }
        problems.AddRange(AdapterReadFailures.Problems(descriptor));
        return problems;
    }

    /// <summary>
    /// A reading family names its own example, which must be one of its names. Setpoint names follow the platform's own group and
    /// element form, and a structured read has an exact schema, so neither is a family; classes apply to one named reading only.
    /// </summary>
    private static IEnumerable<string> PatternProblems(AdapterOperationDescriptor operation, string pattern)
    {
        if (!AdapterQuantityNames.IsValidPattern(pattern))
            yield return $"Read '{operation.Key}' has a quantity pattern that is empty, longer than {AdapterQuantityNames.MaximumPatternLength} characters or not a valid pattern.";
        else if (!AdapterQuantityNames.Matches(pattern, operation.Quantity))
            yield return $"Read '{operation.Key}' has a quantity pattern, so its quantity must be an example the pattern matches.";
        if (operation.CapabilityId == AdapterReadRules.EngineeringSetpointCapability ||
            !AdapterReadRules.IsScalarCapability(operation.CapabilityId) && operation.CapabilityId != AdapterReadRules.EngineeringHistoryCapability)
            yield return $"Read '{operation.Key}' has a quantity pattern, which only a scalar current, daily, well test, alarm or history read may have.";
        if (operation.AppliesTo is not null)
            yield return $"Read '{operation.Key}' has a quantity pattern and names classes; classes apply to one named reading only.";
    }

    public const int MaximumValueExamples = 64;

    /// <summary>
    /// An asset attribute is one named fact read as text: it is configuration, has a name a module can read it by, carries no unit,
    /// schema or pattern, and its value examples are short, distinct and plain. Value examples belong to attributes only.
    /// </summary>
    private static IEnumerable<string> AttributeProblems(AdapterOperationDescriptor operation)
    {
        if (operation.CapabilityId != AdapterReadRules.AssetAttributeCapability)
        {
            if (operation.ValueExamples is not null)
                yield return $"Read '{operation.Key}' lists value examples, which only an asset attribute read may have.";
            yield break;
        }
        if (operation.Capability != ProviderCapabilityKind.ConfigurationData)
            yield return $"Read '{operation.Key}' is an asset attribute, so it must be declared as configuration data.";
        if (!AdapterReadRules.IsPointName(operation.Quantity))
            yield return $"Read '{operation.Key}' is an asset attribute and needs a name of letters, digits and underscores, starting with a letter.";
        if (operation.Unit is not null || operation.StructuredSchemaId is not null)
            yield return $"Read '{operation.Key}' is an asset attribute, which is text with no unit or schema.";
        if (operation.ValueExamples is { } examples && (examples.Count is 0 or > MaximumValueExamples ||
            examples.Any(value => value is not { Length: > 0 and <= 64 } || value.Trim() != value || value.Any(char.IsControl)) ||
            examples.Distinct(StringComparer.Ordinal).Count() != examples.Count))
            yield return $"Read '{operation.Key}' must list 1 to {MaximumValueExamples} different value examples of 1 to 64 plain characters.";
    }

    private static IEnumerable<string> ClassificationProblems(AdapterDescriptor descriptor, string kind, AdapterAssetClassification classification)
    {
        if (string.IsNullOrWhiteSpace(classification.AttributeKey) || string.IsNullOrWhiteSpace(classification.Label))
            yield return $"The classification of '{kind}' needs an attribute key and a label.";
        else if (!(descriptor.GroupingFields ?? []).Any(field => field.Key == classification.AttributeKey && field.AsAttribute))
            yield return $"The classification of '{kind}' reads attribute '{classification.AttributeKey}', which discovery does not keep as an attribute.";
        var classes = classification.Classes ?? [];
        if (classes.Count is 0 or > MaximumClasses)
            yield return $"The classification of '{kind}' must list between 1 and {MaximumClasses} classes.";
        if (classes.Any(item => item is null || string.IsNullOrWhiteSpace(item.Key) || string.IsNullOrWhiteSpace(item.DisplayName)))
            yield return $"Every class of '{kind}' needs a key and a name.";
        else if (classes.Select(item => item.Key).Distinct(StringComparer.Ordinal).Count() != classes.Count)
            yield return $"The classification of '{kind}' lists a class more than once.";
    }
}
