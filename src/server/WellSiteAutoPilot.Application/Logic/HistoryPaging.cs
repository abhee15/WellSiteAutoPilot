using WellSiteAutoPilot.Integration.Contracts.Providers;

namespace WellSiteAutoPilot.Application.Logic;

/// <summary>
/// Reads one history window as consecutive pages, following the provider's own resume instant, so a window can hold more
/// samples than one reply may carry. The page count is capped and a window the cap cannot cover is reported as truncated.
/// </summary>
public static class HistoryPaging
{
    public const int MaximumPages = 10;
    public const int MaximumSamples = MaximumPages * HistoricalReadLimits.MaximumSamples;

    public static async Task<HistoricalReadResult> ReadAsync(HistoricalReadRequest request,
        Func<HistoricalReadRequest, Task<HistoricalReadResult>> readPage)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(readPage);
        var samples = new List<EngineeringValue>();
        var diagnostics = new List<string>();
        var cursor = request.StartUtc;
        HistoricalReadResult? first = null;
        var truncated = true;
        for (var pages = 0; pages < MaximumPages; pages++)
        {
            var page = await readPage(request with { StartUtc = cursor });
            first ??= page;
            samples.AddRange(page.Samples);
            diagnostics.AddRange(page.Diagnostics.Except(diagnostics));
            truncated = page.Truncated;
            if (!truncated) break;
            if (page.NextStartUtc is not { } next || next <= cursor || next >= request.EndUtc) break;
            cursor = next;
        }
        return first! with { StartUtc = request.StartUtc, Samples = samples, Truncated = truncated, Diagnostics = diagnostics, NextStartUtc = null };
    }
}
