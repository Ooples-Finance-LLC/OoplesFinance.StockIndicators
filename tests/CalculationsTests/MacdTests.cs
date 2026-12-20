using OoplesFinance.StockIndicators.Builder.Compute;
using OoplesFinance.StockIndicators.Indicators;
using OoplesFinance.StockIndicators.Streaming;
using OoplesFinance.StockIndicators.Validation;

namespace OoplesFinance.StockIndicators.Tests.Unit.CalculationsTests;

public sealed class MacdTests
{
    /// <summary>The adversarial series where a merely bounded simple average loses the line to cancellation.</summary>
    public static TheoryData<string> CancellingSeries => new() { "large-offset", "cascaded-cancellation" };

    private static Bar[] Series(string shape) =>
        IndicatorAdversarialCases.Generate(96, 244).Single(f => f.Name.EndsWith("/" + shape, StringComparison.Ordinal)).Bars.ToArray();

    private static StockData Data(IReadOnlyList<Bar> bars) => new(bars.Select(b => b.Open), bars.Select(b => b.High),
        bars.Select(b => b.Low), bars.Select(b => b.Close), bars.Select(b => b.Volume), bars.Select(b => b.Time));

    /// <summary>
    /// With simple averages the line is the difference of two near-equal averages and the histogram the difference
    /// of the line and its own average, so each average must be its window's exact mean rounded once. A running
    /// sum held only within a bound of that mean was 1 ulp off on a 1e12 offset, which the histogram turned into
    /// 4%, and 5e-12 off at the first full windows of a cancelling series, which the signal turned into 5e-9.
    /// </summary>
    [Theory]
    [MemberData(nameof(CancellingSeries))]
    public void SimpleAverageStagesAreEachTheirWindowsExactMeanRoundedOnce(string shape)
    {
        var bars = Series(shape);
        var close = bars.Select(b => b.Close).ToArray();
        var fast = BuiltInFormulaReferences.Average(close, 19, 1);
        var slow = BuiltInFormulaReferences.Average(close, 39, 1);
        var line = fast.Select((v, i) => v - slow[i]).ToArray();
        var signal = BuiltInFormulaReferences.Average(line, 9, 1);
        var histogram = line.Select((v, i) => v - signal[i]).ToArray();

        var result = Data(bars).CalculateMovingAverageConvergenceDivergence(MovingAvgType.SimpleMovingAverage, 19, 39, 9).OutputValues;

        Bits(line, result["Macd"]);
        Bits(signal, result["Signal"]);
        Bits(histogram, result["Histogram"]);
    }

    /// <summary>
    /// The breadth proxy's simple averages go through the same convergence divergence on every route, so its batch,
    /// fast path and streaming state agree to the bit on a cancelling series.
    /// </summary>
    [Theory]
    [MemberData(nameof(CancellingSeries))]
    public void BreadthProxySimpleAverageAgreesOnEveryRoute(string shape)
    {
        var bars = Series(shape);
        var batch = Data(bars).CalculateMcClellanBreadthProxy(MovingAvgType.SimpleMovingAverage).OutputValues;
        using var state = new McClellanBreadthProxyState(MovingAvgType.SimpleMovingAverage);
        var streamed = new Dictionary<string, List<double>>();
        foreach (var bar in bars)
        {
            var update = state.Update(new OhlcvBar("PROXY", BarTimeframe.Minutes(1), bar.Time, bar.Time, bar.Open, bar.High,
                bar.Low, bar.Close, bar.Volume, true), true, true);
            foreach (var published in update.Outputs ?? throw new InvalidOperationException("The proxy publishes its outputs."))
            {
                if (!streamed.TryGetValue(published.Key, out var values)) streamed[published.Key] = values = new List<double>();
                values.Add(published.Value);
            }
        }

        foreach (var (output, key) in new[] { (IndicatorOutput.Mo, "Mo"), (IndicatorOutput.Signal, "Signal"),
            (IndicatorOutput.Histogram, "Histogram") })
        {
            using var context = new ComputeContext();
            using var fast = IndicatorCompute.ComputeMcClellanBreadthProxyFast(Data(bars), context,
                maType: MovingAvgType.SimpleMovingAverage, outputKey: output);
            Bits(batch[key], fast.Span.ToArray());
            Bits(batch[key], streamed[key]);
        }
    }

    private static void Bits(IReadOnlyList<double> expected, IReadOnlyList<double> actual) =>
        Assert.Equal(expected.Select(BitConverter.DoubleToInt64Bits), actual.Select(BitConverter.DoubleToInt64Bits));
}
