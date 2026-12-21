using OoplesFinance.StockIndicators.Helpers;
using OoplesFinance.StockIndicators.Builder.Compute;
namespace OoplesFinance.StockIndicators.Tests.Unit.ValidationTests;
public sealed class CompositeStageParityTests
{
    [Fact]
    public void SuppliedAveragesKeepTheQuadraticStageExactWhenItsMomentsOverflow()
    {
        // The built-in averages take one exact window, so only supplied averages reach the separate quadratic stage.
        // Through (0,0), (1,0), (2,6u) the parabola is 3u*x*(x-1), which reads 6u at x=2 when every mean is zero.
        // The straight line ends at (5*6u)/6 = 5u, and a zero signal leaves the histogram at 6u-5u = u.
        // At u=2^1020 the moments of that fit exceed binary64 although every published value is finite.
        var unit = Math.ScaleB(1d, 1020); var values = new[] { 0d, 0, 6 * unit };
        var data = new StockData(values, values, values, values, values.Select(_ => 1d), values.Select((_, i) => DateTime.UnixEpoch.AddMinutes(i)));
        Func<IReadOnlyList<double>, int, IReadOnlyList<double>> zero = (series, _) => new double[series.Count];
        using var context = new ComputeContext(); using var armed = ComponentAverage.Arm(new[] { zero, zero, zero, zero });
        using var actual = IndicatorCompute.ComputeLinearQuadraticConvergenceDivergenceOscillatorFast(data, context, 3, 2);
        Assert.Equal(new[] { 0d, 0, unit }, actual.ToArray()); Assert.Equal(4, ComponentAverage.Substitutions);
    }
    [Theory]
    [InlineData(MovingAvgType.SimpleMovingAverage)]
    [InlineData(MovingAvgType.WeightedMovingAverage)]
    [InlineData(MovingAvgType.ExponentialMovingAverage)]
    [InlineData(MovingAvgType.WildersSmoothingMethod)]
    public void FastCompositesRetainTheirComponentsStageRounding(MovingAvgType kind)
    {
        var values = Enumerable.Range(0, 90).Select(i => 100 + Math.Sin(i * .31) * 7 + (i % 5) * .1).ToArray();
        StockData Data(bool selected)
        {
            var prices = selected ? values.Select(v => v + 30).ToArray() : values;
            var data = new StockData(prices, prices.Select(v => v + 2), prices.Select(v => v - 1), prices, prices.Select(_ => 1d), prices.Select((_, i) => DateTime.UnixEpoch.AddMinutes(i)));
            if (selected) data.SetCustomValues(values.ToList()); return data;
        }
        foreach (var selected in new[] { false, true }) foreach (var length in new[] { 3, 7, 34 })
        {
            using var context = new ComputeContext();
            var quadratic = Data(selected).CalculateLinearQuadraticConvergenceDivergenceOscillator(kind, length, 4).OutputValues["Lqcdo"];
            using var actualQuadratic = IndicatorCompute.ComputeLinearQuadraticConvergenceDivergenceOscillatorFast(Data(selected), context, length, 4, kind);
            Assert.Equal(quadratic, actualQuadratic.ToArray());
            var dynamic = Data(selected).CalculateTradersDynamicIndex(kind, length, 9, 2, 4).OutputValues;
            foreach (var series in new[] { IndicatorCompute.TradersDynamicSeries.UpperBand, IndicatorCompute.TradersDynamicSeries.MiddleBand, IndicatorCompute.TradersDynamicSeries.LowerBand })
            {
                using var actual = IndicatorCompute.ComputeTradersDynamicIndexFast(Data(selected), context, length, 2, kind, 9, 4, series);
                Assert.Equal(dynamic[series.ToString()], actual.ToArray());
            }
        }
    }
}
