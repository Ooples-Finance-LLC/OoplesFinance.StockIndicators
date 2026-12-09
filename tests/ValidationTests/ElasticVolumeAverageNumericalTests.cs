using OoplesFinance.StockIndicators.Builder;
using OoplesFinance.StockIndicators.Builder.Compute;
using OoplesFinance.StockIndicators.Builder.Specs;
using OoplesFinance.StockIndicators.Helpers;
using OoplesFinance.StockIndicators.Indicators;
using OoplesFinance.StockIndicators.Streaming;
using OoplesFinance.StockIndicators.Validation;

namespace OoplesFinance.StockIndicators.Tests.Unit.ValidationTests;

public sealed class ElasticVolumeAverageNumericalTests
{
    private static Bar[] BarsOf(double[] prices) => prices.Select((p, i) => new Bar(DateTime.UnixEpoch.AddMinutes(i), p, p, p, p, 1)).ToArray();
    private static StockData Data(Bar[] bars) => new(bars.Select(b => b.Open), bars.Select(b => b.High), bars.Select(b => b.Low), bars.Select(b => b.Close), bars.Select(b => b.Volume), bars.Select(b => b.Time));
    private static OhlcvBar Native(Bar b) => new("GD", BarTimeframe.Minutes(1), b.Time, b.Time, b.Open, b.High, b.Low, b.Close, b.Volume, true);

    [Fact]
    public void CascadesPreserveStagesCancellationPreviewAndReset()
    {
        foreach (var length in new[] { 1, 2, 3, 5, 7, 1063 })
        foreach (var prices in new[] { Array.Empty<double>(), new[] { 2d, 5, 0, 3, 8, -3, 1, -5, 0, 0, 0 },
            new[] { double.MaxValue, -double.MaxValue, double.MaxValue / 2, 0, 0, 0 },
            new[] { double.Epsilon, 0d, -double.Epsilon, 3 * double.Epsilon, 0, 0 },
            Enumerable.Repeat(double.MaxValue, 10).ToArray(), Enumerable.Range(0, 90).Select(i => (double)(i % 11 - 5)).ToArray() })
        {
            var bars = BarsOf(prices); IBuiltInIndicator indicator = new ElasticVolumeWeightedMovingAverageV1(length);
            var expected = BuiltInFormulaReferences.ElasticVolumeAverageOutputs(bars, new ElasticVolumeWeightedMovingAverageV1(length)).Values.Single();
            var batch = Data(bars).CalculateElasticVolumeWeightedMovingAverageV1(length: length);
            Assert.Equal(expected, batch.CustomValuesList);
            var core = new double[bars.Length];
            OoplesFinance.StockIndicators.Core.MovingAverageCore.ElasticVolumeWeightedMovingAverageV1(prices, bars.Select(b => b.Volume).ToArray(), core, length, 20);
            Assert.Equal(expected, core);
            Assert.Equal(expected, CalculationsHelper.GetMovingAverageList(Data(bars), MovingAvgType.ElasticVolumeWeightedMovingAverageV1, length, prices.ToList()));
            var selected = Data(BarsOf(prices.Select(_ => 42d).ToArray())); selected.CustomValuesList = prices.ToList();
            using var context = new ComputeContext();
            using var actual = IndicatorCompute.ComputeArm(selected, new IndicatorSpec(indicator.BatchName, indicator.CreateOptions(), IndicatorOutput.Evwma), context);
            Assert.NotNull(actual); Assert.Equal(expected, actual.Value.ToArray());
            IStreamingIndicatorState state = new ElasticVolumeWeightedMovingAverageV1State(length: length);
            using var lifetime = (IDisposable)state;
            for (var replay = 0; replay < 2; replay++)
            {
                state.Update(Native(BarsOf(new[] { double.MaxValue })[0]), true, true); state.Reset();
                for (var i = 0; i < bars.Length; i++)
                {
                    state.Update(Native(BarsOf(new[] { -double.MaxValue })[0]), false, true);
                    foreach (var final in new[] { false, false, true }) Assert.Equal(expected[i], state.Update(Native(bars[i]), final, true).Value);
                }
            }
        }
    }

    [Fact]
    public void VolumeExtremesZeroAndSignedCancellationPreserveTheRecurrence()
    {
        var prices = new[] { double.MaxValue, -double.MaxValue, double.MaxValue / 2, 0, 3d, -2, 0, 0 };
        foreach (var volumes in new[] { new[] { double.MaxValue, double.MaxValue, double.Epsilon, 0d, 1, 2, 0, 0 },
            new[] { 0d, 0, 1, 0, 0, 1, 0, 0 }, new[] { 2d, -1, 2, -2, 1, 0, 0, 3 } })
        foreach (var length in new[] { 1, 2, 3, 7 })
        {
            var bars = prices.Select((p, i) => new Bar(DateTime.UnixEpoch.AddMinutes(i), p, p, p, p, volumes[i])).ToArray();
            var expected = BuiltInFormulaReferences.ElasticVolumeAverageOutputs(bars, new ElasticVolumeWeightedMovingAverageV1(length)).Values.Single();
            Assert.Equal(expected, Data(bars).CalculateElasticVolumeWeightedMovingAverageV1(length: length).CustomValuesList);
            using var state = new ElasticVolumeWeightedMovingAverageV1State(length: length);
            for (var replay = 0; replay < 2; replay++)
            {
                state.Reset();
                for (var i = 0; i < bars.Length; i++)
                {
                    state.Update(Native(BarsOf(new[] { 12d })[0]), false, true);
                    Assert.Equal(expected[i], state.Update(Native(bars[i]), false, true).Value);
                    Assert.Equal(expected[i], state.Update(Native(bars[i]), true, true).Value);
                }
            }
        }

    }

    [Fact]
    public void CustomerAverageReceivesVolumeAndBatchOnlyAveragesRemainUsable()
    {
        var bars = new[] { new Bar(DateTime.UnixEpoch, 1, 1, 1, 1, 2), new Bar(DateTime.UnixEpoch.AddMinutes(1), 5, 5, 5, 5, 4) };
        foreach (var batch in new[] { false, true })
        {
            using var armed = ComponentAverage.Arm((values, period) => { Assert.Equal(3, period); Assert.Equal(new[] { 2d, 4 }, values); return new[] { 2d, 2 }; });
            using var context = new ComputeContext();
            if (batch) Assert.Equal(new[] { 1d, 1.4 }, Data(bars).CalculateElasticVolumeWeightedMovingAverageV1(length: 3).CustomValuesList);
            else { using var actual = IndicatorCompute.ComputeElasticVolumeWeightedMovingAverageV1Fast(Data(bars), context, 3); Assert.Equal(new[] { 1d, 1.4 }, actual.Span.ToArray()); }
            Assert.Equal(1, ComponentAverage.Substitutions);
        }
        var expected = Data(bars).CalculateElasticVolumeWeightedMovingAverageV1(MovingAvgType.DampedSineWaveWeightedFilter, 3).CustomValuesList;
        using var fallbackContext = new ComputeContext();
        using var fallback = IndicatorCompute.ComputeElasticVolumeWeightedMovingAverageV1Fast(Data(bars), fallbackContext, 3, MovingAvgType.DampedSineWaveWeightedFilter);
        Assert.Equal(expected, fallback.Span.ToArray());
    }

    [Fact]
    public void FiniteMultipliersRetainTheExactUpdateAndInvalidMultipliersAreRejected()
    {
        var bars = BarsOf(new[] { 1d, -3, 7, 2, -1 });
        foreach (var multiplier in new[] { 0d, -1, double.Epsilon, double.MaxValue, .1, 2 })
        {
            var expected = BuiltInFormulaReferences.ElasticVolumeAverageOutputs(bars, new ElasticVolumeWeightedMovingAverageV1(2), multiplier).Values.Single();
            Assert.Equal(expected, Data(bars).CalculateElasticVolumeWeightedMovingAverageV1(length: 2, mult: multiplier).CustomValuesList);
            using var state = new ElasticVolumeWeightedMovingAverageV1State(length: 2, mult: multiplier);
            for (var i = 0; i < bars.Length; i++) Assert.Equal(expected[i], state.Update(Native(bars[i]), true, true).Value);
        }
        foreach (var invalid in new[] { double.NaN, double.PositiveInfinity, double.NegativeInfinity })
            Assert.Throws<ArgumentOutOfRangeException>(() => new ElasticVolumeWeightedMovingAverageV1State(mult: invalid));
    }

    [Fact]
    public void InvalidFieldsNeverAdvanceAnyState()
    {
        foreach (var field in Enumerable.Range(0, 5))
        foreach (var invalid in new[] { double.NaN, double.PositiveInfinity, double.NegativeInfinity })
        foreach (var final in new[] { false, true })
        {
            IStreamingIndicatorState state = new ElasticVolumeWeightedMovingAverageV1State(length: 3);
            IStreamingIndicatorState control = new ElasticVolumeWeightedMovingAverageV1State(length: 3);
            using var lifetime = (IDisposable)state; using var controlLifetime = (IDisposable)control;
            foreach (var bar in BarsOf(new[] { 1d, 3, 2 })) { state.Update(Native(bar), true, true); control.Update(Native(bar), true, true); }
            var values = new[] { 2d, 4, 1, 2, 1 }; values[field] = invalid;
            var bad = new OhlcvBar("BC", BarTimeframe.Minutes(1), DateTime.UnixEpoch, DateTime.UnixEpoch, values[0], values[1], values[2], values[3], values[4], true);
            Assert.Throws<ArgumentOutOfRangeException>(() => state.Update(bad, final, true));
            var good = Native(BarsOf(new[] { 4d })[0]); Assert.Equal(control.Update(good, true, true).Value, state.Update(good, true, true).Value);
        }
    }

    public static IEnumerable<object[]> Cases => IndicatorValidationDiscovery.Discover(new[] { typeof(IIndicator).Assembly })
        .Where(c => c.IndicatorType == typeof(ElasticVolumeWeightedMovingAverageV1)).Select(c => new object[] { c });
    public static IEnumerable<object[]> Routes => Cases.SelectMany(c => new[] { "batch", "fast", "arm", "native", "streaming" }.Select(route => new object[] { c[0], route }));
    [Theory, MemberData(nameof(Routes))]
    public void AllRoutesMatchIndependentFormulasIncludingPreviewAndReset(IndicatorValidationCase testCase, string route) =>
        new OrdinalFamilyNumericalTests().CheckRoutes(testCase, route, bars => BuiltInFormulaReferences.ElasticVolumeAverageOutputs(bars, (IBuiltInIndicator)testCase.Factory()), IndicatorErrorBudget.Exact);
    [Theory, MemberData(nameof(Cases))]
    public Task SelectedSourcePreservesTheFormulaAndOriginalCandleFields(IndicatorValidationCase testCase) =>
        new OrdinalFamilyNumericalTests().SelectedSourcePreservesTheFormulaAndOriginalCandleFields(testCase);
    [Theory, MemberData(nameof(Cases))]
    public void EveryPublishedOutputRejectsAnInjectedValueFault(IndicatorValidationCase testCase) =>
        new OrdinalFamilyNumericalTests().EveryPublishedOutputRejectsAnInjectedValueFault(testCase);
    [Theory, MemberData(nameof(Cases))]
    public Task PublicConfigurationsPassEveryNumericalClass(IndicatorValidationCase testCase) =>
        new OrdinalFamilyNumericalTests().PublicConfigurationsPassEveryNumericalClass(testCase);
}
