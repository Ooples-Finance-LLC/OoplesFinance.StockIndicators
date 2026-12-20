using OoplesFinance.StockIndicators.Builder;
using OoplesFinance.StockIndicators.Helpers;
using OoplesFinance.StockIndicators.Indicators;
using OoplesFinance.StockIndicators.Indicators.Fast;

namespace OoplesFinance.StockIndicators.Tests.Unit.ModelsTests;

/// <summary>
/// Holds the fast arithmetic of every snapshot calculation to the exact one: the same values to within
/// floating-point rounding, absent on the same bars, and the same failure where the exact one fails.
/// </summary>
public sealed class FastSnapshotParityTests
{
    private const double Tolerance = 1e-9;

    /// <summary>Each case returns its published columns; a null entry is an absent value.</summary>
    public static IEnumerable<(string Name, Func<IReadOnlyList<Bar>, IndicatorNumerics, double?[][]> Run)> Cases() =>
    [
        ("Parabolic.Classic()", (bars, numerics) => [[.. ParabolicStopSnapshots.Classic(bars, numerics: numerics)]]),
        ("Parabolic.Classic(0.05, 0.5)", (bars, numerics) => [[.. ParabolicStopSnapshots.Classic(bars, .05, .5, numerics)]]),
        ("Parabolic.Classic(0, 0)", (bars, numerics) => [[.. ParabolicStopSnapshots.Classic(bars, 0, 0, numerics)]]),
        ("Parabolic.Extended()", (bars, numerics) => [[.. ParabolicStopSnapshots.Extended(bars, numerics: numerics)]]),
        ("Parabolic.Extended(start 90, offset 0.01)", (bars, numerics) =>
            [[.. ParabolicStopSnapshots.Extended(bars, 90, .01, .03, .02, .3, .01, .04, .15, numerics)]]),
        ("Parabolic.Extended(start -120)", (bars, numerics) =>
            [[.. ParabolicStopSnapshots.Extended(bars, -120, 0, .02, .02, .2, .02, .02, .2, numerics)]]),
        ("Parabolic.Confirmed()", (bars, numerics) => Confirmed(ParabolicStopSnapshots.Confirmed(bars, numerics: numerics))),
        ("Parabolic.Confirmed(0.03, 0.4, 0.1)", (bars, numerics) =>
            Confirmed(ParabolicStopSnapshots.Confirmed(bars, .03, .4, .1, numerics))),
        ("Parabolic.FourBar()", (bars, numerics) => [[.. ParabolicStopSnapshots.FourBar(bars, numerics: numerics)]]),
        ("Parabolic.FourBar(0.05, 0.3)", (bars, numerics) => [[.. ParabolicStopSnapshots.FourBar(bars, .05, .3, numerics)]]),
        ("VolatilityStop()", (bars, numerics) => Stops(VolatilityStopSnapshot.Calculate(bars, numerics: numerics))),
        ("VolatilityStop(2, 0.5)", (bars, numerics) => Stops(VolatilityStopSnapshot.Calculate(bars, 2, .5, numerics))),
        ("VolatilityStop(20, 1.5)", (bars, numerics) => Stops(VolatilityStopSnapshot.Calculate(bars, 20, 1.5, numerics))),
        ("VolatilityStop(300, 3)", (bars, numerics) => Stops(VolatilityStopSnapshot.Calculate(bars, 300, 3, numerics))),
        ("ZigZag()", (bars, numerics) => Swings(ZigZagSnapshot.Calculate(bars, numerics: numerics))),
        ("ZigZag(1)", (bars, numerics) => Swings(ZigZagSnapshot.Calculate(bars, 1, false, numerics))),
        ("ZigZag(0.25)", (bars, numerics) => Swings(ZigZagSnapshot.Calculate(bars, .25, false, numerics))),
        ("ZigZag(1, high/low)", (bars, numerics) => Swings(ZigZagSnapshot.Calculate(bars, 1, true, numerics))),
        ("ZigZag(3, high/low)", (bars, numerics) => Swings(ZigZagSnapshot.Calculate(bars, 3, true, numerics))),
        ("ZigZag(50, high/low)", (bars, numerics) => Swings(ZigZagSnapshot.Calculate(bars, 50, true, numerics))),
        .. BrickCases.Select(brick => (brick.Name,
            (Func<IReadOnlyList<Bar>, IndicatorNumerics, double?[][]>)((bars, numerics) => Bricks(brick.Chart(bars, numerics))))),
        ("Fwma()", (bars, numerics) => Plain(FibonacciWeightedSnapshot.Calculate(bars, numerics: numerics))),
        ("Fwma(1)", (bars, numerics) => Plain(FibonacciWeightedSnapshot.Calculate(bars, 1, numerics))),
        ("Fwma(2)", (bars, numerics) => Plain(FibonacciWeightedSnapshot.Calculate(bars, 2, numerics))),
        ("Fwma(90)", (bars, numerics) => Plain(FibonacciWeightedSnapshot.Calculate(bars, 90, numerics))),
        ("Fwma(300)", (bars, numerics) => Plain(FibonacciWeightedSnapshot.Calculate(bars, 300, numerics))),
        ("Sinc()", (bars, numerics) => Plain(WindowedSincSnapshot.Calculate(bars, numerics: numerics))),
        ("Sinc(1, 1, Rectangular)", (bars, numerics) =>
            Plain(WindowedSincSnapshot.Calculate(bars, 1, 1, SincWindow.Rectangular, numerics))),
        ("Sinc(5, 3, Hamming)", (bars, numerics) => Plain(WindowedSincSnapshot.Calculate(bars, 5, 3, SincWindow.Hamming, numerics))),
        ("Sinc(20, 64, Blackman)", (bars, numerics) =>
            Plain(WindowedSincSnapshot.Calculate(bars, 20, 64, SincWindow.Blackman, numerics))),
        ("Sinc(8, 301, BlackmanHarris)", (bars, numerics) =>
            Plain(WindowedSincSnapshot.Calculate(bars, 8, 301, SincWindow.BlackmanHarris, numerics))),
        ("Sinc(3, 40, Hann)", (bars, numerics) => Plain(WindowedSincSnapshot.Calculate(bars, 3, 40, SincWindow.Hann, numerics))),
    ];

    /// <summary>The brick size and price convention of each Renko case, or no size when the chart is empty.</summary>
    private static readonly Dictionary<string, (Func<IReadOnlyList<Bar>, double?> Size, bool HighLow)> RenkoCharts = new()
    {
        ["Renko()"] = (_ => 1, false),
        ["Renko(0.5)"] = (_ => .5, false),
        ["Renko(0.01)"] = (_ => .01, false),
        ["Renko(0.37)"] = (_ => .37, false),
        ["Renko(2.5, high/low)"] = (_ => 2.5, true),
        ["Renko(0.25, high/low)"] = (_ => .25, true),
        ["RenkoAtr()"] = (bars => RenkoSnapshot.ExactAtrBrickSize(bars, 14), false),
        ["RenkoAtr(2)"] = (bars => RenkoSnapshot.ExactAtrBrickSize(bars, 2), false),
        ["RenkoAtr(50, high/low)"] = (bars => RenkoSnapshot.ExactAtrBrickSize(bars, 50), true),
    };

    /// <summary>How many bricks are compared at each end of a chart too long to materialize.</summary>
    private const int ChartEnd = 1024;

    public static TheoryData<string> CaseNames()
    {
        var names = new TheoryData<string>();
        foreach (var (name, _) in Cases()) names.Add(name);
        return names;
    }

    /// <summary>A Renko chart: how to draw it, and the brick size the fast route draws it with.</summary>
    private sealed record BrickCase(string Name, Func<IReadOnlyList<Bar>, IndicatorNumerics, IEnumerable<RenkoBrick>> Chart,
        Func<IReadOnlyList<Bar>, double?> FastSize, bool HighLow);

    private static readonly BrickCase[] BrickCases =
    [
        Fixed("Renko()", 1, false), Fixed("Renko(0.5)", .5, false), Fixed("Renko(0.01)", .01, false),
        Fixed("Renko(0.37)", .37, false), Fixed("Renko(2.5, high/low)", 2.5, true), Fixed("Renko(0.25, high/low)", .25, true),
        Atr("RenkoAtr()", 14, false), Atr("RenkoAtr(2)", 2, false), Atr("RenkoAtr(50, high/low)", 50, true),
    ];

    private static BrickCase Fixed(string name, double size, bool highLow) =>
        new(name, (bars, numerics) => RenkoSnapshot.Calculate(bars, size, highLow, numerics), _ => size, highLow);

    private static BrickCase Atr(string name, int period, bool highLow) =>
        new(name, (bars, numerics) => RenkoSnapshot.CalculateAtr(bars, period, highLow, numerics),
            bars => Indicators.Fast.FastSnapshots.RenkoAtrSize(bars, period), highLow);

    // Bricks the exact chart is checked to keep drawing past the bar the fast chart could not hold.
    private const int BricksPastTheLimit = 1000;

    [Theory]
    [MemberData(nameof(CaseNames))]
    public void FastAgreesWithExact(string name)
    {
        var run = Cases().Single(c => c.Name == name).Run;
        var brick = BrickCases.SingleOrDefault(c => c.Name == name);
        var compared = 0;
        foreach (var (fixture, bars) in FastNumericsParityTests.Fixtures())
        {
            var where = $"{name} / {fixture}";
            // The exact chart is lazy and unbounded by design; the fast one is a list. Where a bar asks for more bricks
            // than a list can hold, materializing the exact chart would never end, so it is compared bar by bar up
            // to that bar and checked to go on past it.
            if (brick is not null && FastBrickLimit(brick, bars) is int limit)
            {
                compared += CompareBeforeTheLimit(brick, bars, limit, where);
                continue;
            }
            double? brickSize = null;
            var highLow = false;
            if (RenkoCharts.TryGetValue(name, out var chart))
            {
                brickSize = chart.Size(bars);
                highLow = chart.HighLow;
            }
            // A chart longer than one list can hold has no materialized form to compare. The fast route
            // must refuse exactly those, and the exact route's lazily reachable ends are checked instead.
            if (brickSize is double size && RenkoSnapshot.ExactBrickCount(bars, size, highLow).Big() is var bricks
                && bricks > RenkoSnapshot.MaxBricks)
            {
                Assert.Throws<OverflowException>(() => run(bars, IndicatorNumerics.Fast));
                compared += CompareChartEnds(where, bars, size, highLow, bricks);
                continue;
            }
            double?[][] exact;
            try
            {
                exact = run(bars, IndicatorNumerics.Exact);
            }
            catch (Exception failure) when (failure is OverflowException or ArgumentException)
            {
                var fastFailure = Assert.ThrowsAny<Exception>(() => run(bars, IndicatorNumerics.Fast));
                Assert.True(failure.GetType() == fastFailure.GetType(),
                    $"{where}: exact failed with {failure.GetType().Name}, fast with {fastFailure.GetType().Name}");
                continue;
            }
            var fast = run(bars, IndicatorNumerics.Fast);
            compared += Compare(exact, fast, bars, where);
            if (brickSize is double fitting) CheckLatticeSkips(where, bars, fitting, highLow);
        }
        // A case that publishes nothing on any fixture would pass without comparing anything.
        Assert.True(compared > 0, $"{name}: no value was compared");
    }

    // The skips that reach a long chart's tail must land on the brick a full enumeration reaches.
    private static void CheckLatticeSkips(string where, IReadOnlyList<Bar> bars, double size, bool highLow)
    {
        var all = RenkoSnapshot.Calculate(bars, size, highLow).ToArray();
        Assert.True(RenkoSnapshot.ExactBrickCount(bars, size, highLow).Big() == all.Length, $"{where}: lazy count");
        foreach (var skip in new[] { 0, 1, all.Length / 3, all.Length / 2, all.Length - ChartEnd, all.Length - 1, all.Length }
            .Where(skip => skip >= 0 && skip <= all.Length).Distinct())
            Assert.True(all.Skip(skip).SequenceEqual(RenkoSnapshot.ExactFrom(bars, size, highLow, skip)), $"{where}: from brick {skip}");
    }

    // The first and last bricks of a chart too long to hold, reached lazily without walking its middle.
    private static int CompareChartEnds(string where, IReadOnlyList<Bar> bars, double size, bool highLow, BigInteger bricks)
    {
        var head = RenkoSnapshot.Calculate(bars, size, highLow).Take(ChartEnd).ToArray();
        Assert.Equal(ChartEnd, head.Length);
        Assert.True(head.SequenceEqual(RenkoSnapshot.ExactFrom(bars, size, highLow, 0).Take(ChartEnd)), $"{where}: head");
        var tail = RenkoSnapshot.ExactFrom(bars, size, highLow, (ExactInteger)(bricks - ChartEnd)).ToArray();
        // Exactly ChartEnd bricks remain, so the lazy count is the number of bricks the chart has.
        Assert.Equal(ChartEnd, tail.Length);
        Assert.Empty(RenkoSnapshot.ExactFrom(bars, size, highLow, (ExactInteger)bricks));
        Assert.Equal(tail[1], RenkoSnapshot.ExactFrom(bars, size, highLow, (ExactInteger)(bricks - ChartEnd + 1)).First());
        foreach (var brick in head.Concat(tail))
            Assert.Contains(bars, bar => bar.Time == brick.Date);
        return head.Length + tail.Length;
    }

    [Fact]
    public void TheFastRouteBuildsEveryBrickUpToItsLimitAndRefusesOneMore()
    {
        Bar[] bars = [Candle(0, 0, 0), Candle(1, 10, 20)];
        var exact = RenkoSnapshot.Calculate(bars, 1).ToArray();
        Assert.Equal(10, exact.Length);
        Assert.True(RenkoSnapshot.ExactBrickCount(bars, 1, false).Big() == 10);
        Assert.Equal(exact, FastSnapshots.Renko(bars, 1, false, 10));
        Assert.Throws<OverflowException>(() => FastSnapshots.Renko(bars, 1, false, 9));
    }

    [Fact]
    public void TheFastRouteRefusesABudgetPastTheLargestListTheRuntimeAllocates()
    {
        Bar[] bars = [Candle(0, 0, 0), Candle(1, 10, 20)];
        Assert.Equal(10, FastSnapshots.Renko(bars, 1, false, RenkoSnapshot.MaxBricks).Count);
        Assert.Throws<ArgumentOutOfRangeException>(() => FastSnapshots.Renko(bars, 1, false, RenkoSnapshot.MaxBricks + 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => FastSnapshots.Renko(bars, 1, false, int.MaxValue));
    }

    /// <summary>
    /// The fast route checks every bar's volume share while counting, so a chart of 200 million bricks whose
    /// first brick has no representable share fails before its list is allocated.
    /// </summary>
    [Fact]
    public void AnUnrepresentableVolumeShareFailsBeforeTheBrickListIsAllocated()
    {
        Bar[] bars = [Candle(0, 0, 0), Candle(1, 0, double.MaxValue), Candle(2, 1, double.MaxValue), Candle(3, 200_000_000, 0)];
        var error = Assert.Throws<OverflowException>(() => FastSnapshots.Renko(bars, 1, false));
        Assert.Equal("Renko volume is not representable.", error.Message);
    }

    /// <summary>
    /// The exact route skipping a bar's every brick still checks that bar's volume share, as the chart it skips
    /// would have failed on it: the brick after it is never served.
    /// </summary>
    [Fact]
    public void SkippingABarWithAnUnrepresentableVolumeShareStillFails()
    {
        Bar[] bars = [Candle(0, 0, 0), Candle(1, 0, double.MaxValue), Candle(2, 1, double.MaxValue), Candle(3, 2, 1)];
        Assert.Throws<OverflowException>(() => RenkoSnapshot.Calculate(bars, 1).Skip(1).First());
        Assert.Throws<OverflowException>(() => RenkoSnapshot.ExactFrom(bars, 1, false, 1).First());
    }

    /// <summary>
    /// A chart whose brick prices cannot be represented fails while counting, before its 200 million brick list
    /// is allocated: the decimal scale of a brick size of one epsilon is infinite.
    /// </summary>
    [Fact]
    public void AnUnrepresentableBrickPriceFailsBeforeTheBrickListIsAllocated()
    {
        Bar[] bars = [Candle(0, 0, 0), Candle(1, 200_000_000 * double.Epsilon, 0)];
        var error = Assert.Throws<OverflowException>(() => FastSnapshots.Renko(bars, double.Epsilon, false));
        Assert.Equal("Renko price is not representable.", error.Message);
    }

    /// <summary>
    /// The exact route skipping bricks checks the prices they span, as the chart it skips would have failed on
    /// them: an inverted bar closing a brick at twice the largest double is never jumped over.
    /// </summary>
    [Fact]
    public void SkippingBricksWithAnUnrepresentablePriceStillFails()
    {
        var max = double.MaxValue;
        Bar[] bars =
        [
            new(new DateTime(2020, 1, 1), 0, 0, 0, 0, 1), new(new DateTime(2020, 1, 2), max, max, max, max, 1),
            new(new DateTime(2020, 1, 3), 0, -max, max, 0, 1), new(new DateTime(2020, 1, 4), 0, 0, 0, 0, 1),
        ];
        Assert.Throws<OverflowException>(() => RenkoSnapshot.Calculate(bars, max, true).Skip(2).First());
        Assert.Throws<OverflowException>(() => RenkoSnapshot.ExactFrom(bars, max, true, 2).First());
    }

    [Fact]
    public void AChartOneBrickPastTheListLimitFailsFastAndStaysLazilyExact()
    {
        var limit = RenkoSnapshot.MaxBricks;
        Bar[] atLimit = [Candle(0, 0, 0), Candle(1, limit, 1)];
        Bar[] pastLimit = [Candle(0, 0, 0), Candle(1, limit + 1, 1)];
        Assert.True(RenkoSnapshot.ExactBrickCount(atLimit, 1, false).Big() == limit);
        Assert.True(RenkoSnapshot.ExactBrickCount(pastLimit, 1, false).Big() == limit + 1);
        // Counted before anything is built, so this fails at once rather than after filling memory.
        Assert.Throws<OverflowException>(() => RenkoSnapshot.Calculate(pastLimit, 1, false, IndicatorNumerics.Fast));
        Assert.Equal(3, RenkoSnapshot.Calculate(pastLimit, 1).Take(3).Count());
        var last = RenkoSnapshot.ExactFrom(pastLimit, 1, false, limit - 1).ToArray();
        Assert.Equal(2, last.Length);
        Assert.Equal((double)(limit - 1), last[0].Open);
        Assert.Equal((double)limit, last[0].Close);
        Assert.Equal((double)(limit + 1), last[1].Close);
    }

    private static Bar Candle(int day, double close, double volume) =>
        new(new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddDays(day), close, close, close, close, volume);

    private static int Compare(double?[][] exact, double?[][] fast, IReadOnlyList<Bar> bars, string where)
    {
        var compared = 0;
        Assert.Equal(exact.Length, fast.Length);
        for (var slot = 0; slot < exact.Length; slot++)
        {
            Assert.Equal(exact[slot].Length, fast[slot].Length);
            for (var i = 0; i < exact[slot].Length; i++)
            {
                double? expected = exact[slot][i], actual = fast[slot][i];
                Assert.True(expected.HasValue == actual.HasValue,
                    $"{where}: slot {slot}, bar {i} expected {Show(expected)}, was {Show(actual)}");
                if (expected is not double value || actual is not double other) continue;
                compared++;
                // Bricks outnumber or undershoot the bars, so a row may have no bar to take a scale from.
                var scale = Math.Max(Math.Abs(value), i < bars.Count ? Math.Abs(bars[i].Close) : 0);
                Assert.True(Math.Abs(value - other) <= Tolerance * Math.Max(scale, 1e-300),
                    $"{where}: slot {slot}, bar {i} expected {value:R}, was {other:R}");
            }
        }
        return compared;
    }

    /// <summary>The bar whose bricks the fast chart could not hold, or null when it holds them all.</summary>
    private static int? FastBrickLimit(BrickCase brick, IReadOnlyList<Bar> bars)
    {
        try
        {
            _ = brick.Chart(bars, IndicatorNumerics.Fast);
            return null;
        }
        catch (OverflowException overflow) when (overflow.Data[RenkoSnapshot.BrickBarKey] is int bar)
        {
            return bar;
        }
        catch (Exception failure) when (failure is OverflowException or ArgumentException)
        {
            // Any other failure is compared with the exact route's below, as before.
            return null;
        }
    }

    // Every brick of the bars before the limit, fast and exact, then the exact chart's next bricks, all of the limit bar.
    private static int CompareBeforeTheLimit(BrickCase brick, IReadOnlyList<Bar> bars, int limit, string where)
    {
        var time = bars[limit].Time;
        var size = brick.FastSize(bars);
        Assert.True(size is double, $"{where}: the fast chart overflowed without a brick size");
        var before = bars.Take(limit).ToArray();
        // A chart's bricks for a bar depend only on the bars up to it and the size, so the fast chart of the bars before
        // the limit is the fast chart's prefix.
        var fast = Bricks(Indicators.Fast.FastSnapshots.Renko(before, size ?? 0, brick.HighLow));
        var exactBricks = brick.Chart(bars, IndicatorNumerics.Exact);
        var exact = Bricks(exactBricks.TakeWhile(row => row.Date < time));
        var compared = Compare(exact, fast, bars, where + $" (bars before {limit})");
        var past = exactBricks.SkipWhile(row => row.Date < time).Take(BricksPastTheLimit).ToArray();
        Assert.True(past.Length == BricksPastTheLimit && past.All(row => row.Date == time),
            $"{where}: the fast chart could not hold bar {limit}'s bricks, but the exact chart drew only {past.Length} for it");
        return compared;
    }

    [Fact]
    public void FastRenkoRefusesABarWhoseBricksNoListCanHold()
    {
        // After the impulse an ATR(2) decays toward zero, so the next move asks for trillions of bricks.
        var bars = FastNumericsParityTests.Fixtures().Single(f => f.Name == "impulse 93").Bars;
        var overflow = Assert.Throws<OverflowException>(() => RenkoSnapshot.CalculateAtr(bars, 2, false, IndicatorNumerics.Fast));
        Assert.StartsWith("Renko brick count is not representable", overflow.Message, StringComparison.Ordinal);
        var bar = Assert.IsType<int>(overflow.Data[RenkoSnapshot.BrickBarKey]);
        Assert.InRange(bar, 1, bars.Length - 1);
        // The exact chart is lazy and keeps drawing that bar's bricks.
        var exact = RenkoSnapshot.CalculateAtr(bars, 2).SkipWhile(row => row.Date < bars[bar].Time).Take(3).ToArray();
        Assert.Equal(3, exact.Length);
        Assert.All(exact, row => Assert.Equal(bars[bar].Time, row.Date));
    }

    [Fact]
    public void FastRenkoRefusesAChartThatOnlyOverflowsLaterBeforeAllocatingIt()
    {
        // Bar 1 asks for a billion one-dollar bricks, which a list can hold; bar 2 asks for two billion more, which
        // takes the chart past the largest array. Counted from the closes, not from the implementation.
        var bars = new[] { 1d, 1_000_000_001d, 3_000_000_001d }
            .Select((close, i) => new Bar(new DateTime(2024, 1, 1).AddDays(i), close, close, close, close, 1))
            .ToArray();
        Assert.True(1_000_000_000L <= RenkoSnapshot.MaxBricks && 3_000_000_000L - 2 > RenkoSnapshot.MaxBricks);

        var allocated = GC.GetAllocatedBytesForCurrentThread();
        var overflow = Assert.Throws<OverflowException>(() => RenkoSnapshot.Calculate(bars, 1, false, IndicatorNumerics.Fast));
        allocated = GC.GetAllocatedBytesForCurrentThread() - allocated;

        Assert.Equal(2, Assert.IsType<int>(overflow.Data[RenkoSnapshot.BrickBarKey]));
        // A billion bricks would be tens of gigabytes; the refusal is decided before any of them exist.
        Assert.True(allocated < 16 * 1024 * 1024, $"allocated {allocated} bytes before refusing");
    }

    private static string Show(double? value) => value is double present ? present.ToString("R") : "absent";

    // Bricks are a list of their own length; a different number of bricks fails the length comparison.
    private static double?[][] Bricks(IEnumerable<RenkoBrick> bricks)
    {
        var rows = bricks.ToArray();
        double?[] Column(Func<RenkoBrick, double> read) => [.. rows.Select(row => (double?)read(row))];
        return
        [
            Column(row => row.Open), Column(row => row.High), Column(row => row.Low), Column(row => row.Close),
            Column(row => row.Volume), Column(row => row.IsUp ? 1 : 0), Column(row => row.Date.Ticks),
        ];
    }

    private static double?[][] Plain(IReadOnlyList<double> values) => [[.. values.Select(value => (double?)value)]];

    private static double?[][] Swings(IReadOnlyList<ZigZagValue> rows) =>
    [
        [.. rows.Select(row => row.ZigZag)],
        [.. rows.Select(row => row.PointType is ZigZagPointKind kind ? (double)kind : (double?)null)],
        [.. rows.Select(row => row.RetraceHigh)],
        [.. rows.Select(row => row.RetraceLow)],
    ];

    private static double?[][] Stops(IReadOnlyList<VolatilityStopValue> rows) =>
    [
        [.. rows.Select(row => row.Sar)],
        [.. rows.Select(row => row.UpperBand)],
        [.. rows.Select(row => row.LowerBand)],
        [.. rows.Select(row => row.IsStop is bool stop ? stop ? 1d : 0d : (double?)null)],
    ];

    private static double?[][] Confirmed(IReadOnlyList<ConfirmedParabolicValue> rows) =>
    [
        [.. rows.Select(row => row.Sar)],
        [.. rows.Select(row => row.IsReversal is bool reversal ? reversal ? 1d : 0d : (double?)null)],
    ];
}
