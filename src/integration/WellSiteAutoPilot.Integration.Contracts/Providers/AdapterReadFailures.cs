using System.Collections.Frozen;
using System.Text.Json.Serialization;

namespace WellSiteAutoPilot.Integration.Contracts.Providers;

/// <summary>
/// What a refused read means for a module input, whichever provider refused it. Live preview and runs act on the meaning, never
/// on a provider's own code, so an adapter added later is treated exactly like the ones that shipped with the platform.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter<AdapterReadFailureMeaning>))]
public enum AdapterReadFailureMeaning
{
    /// <summary>The provider serves the reading for this object but has no value for it now. An optional input is left out.</summary>
    NoValue = 0,

    /// <summary>The provider returned a value that cannot be used: not a number, an impossible timestamp. Never left out.</summary>
    InvalidValue = 1,

    /// <summary>The provider does not serve this reading for this object at all. A mistake in the module or its binding.</summary>
    NotServed = 2
}

/// <summary>One of an adapter's own read failure codes and what it means for a module input.</summary>
public sealed record AdapterReadFailure(string Code, AdapterReadFailureMeaning Meaning);

/// <summary>
/// Turns a read failure code into its meaning: the platform's own input codes, which any adapter may use, and otherwise what the
/// adapter declares in <see cref="AdapterDescriptor.ReadFailures"/>. A code nobody declares has no meaning, and is treated as a
/// read that failed.
/// </summary>
public static class AdapterReadFailures
{
    public const int MaximumDeclared = 32;

    /// <summary>Codes the platform defines for every adapter to use, so a shared outcome has one name everywhere.</summary>
    public static FrozenDictionary<string, AdapterReadFailureMeaning> Platform { get; } = new Dictionary<string, AdapterReadFailureMeaning>
    {
        ["EXECUTION_INPUT_WELL_TEST_MISSING"] = AdapterReadFailureMeaning.NoValue,
        ["EXECUTION_INPUT_SETPOINT_MISSING"] = AdapterReadFailureMeaning.NoValue,
        ["EXECUTION_INPUT_HISTORY_EMPTY"] = AdapterReadFailureMeaning.NoValue,
        ["EXECUTION_INPUT_WELL_TEST_NOT_VALID"] = AdapterReadFailureMeaning.InvalidValue
    }.ToFrozenDictionary(StringComparer.Ordinal);

    /// <summary>The meaning of <paramref name="code"/> from <paramref name="adapter"/>, or null when neither the platform nor the adapter declares it.</summary>
    public static AdapterReadFailureMeaning? Meaning(AdapterDescriptor? adapter, string? code)
    {
        if (string.IsNullOrEmpty(code)) return null;
        if (Platform.TryGetValue(code, out var meaning)) return meaning;
        return adapter?.ReadFailures?.FirstOrDefault(failure => failure is not null && string.Equals(failure.Code, code, StringComparison.Ordinal))?.Meaning;
    }

    /// <summary>Every problem with the descriptor's declared read failures, in words for the adapter's author; empty when there are none.</summary>
    public static IEnumerable<string> Problems(AdapterDescriptor descriptor)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        var declared = descriptor.ReadFailures ?? [];
        if (declared.Count > MaximumDeclared)
            yield return $"It declares {declared.Count} read failures; at most {MaximumDeclared} are allowed.";
        foreach (var failure in declared)
        {
            if (failure is null || !IsCode(failure.Code))
                yield return "Every declared read failure needs a code of capital letters, digits and underscores, starting with a letter.";
            else if (Platform.ContainsKey(failure.Code))
                yield return $"Read failure '{failure.Code}' is a platform code; its meaning is the platform's and is not declared again.";
            else if (!Enum.IsDefined(failure.Meaning))
                yield return $"Read failure '{failure.Code}' has no known meaning.";
        }
        foreach (var code in declared.Where(failure => failure is not null && IsCode(failure.Code))
                     .GroupBy(failure => failure.Code, StringComparer.Ordinal).Where(group => group.Count() > 1).Select(group => group.Key))
            yield return $"Read failure '{code}' is declared more than once.";
    }

    // The same shape the Server accepts from the Gateway, so every declared code can reach it intact.
    private static bool IsCode(string? code) => code is { Length: > 0 and <= 128 } && char.IsAsciiLetterUpper(code[0]) &&
        code.All(character => char.IsAsciiLetterUpper(character) || char.IsAsciiDigit(character) || character == '_');
}
