using OoplesFinance.StockIndicators.Builder;
using OoplesFinance.StockIndicators.Indicators;
using OoplesFinance.StockIndicators.Streaming;

namespace OoplesFinance.StockIndicators.Tests.Unit.ValidationTests;

/// <summary>
/// Hand-computed examples of indicators checked against the definitions their authors published: Barbara Star's
/// DMI Stochastic, Chande's Aroon Oscillator as TA-Lib takes it and TA-Lib's TRIMA. Each is run on
/// the builder, the v1 batch call and the streaming state, so no route keeps the old reading.
/// </summary>
public sealed class PublishedDefinitionTests
{
    private static Bar[] ClosesOnly(params double[] closes) => closes
        .Select((close, i) => new Bar(DateTime.UnixEpoch.AddDays(i), close, close, close, close, 1)).ToArray();

#pragma warning disable CS0618 // The v1 batch surface is one of the routes under test.
    private static StockData Data(Bar[] bars) => new(bars.Select(b => b.Open), bars.Select(b => b.High),
        bars.Select(b => b.Low), bars.Select(b => b.Close), bars.Select(b => b.Volume), bars.Select(b => b.Time));
#pragma warning restore CS0618

    private static double[] Stream(IStreamingIndicatorState state, Bar[] bars, string? key = null)
    {
        var values = new double[bars.Length];
        for (var i = 0; i < bars.Length; i++)
        {
            var b = bars[i];
            var bar = new OhlcvBar("HAND", BarTimeframe.Days(1), b.Time, b.Time, b.Open, b.High, b.Low, b.Close, b.Volume, true);
            var result = state.Update(bar, true, key is not null);
            values[i] = key is null ? result.Value : result.Outputs is { } outputs ? outputs[key] : double.NaN;
        }

        return values;
    }

    private static async Task<double[]> Build(Bar[] bars, IIndicator root, IIndicatorOutput output)
    {
        using var run = await new StockIndicatorBuilder().ConfigureSource(Bars.From(bars)).ConfigureIndicators(root).BuildAsync();
        return run[output].ToArray();
    }

    [Fact]
    public async Task TriangularAverageOfThreeWeighsItsBarsOneTwoOne()
    {
        // TA-Lib TRIMA(3): two 2-bar averages, weights 1, 2, 1 over 4. At closes 1, 2, 4, 8:
        // bar 2: (1 + 2 * 2 + 4) / 4 = 2.25, bar 3: (2 + 2 * 4 + 8) / 4 = 4.5.
        // Two 3-bar averages would need five bars before the first value.
        var bars = ClosesOnly(1, 2, 4, 8);
        var tma = new TriangularMovingAverage(3);
        var built = await Build(bars, tma, tma.Value);
        Assert.Equal(2.25, built[2], 12);
        Assert.Equal(4.5, built[3], 12);

#pragma warning disable CS0618
        var batch = Data(bars).CalculateTriangularMovingAverage(length: 3).OutputValues["Tma"];
#pragma warning restore CS0618
        Assert.Equal(2.25, batch[2], 12);
        Assert.Equal(4.5, batch[3], 12);

        using var state = new TriangularMovingAverageState(length: 3);
        var streamed = Stream(state, bars);
        Assert.Equal(2.25, streamed[2], 12);
        Assert.Equal(4.5, streamed[3], 12);

        // TRIMA(4): a 2-bar then a 3-bar average, weights 1, 2, 2, 1 over 6: (1 + 2 * 2 + 2 * 4 + 8) / 6 = 3.5.
        var even = new TriangularMovingAverage(4);
        Assert.Equal(3.5, (await Build(bars, even, even.Value))[3], 12);
        Assert.Equal(4, even.WarmupBars);
    }

    [Fact]
    public async Task AroonOscillatorLooksAtTheCurrentBarAndLengthBarsBefore()
    {
        // Length 3, closes 4, 3, 2, 1: at the fourth bar the window is all four closes. The high is 3 bars old,
        // so Aroon Up = 100 * (3 - 3) / 3 = 0; the low is today, so Aroon Down = 100 and the oscillator -100.
        var bars = ClosesOnly(4, 3, 2, 1);
        var aroon = new Aroon(3);
        using var run = await new StockIndicatorBuilder().ConfigureSource(Bars.From(bars)).ConfigureIndicators(aroon).BuildAsync();
        Assert.Equal(-100, run[aroon.Value].ToArray()[3], 12);
        Assert.Equal(0, run[aroon.AroonUp].ToArray()[3], 12);
        Assert.Equal(100, run[aroon.AroonDown].ToArray()[3], 12);
        Assert.Equal(4, aroon.WarmupBars);

#pragma warning disable CS0618
        var batch = Data(bars).CalculateAroonOscillator(3).OutputValues;
#pragma warning restore CS0618
        Assert.Equal(-100, batch["Aroon"][3], 12);
        Assert.Equal(0, batch["AroonUp"][3], 12);

        using var state = new AroonOscillatorState(3);
        Assert.Equal(-100, Stream(state, bars)[3], 12);

        // Length 1 keeps the current bar and the one before on every route: a fall reads -100, a rise +100.
        var rising = ClosesOnly(1, 2, 1);
        var one = new Aroon(1);
        var builtOne = await Build(rising, one, one.PrimaryOutput);
        using var stateOne = new AroonOscillatorState(1);
        var streamedOne = Stream(stateOne, rising);
        Assert.Equal(new[] { 100d, -100 }, builtOne.Skip(1));
        Assert.Equal(new[] { 100d, -100 }, streamedOne.Skip(1));
    }

    [Fact]
    public void DmiStochasticRisesWithAnUptrendAsStarDefinesIt()
    {
        // Star's DMI oscillator is +DI less -DI. For the first bars of a rise after a long fall, each bar adds an
        // up move to the 10-bar directional sums and drops a down move, so +DI less -DI climbs every bar: each is
        // the top of its 10-bar range, %K is 100 and both 3-bar smoothings of it are 100, the overbought end.
        // The mirror image reads -DI less +DI falling, the bottom of its range, so 0.
        var falling = Enumerable.Range(0, 25).Select(i => 200d - 2 * i);
        var rising = Enumerable.Range(1, 8).Select(i => 152d + 3 * i);
        var closes = falling.Concat(rising).ToArray();
        var bars = closes.Select((c, i) => new Bar(DateTime.UnixEpoch.AddDays(i), c, c + 1, c - 1, c, 1)).ToArray();
        var mirrored = closes.Select((c, i) => new Bar(DateTime.UnixEpoch.AddDays(i), 400 - c, 400 - c + 1, 400 - c - 1, 400 - c, 1)).ToArray();

#pragma warning disable CS0618
        var up = Data(bars).CalculateDMIStochastic().OutputValues["DmiStochastic"];
        var down = Data(mirrored).CalculateDMIStochastic().OutputValues["DmiStochastic"];
#pragma warning restore CS0618
        Assert.Equal(100, up[^1], 9);
        Assert.Equal(0, down[^1], 9);

        using var state = new DMIStochasticState();
        Assert.Equal(100, Stream(state, bars)[^1], 9);
    }
}
