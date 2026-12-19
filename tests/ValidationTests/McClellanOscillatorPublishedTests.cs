using OoplesFinance.StockIndicators.Builder;
using OoplesFinance.StockIndicators.Indicators;
using OoplesFinance.StockIndicators.Exceptions;
using OoplesFinance.StockIndicators.Streaming;

namespace OoplesFinance.StockIndicators.Tests.Unit.ValidationTests;

/// <summary>
/// The McClellan Oscillator as Sherman and Marian McClellan publish it: the 10% trend less the 5% trend of daily
/// net advances (advancing less declining issues). With exponential averages those are the 19- and 39-period
/// averages, whose smoothing constants 2 / (19 + 1) and 2 / (39 + 1) are exactly 0.10 and 0.05.
/// </summary>
public sealed class McClellanOscillatorPublishedTests
{
    // Hand-computed. The averages are seeded by the mean of their first n values, so after 39 days of zero net
    // advances both trends are 0. Day 39 has 100 net advances:
    //   10% trend = 0 + 0.10 * (100 - 0) = 10,  5% trend = 0 + 0.05 * (100 - 0) = 5,  oscillator = 5.
    // Day 40 has 0:
    //   10% trend = 10 + 0.10 * (0 - 10) = 9,   5% trend = 5 + 0.05 * (0 - 5) = 4.75, oscillator = 4.25.
    // Day 41 has -200:
    //   10% trend = 9 + 0.10 * (-200 - 9) = -11.9, 5% trend = 4.75 + 0.05 * (-200 - 4.75) = -5.4875,
    //   oscillator = -6.4125.
    private static readonly double[] NetAdvances = Enumerable.Repeat(0d, 39).Concat(new[] { 100d, 0, -200 }).ToArray();
    private static readonly double[] HandOscillator = Enumerable.Repeat(0d, 39).Concat(new[] { 5, 4.25, -6.4125 }).ToArray();

    private static Bar[] BreadthBars(double[] netAdvances) => netAdvances
        .Select((value, i) => new Bar(DateTime.UnixEpoch.AddDays(i), value, value, value, value, 1)).ToArray();

    private static Bar[] PriceBars() => Enumerable.Range(0, 60)
        .Select(i => 100 + 5 * Math.Sin(i * 0.4))
        .Select((price, i) => new Bar(DateTime.UnixEpoch.AddDays(i), price, price + 1, price - 1, price, 1000)).ToArray();

    private static double[] Independent(double[] netAdvances)
    {
        // The recurrence written out, with the published constants, independent of the library's averages.
        static double[] Trend(double[] values, int seed, double alpha)
        {
            var trend = new double[values.Length];
            double sum = 0;
            for (var i = 0; i < values.Length; i++)
            {
                if (i < seed) { sum += values[i]; trend[i] = sum / (i + 1); }
                else trend[i] = trend[i - 1] + alpha * (values[i] - trend[i - 1]);
            }

            return trend;
        }

        var tenPercent = Trend(netAdvances, 19, 0.10);
        var fivePercent = Trend(netAdvances, 39, 0.05);
        return tenPercent.Select((v, i) => v - fivePercent[i]).ToArray();
    }

    [Fact]
    public async Task TheBuilderMatchesTheHandComputedExample()
    {
        var oscillator = new McClellanOscillator(14);
        var selected = oscillator.Of(new Sma(1));
        using var run = await new StockIndicatorBuilder().ConfigureSource(Bars.From(BreadthBars(NetAdvances)))
            .ConfigureIndicators(selected).BuildAsync();

        var actual = run[oscillator.Value].ToArray();
        Assert.Equal(HandOscillator.Length, actual.Length);
        for (var i = 0; i < HandOscillator.Length; i++) Assert.Equal(HandOscillator[i], actual[i], 12);
    }

    [Fact]
    public void BatchAndStreamingMatchTheHandComputedExample()
    {
        var bars = BreadthBars(NetAdvances);
#pragma warning disable CS0618 // The v1 batch surface is what is under test.
        var data = new StockData(bars.Select(b => b.Open), bars.Select(b => b.High), bars.Select(b => b.Low),
            bars.Select(b => b.Close), bars.Select(b => b.Volume), bars.Select(b => b.Time));
        data.CustomValuesList = NetAdvances.ToList();
        var batch = data.CalculateMcClellanOscillator().OutputValues["Mo"];
#pragma warning restore CS0618
        for (var i = 0; i < HandOscillator.Length; i++) Assert.Equal(HandOscillator[i], batch[i], 12);

        using var state = new McClellanOscillatorState();
        for (var i = 0; i < bars.Length; i++)
        {
            var b = bars[i];
            var bar = new OhlcvBar("BREADTH", BarTimeframe.Days(1), b.Time, b.Time, b.Open, b.High, b.Low, b.Close, b.Volume, true);
            Assert.Equal(HandOscillator[i], state.Update(bar, true, false).Value, 12);
        }
    }

    [Fact]
    public async Task EveryRouteMatchesThePublishedRecurrenceOverALongerSeries()
    {
        var netAdvances = Enumerable.Range(0, 120).Select(i => Math.Round(800 * Math.Sin(i * 0.23) + 150 * Math.Cos(i * 1.7))).ToArray();
        var expected = Independent(netAdvances);

        var oscillator = new McClellanOscillator(14);
        using var run = await new StockIndicatorBuilder().ConfigureSource(Bars.From(BreadthBars(netAdvances)))
            .ConfigureIndicators(oscillator.Of(new Sma(1))).BuildAsync();
        var built = run[oscillator.Value].ToArray();
        for (var i = 0; i < expected.Length; i++) Assert.Equal(expected[i], built[i], 9);

        using var fast = await new StockIndicatorBuilder().ConfigureSource(Bars.From(BreadthBars(netAdvances)))
            .ConfigureNumerics(IndicatorNumerics.Fast).ConfigureIndicators(oscillator.Of(new Sma(1))).BuildAsync();
        var fastValues = fast[oscillator.Value].ToArray();
        for (var i = 0; i < expected.Length; i++) Assert.Equal(expected[i], fastValues[i], 9);
    }

    [Fact]
    public void TheBuilderRefusesAnInstrumentsPricesAndNamesTheProxy()
    {
        var error = Assert.Throws<ArgumentException>(() =>
            new StockIndicatorBuilder().ConfigureSource(Bars.From(PriceBars())).ConfigureIndicators(new McClellanOscillator(14)));
        Assert.Contains("net advances", error.Message, StringComparison.Ordinal);
        Assert.Contains("McClellanBreadthProxy", error.Message, StringComparison.Ordinal);

        // Nested under another indicator it reads the same prices, and is refused the same way.
        Assert.Throws<ArgumentException>(() => new StockIndicatorBuilder().ConfigureIndicators(new Sma(5).Of(new McClellanOscillator(14))));
    }

    [Fact]
    public void TheBatchCallRefusesAnInstrumentsPricesAndNamesTheProxy()
    {
        var bars = PriceBars();
#pragma warning disable CS0618 // The v1 batch surface is what is under test.
        var data = new StockData(bars.Select(b => b.Open), bars.Select(b => b.High), bars.Select(b => b.Low),
            bars.Select(b => b.Close), bars.Select(b => b.Volume), bars.Select(b => b.Time));
        var error = Assert.Throws<CalculationException>(() => data.CalculateMcClellanOscillator());
#pragma warning restore CS0618
        Assert.Contains("net advances", error.Message, StringComparison.Ordinal);
        Assert.Contains("McClellanBreadthProxy", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void TheFactoryStateRefusesPricesUntilASeriesIsSelected()
    {
        using var state = new McClellanOscillatorState { RequiresSelectedInput = true };
        var bar = new OhlcvBar("PRICE", BarTimeframe.Days(1), DateTime.UnixEpoch, DateTime.UnixEpoch, 100, 101, 99, 100, 1000, true);
        var error = Assert.Throws<CalculationException>(() => state.Update(bar, true, false));
        Assert.Contains("McClellanBreadthProxy", error.Message, StringComparison.Ordinal);

        ((ICustomInputConsumer)state).ReadCloseAsInput();
        Assert.Equal(0, state.Update(bar, true, false).Value);
    }

    [Fact]
    public async Task TheProxyKeepsTheOldSingleInstrumentReadingWithoutTheInventedFirstAdvance()
    {
        // A rising series: bar 0 has no earlier close, so it counts as neither; every later bar is an advance.
        var bars = Enumerable.Range(1, 30).Select(i => new Bar(DateTime.UnixEpoch.AddDays(i), i, i, i, i, 1)).ToArray();
        var proxy = new McClellanBreadthProxy();
        using var run = await new StockIndicatorBuilder().ConfigureSource(Bars.From(bars)).ConfigureIndicators(proxy).BuildAsync();
        Assert.Equal(Enumerable.Range(0, 30).Select(i => (double)Math.Min(i, 19)), run[proxy.AdvSum].ToArray());
        Assert.All(run[proxy.DecSum].ToArray(), value => Assert.Equal(0, value));

        // Bar 0's net ratio is 0 rather than +1000, and every later bar's is +1000.
#pragma warning disable CS0618 // The v1 batch surface is what is under test.
        var data = new StockData(bars.Select(b => b.Open), bars.Select(b => b.High), bars.Select(b => b.Low),
            bars.Select(b => b.Close), bars.Select(b => b.Volume), bars.Select(b => b.Time));
        var batch = data.CalculateMcClellanBreadthProxy().OutputValues["AdvSum"];
#pragma warning restore CS0618
        Assert.Equal(run[proxy.AdvSum].ToArray(), batch);
    }
}
