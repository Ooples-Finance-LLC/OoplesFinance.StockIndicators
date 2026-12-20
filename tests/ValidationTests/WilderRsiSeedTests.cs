using OoplesFinance.StockIndicators.Builder;
using OoplesFinance.StockIndicators.Indicators;
using OoplesFinance.StockIndicators.Streaming;

namespace OoplesFinance.StockIndicators.Tests.Unit.ValidationTests;

/// <summary>
/// Wilder's RSI (New Concepts in Technical Trading Systems, 1978; TA-Lib ta_RSI.c) averages the first length
/// changes, which take length + 1 closes, and then smooths each later change in with weight 1 / length.
/// Each example is computed by hand and checked on the builder, the v1 batch call and the streaming state.
/// </summary>
public sealed class WilderRsiSeedTests
{
    private static Bar[] ClosesOnly(params double[] closes) => closes
        .Select((close, i) => new Bar(DateTime.UnixEpoch.AddDays(i), close, close, close, close, 1)).ToArray();

#pragma warning disable CS0618 // The v1 batch surface is one of the routes under test.
    private static StockData Data(Bar[] bars) => new(bars.Select(b => b.Open), bars.Select(b => b.High),
        bars.Select(b => b.Low), bars.Select(b => b.Close), bars.Select(b => b.Volume), bars.Select(b => b.Time));
#pragma warning restore CS0618

    private static double[] Stream(IStreamingIndicatorState state, Bar[] bars)
    {
        var values = new double[bars.Length];
        for (var i = 0; i < bars.Length; i++)
        {
            var b = bars[i];
            var bar = new OhlcvBar("HAND", BarTimeframe.Days(1), b.Time, b.Time, b.Open, b.High, b.Low, b.Close, b.Volume, true);
            values[i] = state.Update(bar, true, false).Value;
        }

        return values;
    }

    private static async Task<double[]> Build(Bar[] bars, IIndicator root, IIndicatorOutput output)
    {
        using var run = await new StockIndicatorBuilder().ConfigureSource(Bars.From(bars)).ConfigureIndicators(root).BuildAsync();
        return run[output].ToArray();
    }

    [Fact]
    public async Task WildersRsiSeedsWithTheMeanOfTheFirstLengthChanges()
    {
        // Closes 100, 99, ..., 93, then 94, ..., 101: seven unit losses, then unit gains. At the fifteenth close
        // (index 14) there are 14 changes, seven of each, so Wilder's first average gain and loss are both
        // 7 / 14 = 0.5 and RSI(14) = 100 * 0.5 / (0.5 + 0.5) = 50. One more unit gain: average gain
        // (0.5 * 13 + 1) / 14 = 7.5 / 14, average loss 0.5 * 13 / 14 = 6.5 / 14, RSI = 100 * 7.5 / 14.
        // Smoothing from zero and counting the first close as a zero change read 62.69 at index 14 instead.
        var closes = Enumerable.Range(0, 8).Select(i => 100d - i).Concat(Enumerable.Range(1, 8).Select(i => 93d + i)).ToArray();
        var bars = ClosesOnly(closes);
        var rsi = new Rsi(14);
        var built = await Build(bars, rsi, rsi.Value);
        Assert.Equal(50, built[14], 12);
        Assert.Equal(100 * 7.5 / 14, built[15], 12);

#pragma warning disable CS0618
        var batch = Data(bars).CalculateRelativeStrengthIndex().OutputValues["Rsi"];
#pragma warning restore CS0618
        Assert.Equal(50, batch[14], 12);
        Assert.Equal(100 * 7.5 / 14, batch[15], 12);

        using var state = new RelativeStrengthIndexState();
        var streamed = Stream(state, bars);
        Assert.Equal(50, streamed[14], 12);
        Assert.Equal(100 * 7.5 / 14, streamed[15], 12);

        // RSI(14) needs 15 closes, so 14 do not warm it up.
        Assert.Equal(15, rsi.WarmupBars);
    }
}
