using OoplesFinance.StockIndicators.Builder;
using OoplesFinance.StockIndicators.Builder.Compute;
using OoplesFinance.StockIndicators.Builder.Specs;
using OoplesFinance.StockIndicators.Core;
using OoplesFinance.StockIndicators.Helpers;
using OoplesFinance.StockIndicators.Indicators;
using OoplesFinance.StockIndicators.Streaming;
using OoplesFinance.StockIndicators.Validation;
namespace OoplesFinance.StockIndicators.Tests.Unit.ValidationTests;
public sealed class HammingIndicatorNumericalTests
{
    private static readonly IndicatorErrorBudget Budget = IndicatorErrorBudget.Exact;
    private static void Equal(double[] expected, double[] actual) { Assert.Equal(expected.Length, actual.Length); for (var i = 0; i < expected.Length; i++) Assert.True(Budget.Accepts(expected[i], actual[i]), $"bar {i}: {expected[i]:R} != {actual[i]:R}"); }
    private static StockData Data(Bar[] bars) => new(bars.Select(b => b.Open), bars.Select(b => b.High), bars.Select(b => b.Low), bars.Select(b => b.Close), bars.Select(b => b.Volume), bars.Select(b => b.Time));
    private static OhlcvBar Native(Bar b) => new("BEL", BarTimeframe.Minutes(1), b.Time, b.Time, b.Open, b.High, b.Low, b.Close, b.Volume, true);
    private static Bar Candle(double close, double high = 4, double low = 0) => new(DateTime.UnixEpoch, 0, high, low, close, 1);
    public static IEnumerable<object[]> Cases => IndicatorValidationDiscovery.Discover(new[] { typeof(IIndicator).Assembly }).Where(c => c.IndicatorType == typeof(EhlersHammingWindowIndicator)).Select(c => new object[] { c });
    public static IEnumerable<object[]> Routes => Cases.SelectMany(c => new[] { "batch", "fast", "arm", "native", "streaming" }.Select(route => new object[] { c[0], route }));
    [Theory, MemberData(nameof(Routes))]
    public void EveryRouteMatchesIndependentCoefficientWindow(IndicatorValidationCase c, string route) =>
        new OrdinalFamilyNumericalTests().CheckRoutes(c, route, bars => Expected(bars, c.Factory()), IndicatorErrorBudget.Exact);
    [Theory, MemberData(nameof(Cases))]
    public Task SelectedSourcePreservesOriginalCandles(IndicatorValidationCase c) => new OrdinalFamilyNumericalTests().SelectedSourcePreservesTheFormulaAndOriginalCandleFields(c);
    [Theory, MemberData(nameof(Cases))]
    public void EveryOutputRejectsInjectedFaults(IndicatorValidationCase c) => new OrdinalFamilyNumericalTests().EveryPublishedOutputRejectsAnInjectedValueFault(c);
    [Theory, MemberData(nameof(Cases))]
    public Task NumericalClassesAreEnrolled(IndicatorValidationCase c) => new OrdinalFamilyNumericalTests().PublicConfigurationsPassEveryNumericalClass(c);
    private static Dictionary<string, double[]> Expected(IReadOnlyList<Bar> bars, IIndicator indicator)
    { var options = (EhlersHammingWindowIndicatorSpecOptions)((IBuiltInIndicator)indicator).CreateOptions(); return BuiltInFormulaReferences.HammingIndicatorOutputs(bars, options.Length, Kind(options.MaType)); }
    private static int Kind(MovingAvgType kind) => kind switch { MovingAvgType.EhlersHammingMovingAverage => 7, MovingAvgType.SimpleMovingAverage => 1, MovingAvgType.WeightedMovingAverage => 2, MovingAvgType.ExponentialMovingAverage => 3, _ => 6 };
    private static void Check(Bar[] bars, int length, MovingAvgType kind)
    {
        var expected = BuiltInFormulaReferences.HammingIndicatorOutputs(bars, length, Kind(kind));
        var batch = Data(bars).CalculateEhlersHammingWindowIndicator(kind, length);
        foreach (var key in expected.Keys) Assert.Equal(expected[key], batch.OutputValues[key]);
        using var context = new ComputeContext();
        foreach (var key in expected.Keys)
        { using var output = IndicatorCompute.ComputeEhlersHammingWindowFast(Data(bars), context, length, kind, Output(key)); Assert.Equal(expected[key], output.ToArray()); }
        using var state = new EhlersHammingWindowIndicatorState(kind, length);
        for (var pass = 0; pass < 2; pass++)
        {
            state.Update(Native(Candle(double.MaxValue)), true, false); state.Reset();
            for (var i = 0; i < bars.Length; i++)
            {
                state.Update(Native(Candle(-double.MaxValue)), false, false);
                foreach (var commit in new[] { false, false, true })
                {
                    var actual = state.Update(Native(bars[i]), commit, true);
                    Assert.Equal(expected["Ehwi"][i], actual.Value);
                    foreach (var key in expected.Keys) Assert.Equal(expected[key][i], actual.Outputs![key]);
                }
            }
        }
    }
    [Fact]
    public void SingleTapRetainsTheDifferenceAndRoc()
    {
        var bars = new[] { Candle(1), Candle(2), Candle(4) };
        var expected = BuiltInFormulaReferences.HammingIndicatorOutputs(bars, 1, 7);
        Assert.Equal(new[] { 1d, 2, 4 }, expected["Ehwi"]);
        Assert.Equal(new[] { Math.PI / 2, Math.PI / 2, Math.PI }, expected["Roc"]);
        Check(bars, 1, MovingAvgType.EhlersHammingMovingAverage);
    }
    [Fact]
    public void WideDifferencesAndLaterRocCancellationRemainRepresentable()
    {
        foreach (var scale in new[] { double.Epsilon, 1d, double.MaxValue })
        foreach (var kind in new[] { MovingAvgType.EhlersHammingMovingAverage, MovingAvgType.SimpleMovingAverage, MovingAvgType.WeightedMovingAverage, MovingAvgType.ExponentialMovingAverage, MovingAvgType.WildersSmoothingMethod })
        foreach (var length in new[] { 1, 2, 3, 4, 20 })
        {
            var bars = Enumerable.Range(0, 32).Select(i => new Bar(DateTime.UnixEpoch, i < 12 ? -scale : 1, 4, 0, i < 12 ? scale : i % 3, 1)).ToArray();
            Check(bars, length, kind); Check(Array.Empty<Bar>(), length, kind);
        }
        var wide = Enumerable.Range(0, 3).Select(_ => new Bar(DateTime.UnixEpoch, -double.MaxValue, 4, 0, double.MaxValue, 1)).ToArray();
        var expected = BuiltInFormulaReferences.HammingIndicatorOutputs(wide, 1, 7);
        Assert.All(expected["Ehwi"], v => Assert.True(double.IsPositiveInfinity(v)));
        Assert.Equal(0, expected["Roc"][1]); Assert.Equal(0, expected["Roc"][2]);
        Check(wide, 1, MovingAvgType.EhlersHammingMovingAverage);
    }
    [Fact]
    public void DirectSelectedInputRetainsOriginalOpenPrices()
    {
        var prices = Enumerable.Range(0, 40).Select(i => (double)(i % 7)).ToArray();
        var original = prices.Select((_, i) => new Bar(DateTime.UnixEpoch, i % 3, 4, 0, 100, 1)).ToArray();
        var projected = original.Select((b, i) => new Bar(b.Time, b.Open, b.High, b.Low, prices[i], b.Volume)).ToArray();
        var expected = BuiltInFormulaReferences.HammingIndicatorOutputs(projected, 3, 7);
        var batch = Data(original); batch.SetCustomValues(prices.ToList()); batch.CalculateEhlersHammingWindowIndicator(length: 3);
        using var context = new ComputeContext();
        foreach (var key in expected.Keys)
        {
            Assert.Equal(expected[key], batch.OutputValues[key]);
            var data = Data(original); data.SetCustomValues(prices.ToList());
            using var output = IndicatorCompute.ComputeEhlersHammingWindowFast(data, context, 3, outputKey: Output(key));
            Assert.Equal(expected[key], output.ToArray());
        }
    }
    [Fact]
    public void InvalidFieldsDoNotAdvanceWindowOrPreviousFilteredValue()
    {
        foreach (var field in Enumerable.Range(0, 5)) foreach (var invalid in new[] { double.NaN, double.PositiveInfinity, double.NegativeInfinity }) foreach (var final in new[] { false, true })
        {
            using var state = new EhlersHammingWindowIndicatorState(); using var control = new EhlersHammingWindowIndicatorState();
            var seed = Native(Candle(2)); state.Update(seed, true, false); control.Update(seed, true, false);
            var v = new[] { 1d, 3, 0, 2, 1 }; v[field] = invalid;
            Assert.Throws<ArgumentOutOfRangeException>(() => state.Update(Native(new Bar(DateTime.UnixEpoch, v[0], v[1], v[2], v[3], v[4])), final, true));
            foreach (var bar in Enumerable.Range(0, 12).Select(i => Native(Candle(i % 3))))
                Assert.Equal(control.Update(bar, true, true).Value, state.Update(bar, true, true).Value);
        }
    }
    [Fact]
    public void PedestalArgumentRetainsTheExistingFixedAverageContract()
    {
        var bars = Enumerable.Range(0, 25).Select(i => Candle(i % 7)).ToArray();
        var expected = BuiltInFormulaReferences.HammingIndicatorOutputs(bars, 5, 7);
        foreach (var pedestal in new[] { -3d, 0, 3, 10, double.MaxValue })
        {
            var batch = Data(bars).CalculateEhlersHammingWindowIndicator(length: 5, pedestal: pedestal);
            foreach (var key in expected.Keys) Assert.Equal(expected[key], batch.OutputValues[key]);
            using var state = new EhlersHammingWindowIndicatorState(length: 5, pedestal: pedestal);
            for (var i = 0; i < bars.Length; i++)
            {
                var point = state.Update(Native(bars[i]), true, true);
                foreach (var key in expected.Keys) Assert.Equal(expected[key][i], point.Outputs![key]);
            }
        }
    }

}
