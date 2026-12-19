using OoplesFinance.StockIndicators.Builder;
using OoplesFinance.StockIndicators.Indicators;
using TC = Trady.Analysis.Candlestick;

namespace OoplesFinance.StockIndicators.CompetitorBenchmarks;

internal static class PercentileCandleComparison
{
    internal static readonly string[] Names = ["LongDay", "ShortDay", "BullishLongDay", "BearishLongDay", "BullishShortDay", "BearishShortDay", "LongUpperShadow", "LongLowerShadow"];
    internal static bool IgnoresParameters(string name) => name is "BearishLongDay" or "BullishShortDay" or "BearishShortDay";
    internal static readonly ComparisonPair[] Pairs = Names.Select(name => new ComparisonPair("Trady.Candlestick." + name,
        Create(name, 20).GetType().Name, (data, period) => Competitor(name, data, period),
        (data, period) => Ooples(name, data, period), (data, period) => Reference(name, data, period))).ToArray();
    internal static IIndicator Create(string name, int period, decimal? percentile = null) => name switch
    {
        "LongDay" => new LongBodyCandle(period, percentile ?? 0.75m),
        "ShortDay" => new ShortBodyCandle(period, percentile ?? 0.25m),
        "BullishLongDay" => new BullishLongBodyCandle(period, percentile ?? 0.75m),
        "BearishLongDay" => new BearishLongBodyCandle(period, percentile ?? 0.75m),
        "BullishShortDay" => new BullishShortBodyCandle(period, percentile ?? 0.25m),
        "BearishShortDay" => new BearishShortBodyCandle(period, percentile ?? 0.25m),
        "LongUpperShadow" => new UpperShadowAtOrAbovePercentileCandle(period, percentile ?? 0.75m),
        "LongLowerShadow" => new LowerShadowBelowPercentileCandle(period, percentile ?? 0.25m),
        _ => throw new ArgumentException("Unknown percentile candle", nameof(name))
    };
    private static ComparisonSeries Ooples(string name, CompetitorData data, int period)
    {
        var indicator = Create(name, IgnoresParameters(name) ? 20 : period);
        using var run = ComparisonBuilder.Create().ConfigureSource(ComparisonBuilder.Source(data.IndicatorBars))
            .ConfigureIndicators(indicator).BuildAsync().GetAwaiter().GetResult();
        return new(0, run.Held(indicator.Outputs[0]));
    }
    // Trady 3.2.8 recomputes the whole percentile series for every candle: LongDay.ComputeByIndexImpl calls
    // Percentile over all of its inputs and then reads one index. One call over n bars therefore costs
    // O(n^2 * period log period), about 280 s at the 10,000-bar benchmark fixture, and a check makes three
    // calls on each route. A candle's result depends only on its own window, so an input longer than
    // UnpartitionedLimit runs as blocks of the same public call, each with the window's lead-in bars in
    // front, which is also the workload SharedPercentileCandleBenchmarks times. RequireBlocksMatch proves
    // the blocks against one unpartitioned call over a span that crosses many block boundaries.
    internal const int UnpartitionedLimit = 2048;
    private const int BlockLength = 64;
    // Three directional wrappers ignore their arguments and always use Trady's 20-bar default.
    private const int TradyDefaultPeriod = 20;

    internal static ComparisonSeries Competitor(string name, CompetitorData data, int period, decimal? percentile = null)
    {
        if (period < 1) throw new ArgumentOutOfRangeException(nameof(period), period, "A percentile window needs at least one bar.");
        return data.Count <= UnpartitionedLimit ? Unpartitioned(name, data, period, percentile) : Blocked(name, data, period, percentile);
    }

    private static ComparisonSeries Unpartitioned(string name, CompetitorData data, int period, decimal? percentile) =>
        new(0, Native(name, data.Candles, period, percentile, null));

    private static ComparisonSeries Blocked(string name, CompetitorData data, int period, decimal? percentile)
    {
        var leadIn = Math.Max(0, (IgnoresParameters(name) ? TradyDefaultPeriod : period) - 1);
        var values = new double[data.Count];
        for (var start = 0; start < data.Count; start += BlockLength)
        {
            var begin = Math.Max(0, start - leadIn);
            var end = Math.Min(data.Count, start + BlockLength);
            var block = Native(name, data.Candles.GetRange(begin, end - begin), period, percentile, start - begin);
            if (block.Length != end - start)
                throw new InvalidOperationException($"Trady.Candlestick.{name}: block at {start} returned {block.Length} values, expected {end - start}.");
            block.CopyTo(values, start);
        }
        return new(0, values);
    }

    // Trady's candles tick bool or bool?; a missing tick is not a match.
    private static double[] Ticks(IReadOnlyList<Trady.Analysis.AnalyzableTick<bool?>> ticks)
    {
        var values = new double[ticks.Count];
        for (var i = 0; i < values.Length; i++) values[i] = ticks[i].Tick == true ? 1d : 0d;
        return values;
    }

    private static double[] Ticks(IReadOnlyList<Trady.Analysis.AnalyzableTick<bool>> ticks)
    {
        var values = new double[ticks.Count];
        for (var i = 0; i < values.Length; i++) values[i] = ticks[i].Tick ? 1d : 0d;
        return values;
    }

    /// <summary>
    /// The blocked route must reproduce one unpartitioned public call exactly, startup bars included.
    /// </summary>
    internal static void RequireBlocksMatch(string name, CompetitorData data, int period, decimal? percentile = null)
    {
        var whole = Unpartitioned(name, data, period, percentile).Outputs["Value"].Values;
        var blocked = Blocked(name, data, period, percentile).Outputs["Value"].Values;
        if (whole.Length != data.Count || blocked.Length != whole.Length)
            throw new InvalidOperationException($"Trady.Candlestick.{name}: {whole.Length} unpartitioned and {blocked.Length} blocked values for {data.Count} bars (period {period}).");
        for (var i = 0; i < whole.Length; i++)
            if (whole[i].CompareTo(blocked[i]) != 0)
                throw new InvalidOperationException($"Trady.Candlestick.{name}: blocked call differs from one unpartitioned call at bar {i} of {whole.Length} (period {period}, percentile {percentile?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "default"}).");
    }

    /// <summary>The percentile candle a comparison pair stands for.</summary>
    internal static string NameOf(ComparisonPair pair) =>
        Names.Single(name => pair.Id == "Trady.Candlestick." + name);

    private static double[] Native(string name, IReadOnlyList<Trady.Core.Candle> candles, int period, decimal? percentile, int? start)
    {
        var q = percentile ?? (name.Contains("Short", StringComparison.Ordinal) || name == "LongLowerShadow" ? 0.25m : 0.75m);
        return name switch
        {
            "LongDay" => Ticks(new TC.LongDay(candles, period, q).Compute(start, null)),
            "ShortDay" => Ticks(new TC.ShortDay(candles, period, q).Compute(start, null)),
            "BullishLongDay" => Ticks(new TC.BullishLongDay(candles, period, q).Compute(start, null)),
            "BearishLongDay" => Ticks(new TC.BearishLongDay(candles, period, q).Compute(start, null)),
            "BullishShortDay" => Ticks(new TC.BullishShortDay(candles, period, q).Compute(start, null)),
            "BearishShortDay" => Ticks(new TC.BearishShortDay(candles, period, q).Compute(start, null)),
            "LongUpperShadow" => Ticks(new TC.LongUpperShadow(candles, period, q).Compute(start, null)),
            "LongLowerShadow" => Ticks(new TC.LongLowerShadow(candles, period, q).Compute(start, null)),
            _ => throw new ArgumentException("Unknown percentile candle", nameof(name))
        };
    }
    private static ComparisonSeries Reference(string name, CompetitorData data, int requestedPeriod)
    {
        var period = IgnoresParameters(name) ? 20 : requestedPeriod;
        var above = !name.Contains("Short", StringComparison.Ordinal) && name != "LongLowerShadow";
        var q = above ? 0.75m : 0.25m;
        var lengths = Enumerable.Range(0, data.Count).Select(i => name switch
        {
            "LongUpperShadow" => (decimal)data.Highs[i] - Math.Max((decimal)data.Opens[i], (decimal)data.Closes[i]),
            "LongLowerShadow" => Math.Min((decimal)data.Opens[i], (decimal)data.Closes[i]) - (decimal)data.Lows[i],
            _ => Math.Abs((decimal)data.Closes[i] - (decimal)data.Opens[i])
        }).ToArray();
        var values = new double[data.Count];
        for (var i = period - 1; i < data.Count; i++)
        {
            var window = lengths.Skip(i - period + 1).Take(period).Order().ToArray();
            var position = q * (period - 1); var lower = (int)position;
            var threshold = window[lower];
            if (lower + 1 < period) threshold += (window[lower + 1] - threshold) * (position - lower);
            var color = name.StartsWith("Bullish", StringComparison.Ordinal) ? data.Closes[i] > data.Opens[i]
                : !name.StartsWith("Bearish", StringComparison.Ordinal) || data.Closes[i] < data.Opens[i];
            values[i] = color && (lengths[i] >= threshold) == above ? 1 : 0;
        }
        return new(0, values);
    }
    internal static CompetitorData Fixture()
    {
        double[] lengths = [1, 2, 3, 4, 4, 0, 8, 1, 2, 6, 1, 3];
        var closes = Enumerable.Range(0, 80).Select(i => 20 + (i%2 == 0 ? 1 : -1) * lengths[i%lengths.Length]).ToArray();
        var opens = Enumerable.Repeat(20d, closes.Length).ToArray();
        var highs = Enumerable.Range(0, closes.Length).Select(i => Math.Max(opens[i], closes[i]) + lengths[(i+3)%lengths.Length]).ToArray();
        var lows = Enumerable.Range(0, closes.Length).Select(i => Math.Min(opens[i], closes[i]) - lengths[(i+5)%lengths.Length]).ToArray();
        return CompetitorData.FromOhlc(opens, highs, lows, closes);
    }
}
