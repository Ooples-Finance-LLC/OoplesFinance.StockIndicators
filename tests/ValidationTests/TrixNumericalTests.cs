using OoplesFinance.StockIndicators.Builder;
using OoplesFinance.StockIndicators.Builder.Compute;
using OoplesFinance.StockIndicators.Builder.Specs;
using OoplesFinance.StockIndicators.Indicators;
using OoplesFinance.StockIndicators.Streaming;
using OoplesFinance.StockIndicators.Validation;

namespace OoplesFinance.StockIndicators.Tests.Unit.ValidationTests;

public sealed class TrixNumericalTests
{
    private static Bar[] BarsOf(double[] prices) => prices.Select((p, i) => new Bar(DateTime.UnixEpoch.AddMinutes(i), p, p, p, p, 1)).ToArray();
    private static StockData Data(Bar[] bars) => new(bars.Select(b => b.Open), bars.Select(b => b.High), bars.Select(b => b.Low), bars.Select(b => b.Close), bars.Select(b => b.Volume), bars.Select(b => b.Time));
    private static OhlcvBar Native(Bar b) => new("SUM", BarTimeframe.Minutes(1), b.Time, b.Time, b.Open, b.High, b.Low, b.Close, b.Volume, true);

    [Fact]
    public void TripleSmoothingPreservesSignedPercentageChangesAndRecovery()
    {
        foreach (var prices in new[] {
            new[] { 2d, 5, 5, 3, 8, -3, 1, -5, 0, 0 },
            new[] { double.MaxValue, double.MaxValue, -double.MaxValue, 0, 0, 0 },
            new[] { double.Epsilon, double.Epsilon, -double.Epsilon, 3 * double.Epsilon, 0, 0 } })
        foreach (var length in new[] { 1, 2, 3, 7 })
        {
            var bars = BarsOf(prices);
            IBuiltInIndicator indicator = new Trix(length);
            var expected = BuiltInFormulaReferences.TrixOutputs(bars, indicator)["Trix"];
            Assert.Equal(expected, Data(bars).CalculateTrix(length: length).CustomValuesList);
            var core = new double[bars.Length];
            OoplesFinance.StockIndicators.Core.OscillatorCore.Trix(prices, core, length); Assert.Equal(expected, core);
            foreach (IBuiltInIndicator alias in new IBuiltInIndicator[] { indicator })
            {
                var selected = Data(BarsOf(prices.Select(_ => 42d).ToArray())); selected.CustomValuesList = prices.ToList();
                using var context = new ComputeContext();
                using var actual = IndicatorCompute.ComputeArm(selected, new IndicatorSpec(alias.BatchName, alias.CreateOptions(), IndicatorOutput.Trix), context);
                Assert.NotNull(actual); Assert.Equal(expected, actual.Value.ToArray());
            }
            using var state = new TrixState(length);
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
        Assert.Equal(new[] { 0d, 100, 100 }, Data(BarsOf(new[] { 1d, 2, 4 })).CalculateTrix(length: 1).CustomValuesList);
        Assert.Equal(new[] { 0d, 50, 200 }, Data(BarsOf(new[] { -2d, -1, 1 })).CalculateTrix(length: 1).CustomValuesList);
        Assert.Equal(new[] { 0d, -200, 100, 0 }, Data(BarsOf(new[] { double.MaxValue, -double.MaxValue, 0, double.MaxValue })).CalculateTrix(length: 1).CustomValuesList);
        var overflow = Data(BarsOf(new[] { double.Epsilon, double.MaxValue, 0, 0 })).CalculateTrix(length: 1).CustomValuesList;
        Assert.True(double.IsPositiveInfinity(overflow[1])); Assert.Equal(-100, overflow[2]); Assert.Equal(0, overflow[3]);
        var empty = Array.Empty<double>();
        OoplesFinance.StockIndicators.Core.OscillatorCore.Trix(empty, empty);
    }

    private sealed class ConstantAverage(double value) : IndicatorBase, IMovingAverage
    {
        protected internal override object? CreateState() => new State(value);
        private sealed class State(double value) : IIndicatorState { public void Reset() { } public double Update(in Bar bar) => value; }
    }
    [Fact]
    public async Task CustomerAveragesConsumeAllFourStagesInOrder()
    {
        var bars = BarsOf(new[] { 1d, 2, 4, 8 });
        var indicator = new Trix(3, new ConstantAverage(2), new ConstantAverage(4), new ConstantAverage(8), new ConstantAverage(7));
        using var run = await new StockIndicatorBuilder().ConfigureSource(Bars.From(bars)).ConfigureIndicators(indicator).BuildAsync();
        Assert.All(run[indicator].ToArray(), value => Assert.Equal(0, value));
        var callbacks = new Func<IReadOnlyList<double>, int, IReadOnlyList<double>>[] {
            (values, period) => { Assert.Equal(3, period); Assert.Equal(bars.Select(b => b.Close), values); return values.Select(_ => 2d).ToArray(); },
            (values, period) => { Assert.Equal(3, period); Assert.All(values, v => Assert.Equal(2, v)); return values.Select(_ => 4d).ToArray(); },
            (values, period) => { Assert.Equal(3, period); Assert.All(values, v => Assert.Equal(4, v)); return values.Select(_ => 8d).ToArray(); },
            (values, period) => { Assert.Equal(9, period); Assert.All(values, v => Assert.Equal(0, v)); return values.Select(_ => 7d).ToArray(); } };
        using var armed = ComponentAverage.Arm(callbacks); using var context = new ComputeContext();
        using var actual = IndicatorCompute.ComputeTrixFast(Data(bars), context, 3);
        Assert.Equal(4, ComponentAverage.Substitutions); Assert.All(actual.Span.ToArray(), value => Assert.Equal(0, value));
    }

    [Fact]
    public void InvalidFieldsNeverAdvanceAnyState()
    {
        foreach (var field in Enumerable.Range(0, 5))
        foreach (var invalid in new[] { double.NaN, double.PositiveInfinity, double.NegativeInfinity })
        foreach (var final in new[] { false, true })
        {
            using var state = new TrixState(3); using var control = new TrixState(3);
            foreach (var bar in BarsOf(new[] { 1d, 3, 2 })) { state.Update(Native(bar), true, true); control.Update(Native(bar), true, true); }
            var values = new[] { 2d, 4, 1, 2, 1 }; values[field] = invalid;
            var bad = new OhlcvBar("SUM", BarTimeframe.Minutes(1), DateTime.UnixEpoch, DateTime.UnixEpoch, values[0], values[1], values[2], values[3], values[4], true);
            Assert.Throws<ArgumentOutOfRangeException>(() => state.Update(bad, final, true));
            var good = Native(BarsOf(new[] { 4d })[0]); Assert.Equal(control.Update(good, true, true).Value, state.Update(good, true, true).Value);
        }
    }

    internal static readonly HashSet<string> Families = new(StringComparer.Ordinal) { "Trix" };
    public static IEnumerable<object[]> Cases => IndicatorValidationDiscovery.Discover(new[] { typeof(IIndicator).Assembly })
        .Where(c => Families.Contains(c.IndicatorType.Name)).Select(c => new object[] { c });
    public static IEnumerable<object[]> Routes => Cases.SelectMany(c => new[] { "batch", "fast", "arm", "native", "streaming" }.Select(route => new object[] { c[0], route }));
    [Theory, MemberData(nameof(Routes))]
    public void AllRoutesMatchIndependentFormulasIncludingPreviewAndReset(IndicatorValidationCase testCase, string route) =>
        new OrdinalFamilyNumericalTests().CheckRoutes(testCase, route, bars => BuiltInFormulaReferences.TrixOutputs(bars, (IBuiltInIndicator)testCase.Factory()), IndicatorErrorBudget.Exact);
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
