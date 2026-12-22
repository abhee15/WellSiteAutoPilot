using System.Globalization;
using System.Text.Json;
using WellSiteAutoPilot.Integration.Contracts.Providers;

namespace WellSiteAutoPilot.ExecutionContractV2Tests;

/// <summary>
/// Runs the shared setpoint declarations in tests/fixtures/setpoint-quantities.json through SetpointQuantity. The web app runs
/// the same file through its own setpointQuantity and parseSetpointQuantity (contract-manifest.test.tsx), so a setpoint the
/// form accepts is one the server accepts, and a change to either side fails CI until the other follows.
/// </summary>
internal static class SetpointQuantityFixtureChecks
{
    public static void Run()
    {
        using var fixture = JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "setpoint-quantities.json")));
        var fromParts = fixture.RootElement.GetProperty("fromParts").EnumerateArray().ToArray();
        var unparseable = fixture.RootElement.GetProperty("unparseable").EnumerateArray().Select(item => item.GetString()!).ToArray();
        Expect(fromParts.Any(item => item.GetProperty("quantity").ValueKind == JsonValueKind.Null) &&
            fromParts.Any(item => item.GetProperty("quantity").ValueKind == JsonValueKind.String) && unparseable.Length > 0,
            "setpoint-quantities.json needs accepted and refused cases.");

        foreach (var item in fromParts)
        {
            var group = item.GetProperty("group").GetString();
            var element = item.GetProperty("elementId").GetString();
            int? ordinal = item.GetProperty("ordinal").ValueKind == JsonValueKind.Null ? null : item.GetProperty("ordinal").GetInt32();
            var expected = item.GetProperty("quantity").GetString();
            var built = SetpointQuantity.TryFrom(group, ordinal, element, out var quantity);
            Expect(built == (expected is not null) && quantity?.ToString() == expected,
                $"Setpoint parts '{group}', {ordinal?.ToString(CultureInfo.InvariantCulture) ?? "no ordinal"}, '{element}' should give {expected ?? "nothing"}, not {quantity?.ToString() ?? "nothing"}.");
            if (expected is null) continue;
            // Every accepted declaration reads back into the same parts, which is how an editor shows an existing input.
            Expect(SetpointQuantity.TryParse(expected, out var parsed) && parsed == quantity, $"'{expected}' should read back into its parts.");
        }

        foreach (var text in unparseable)
            Expect(!SetpointQuantity.IsValid(text), $"'{text}' should not read as a setpoint.");

        Console.WriteLine("Setpoint quantity fixture checks passed.");
    }

    private static void Expect(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
