using OoplesFinance.StockIndicators.Builder;
using OoplesFinance.StockIndicators.Indicators;

namespace OoplesFinance.StockIndicators.CompetitorBenchmarks;

/// <summary>
/// One typed builder run, built synchronously, as every Ooples arm in these benchmarks needs it.
/// </summary>
internal static class TypedRun
{
    /// <summary>Runs <paramref name="indicators"/> over bars read from <paramref name="data"/>'s columns.</summary>
    internal static IIndicatorRun Over(Models.StockData data, params IIndicator[] indicators)
    {
        var bars = new Bar[data.Count];
        var dates = data.DateSpan;
        var open = data.OpenSpan;
        var high = data.HighSpan;
        var low = data.LowSpan;
        var close = data.CloseSpan;
        var volume = data.VolumeSpan;
        for (var i = 0; i < bars.Length; i++)
            bars[i] = new Bar(dates[i], open[i], high[i], low[i], close[i], volume[i]);
        return Over(Bars.From(bars), indicators);
    }

    /// <summary>Runs <paramref name="indicators"/> over <paramref name="source"/>.</summary>
    internal static IIndicatorRun Over(IBarSource source, params IIndicator[] indicators) =>
        new StockIndicatorBuilder().ConfigureSource(source).ConfigureIndicators(indicators)
            .BuildAsync().GetAwaiter().GetResult();
}
