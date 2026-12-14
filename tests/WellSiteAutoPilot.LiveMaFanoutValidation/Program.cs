// Standalone live-validation harness for the multi-asset Logic Module batch fan-out feature
// (todo: ma-forsite-validation). Reads real current values from the 2 known ForeSite AEBEAM wells
// and 2 CygNet wells directly through the same adapter classes the Integration Gateway uses,
// bypassing HTTP/NATS/Gateway/Worker/security entirely. A pass here demonstrates that each asset
// in a multi-asset batch Configured Logic can be read independently against a real provider.
using System.Net;
using WellSiteAutoPilot.Integration.Contracts.Providers;
using WellSiteAutoPilot.Integration.CygNet;
using WellSiteAutoPilot.Integration.ForeSite;

var failures = new List<string>();

Console.WriteLine("=== ForeSite live read: 2 known AEBEAM wells ===");
await RunForeSiteAsync();

Console.WriteLine();
Console.WriteLine("=== CygNet live read: 2 wells (SAM_0001 / SAM_0002) ===");
await RunCygNetAsync();

Console.WriteLine();
if (failures.Count > 0)
{
    Console.WriteLine($"FAILED: {failures.Count} read(s) did not succeed:");
    foreach (var failure in failures) Console.WriteLine("  - " + failure);
    return 1;
}

Console.WriteLine("All live reads attempted; see above for per-quantity results.");
return 0;

async Task RunForeSiteAsync()
{
    var baseUrl = "http://usdcfseappts004:80/";
    using var handler = new HttpClientHandler { UseDefaultCredentials = true, UseCookies = false };
    using var client = new HttpClient(handler) { BaseAddress = ForeSiteAdapter.BaseAddress(baseUrl), Timeout = TimeSpan.FromSeconds(30) };
    var session = new ForeSiteSession(client);
    var provider = new ForeSiteCurrentDataProvider(session);

    var wells = new (string ExternalId, string Name)[]
    {
        ("12646", "AEPOC_ROTAFLEX_PU_WFT-00001"),
        ("12647", "AEPOC_ROTAFLEX_PU_WFT-00002")
    };
    // RRL-applicable surveillance quantities (see ForeSiteSurveillanceCatalogue).
    var quantities = new[] { "CasingPressure", "TubingPressure", "CurrentSPM", "PumpFillage" };

    foreach (var well in wells)
    {
        Console.WriteLine($"-- {well.Name} (ForeSite well {well.ExternalId}) --");
        foreach (var quantity in quantities)
        {
            try
            {
                var value = await provider.GetCurrentAsync(well.ExternalId, quantity);
                Console.WriteLine($"   {quantity,-16} = {value.Value?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? value.Text ?? "(none)"} {value.Unit} " +
                    $"[{value.Quality}] at {value.TimestampUtc:O}");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"   {quantity,-16} FAILED: {ex.GetType().Name}: {ex.Message}");
                failures.Add($"ForeSite {well.Name}/{quantity}: {ex.Message}");
            }
        }
    }
}

async Task RunCygNetAsync()
{
    var options = new CygNetProviderOptions(27212, CygNetProviderOptions.DefaultQuantities);
    var provider = new CygNetCurrentDataProvider(options);

    var wells = new[] { "CYG_DEMO.UIS::SAM_0001", "CYG_DEMO.UIS::SAM_0002" };
    var quantities = new[] { "PumpFillage", "CasingPressure", "TubingPressure", "RodLoad" };

    foreach (var facilityTag in wells)
    {
        Console.WriteLine($"-- {facilityTag} --");
        foreach (var quantity in quantities)
        {
            try
            {
                var value = await provider.GetCurrentAsync(facilityTag, quantity);
                Console.WriteLine($"   {quantity,-16} = {value.Value?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? value.Text ?? "(none)"} {value.Unit} " +
                    $"[{value.Quality}] at {value.TimestampUtc:O}");
            }
            catch (Exception ex)
            {
                // CygNet demo wells may not have every rod-lift UDC mapped; a per-quantity miss here
                // does not invalidate live connectivity as long as at least one quantity reads back.
                Console.WriteLine($"   {quantity,-16} FAILED: {ex.GetType().Name}: {ex.Message}");
                failures.Add($"CygNet {facilityTag}/{quantity}: {ex.Message}");
            }
        }
    }
}
