using System.Diagnostics;
using OoplesFinance.StockIndicators.Core;
using OoplesFinance.StockIndicators.Enums;
using OoplesFinance.StockIndicators.Helpers;
using OoplesFinance.StockIndicators.Models;

namespace OoplesFinance.StockIndicators.Tests.Unit.HelpersTests;

// A derived (non-price) series fails certification, so the true range adjusted EMA falls back to its exact path. That
// path used to carry an unbounded rational line whose denominator grew every bar: CCTStochRSI with this average on
// 1000 bars ran for over nine minutes at full CPU. The state is now rounded to double once per step.
// The wall-time bounds measure the exact path, not contention, so these run alone (see PerformanceCollection).
[Collection(OoplesFinance.StockIndicators.Tests.PerformanceTests.PerformanceCollection.Name)]
public sealed class TrueRangeAdjustedDerivedInputTests
{
    private const int Bars = 1000;

    private static StockData Synthetic()
    {
        var close = Enumerable.Range(0, Bars).Select(i => 100 + (7 * Math.Sin(i * .173)) + (3 * Math.Cos(i * .041)) + (.02 * i)).ToArray();
        var high = close.Select((c, i) => c + 0.5 + (0.25 * Math.Abs(Math.Sin(i * .7)))).ToArray();
        var low = close.Select((c, i) => c - 0.5 - (0.25 * Math.Abs(Math.Cos(i * .9)))).ToArray();
        var start = new DateTime(2021, 1, 4, 0, 0, 0, DateTimeKind.Utc);
        return new StockData(close, high, low, close, close.Select(_ => 1000d), close.Select((_, i) => start.AddDays(i)));
    }

    // The published definition, step by step in double: the true range against the previous input, its mean over the
    // first length bars and then (avg * (length - 1) + 2 * range) / (length + 1), a gain of min(range / avg * mult, 2)
    // scaled by 2 / (length + 1), and line += gain * (input - line) from line = first input.
    private static double[] Reference(IReadOnlyList<double> input, IReadOnlyList<double> high, IReadOnlyList<double> low, int length, double mult)
    {
        var line = new double[input.Count];
        double sum = 0, average = 0, previous = 0, current = 0;
        for (var i = 0; i < input.Count; i++)
        {
            var price = input[i]; var prior = i == 0 ? price : previous;
            var range = Math.Max(high[i] - low[i], Math.Max(Math.Abs(high[i] - prior), Math.Abs(low[i] - prior)));
            if (i < length) { sum += range; average = sum / (i + 1); }
            else average = ((average * (length - 1)) + (range * 2)) / (length + 1);
            var ratio = average == 0 ? 1 : range / average;
            var gain = Math.Min(ratio * mult, 2) * 2 / (length + 1);
            current = i == 0 ? price : current + (gain * (price - current));
            line[i] = current; previous = price;
        }
        return line;
    }

    private static void ShouldMatch(double[] actual, double[] expected, string because)
    {
        // The window keeps each step exact and rounds once per step; the reference rounds every operation, so the two
        // agree to a few units in the last place, never more.
        actual.Length.Should().Be(expected.Length);
        for (var i = 0; i < actual.Length; i++)
            actual[i].Should().BeApproximately(expected[i], 1e-11 * Math.Max(1, Math.Abs(expected[i])), "{0} at bar {1}", because, i);
    }

    private static (double[] Line, int Fallbacks) Run(IReadOnlyList<double> input, IReadOnlyList<double> high, IReadOnlyList<double> low, int length, double mult)
    {
        var window = new TrueRangeAdjustedWindow(length, mult);
        var line = new double[input.Count];
        for (var i = 0; i < input.Count; i++) line[i] = window.Next(input[i], high[i], low[i], true).Line;
        return (line, window.FallbackCount);
    }

    [Fact]
    public void CctStochRsiOverTheTrueRangeAdjustedAverageFinishesQuickly()
    {
        var watch = Stopwatch.StartNew();
        var result = Synthetic().CalculateCCTStochRSI(MovingAvgType.TrueRangeAdjustedExponentialMovingAverage);
        watch.Stop();

        watch.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(30), "the exact path costs O(1) per bar; it ran 9+ minutes");
        result.CustomValuesList.Should().HaveCount(Bars).And.OnlyContain(v => !double.IsNaN(v) && !double.IsInfinity(v));
    }

    // A derived series with no candle of its own, so its high and low are the series itself: a stochastic-style output
    // that jumps between 0 and 100 every 40 bars. From bar 41 the certified bound cannot decide a slope sign, so every
    // later bar runs on the exact path (checked below rather than assumed).
    private static double[] Square() => Enumerable.Range(0, Bars).Select(i => (i / 40) % 2 == 0 ? 0d : 100d).ToArray();

    [Fact]
    public void ADerivedSeriesThatFailsCertificationStaysFastAndMatchesTheDefinition()
    {
        var input = Square();

        var watch = Stopwatch.StartNew();
        var window = new TrueRangeAdjustedWindow(14, 1.5);
        var line = new double[Bars]; var firstFallback = -1;
        for (var i = 0; i < Bars; i++)
        {
            line[i] = window.Next(input[i], input[i], input[i], true).Line;
            if (firstFallback < 0 && window.FallbackCount > 0) firstFallback = i;
        }
        watch.Stop();

        window.FallbackCount.Should().Be(1, "this series is beyond what the certified bound can decide");
        firstFallback.Should().Be(41, "so the exact path carries the remaining 958 bars");
        watch.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(10), "the exact path costs O(1) per bar");
        ShouldMatch(line, Reference(input, input, input, 14, 1.5), "TREMA of a square wave on the exact path");
    }

    [Fact]
    public void TenThousandBarsOnTheExactPathStayLinear()
    {
        // 10k bars of the square wave fall back at bar 81 and run the rest exactly. With state kept to
        // Number.StateBits this took about 10 s at a 4096-bit cap and takes about 1 s at the 2176-bit cap; the bound fails the former.
        const int count = 10_000;
        var input = Enumerable.Range(0, count).Select(i => (i / 40) % 2 == 0 ? 0d : 100d + (i % 7)).ToArray();
        var window = new TrueRangeAdjustedWindow(14, 1.5);
        var watch = Stopwatch.StartNew();
        for (var i = 0; i < count; i++) window.Next(input[i], input[i], input[i], true);
        watch.Stop();

        window.FallbackCount.Should().Be(1, "the exact path carries the run");
        watch.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(5), "the exact path costs a small constant per bar");
    }

    [Fact]
    public void TheReviewedAutoFilterCellFinishesAtTenThousandBars()
    {
        // The cell reported at 10+ minutes over 10.5k bars: AutoFilter with a 100-bar true range adjusted average.
        var close = Enumerable.Range(0, 10_500).Select(i => 100 + (7 * Math.Sin(i * .173)) + (3 * Math.Cos(i * .041)) + (.02 * i)).ToArray();
        var start = new DateTime(2000, 1, 4, 0, 0, 0, DateTimeKind.Utc);
        var data = new StockData(close, close.Select((c, i) => c + 0.5 + (0.25 * Math.Abs(Math.Sin(i * .7)))),
            close.Select((c, i) => c - 0.5 - (0.25 * Math.Abs(Math.Cos(i * .9)))), close, close.Select(_ => 1000d),
            close.Select((_, i) => start.AddDays(i)));
        var watch = Stopwatch.StartNew();
        var result = data.CalculateAutoFilter(MovingAvgType.TrueRangeAdjustedExponentialMovingAverage, 100);
        watch.Stop();

        watch.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(30));
        result.CustomValuesList.Should().HaveCount(10_500).And.OnlyContain(v => !double.IsNaN(v) && !double.IsInfinity(v));
    }

    public static TheoryData<string, int, double> Hosts() => new()
    {
        { "RSI", 14, 1.5 }, { "Stochastic", 9, 1.5 }, { "CCI", 21, 1 }, { "WilliamsR", 14, 2 }, { "MACD", 5, 1.5 }, { "MFI", 30, .5 },
    };

    private static double[] Derived(string host) => host switch
    {
        "RSI" => Synthetic().CalculateRelativeStrengthIndex().CustomValuesList.ToArray(),
        "Stochastic" => Synthetic().CalculateStochasticOscillator().CustomValuesList.ToArray(),
        "CCI" => Synthetic().CalculateCommodityChannelIndex().CustomValuesList.ToArray(),
        "WilliamsR" => Synthetic().CalculateWilliamsR().CustomValuesList.ToArray(),
        "MACD" => Synthetic().CalculateMovingAverageConvergenceDivergence().CustomValuesList.ToArray(),
        "MFI" => Synthetic().CalculateMoneyFlowIndex().CustomValuesList.ToArray(),
        _ => throw new ArgumentOutOfRangeException(nameof(host), host, "unknown host"),
    };

    [Theory]
    [MemberData(nameof(Hosts))]
    public void EveryDerivedHostSeriesRunsInBoundedTimeAndMatchesTheDefinition(string host, int length, double mult)
    {
        var bars = Synthetic();
        var input = Derived(host);
        input.Should().HaveCount(Bars);

        var watch = Stopwatch.StartNew();
        var (line, _) = Run(input, bars.HighPrices, bars.LowPrices, length, mult);
        var spans = new double[Bars];
        MovingAverageCore.TrueRangeAdjustedExponentialMovingAverage(input, bars.HighPrices.ToArray(), bars.LowPrices.ToArray(), spans, length, mult);
        watch.Stop();

        watch.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(10), "{0} through TREMA costs O(1) per bar", host);
        var expected = Reference(input, bars.HighPrices, bars.LowPrices, length, mult);
        ShouldMatch(line, expected, host + " window");
        ShouldMatch(spans, expected, host + " span path");
    }
}
