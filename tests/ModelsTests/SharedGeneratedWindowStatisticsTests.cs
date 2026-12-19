using OoplesFinance.StockIndicators.Builder;
using OoplesFinance.StockIndicators.Indicators;
namespace OoplesFinance.StockIndicators.Tests.Unit.ModelsTests;

public sealed class SharedGeneratedWindowStatisticsTests
{
    private static IndicatorBase Create(int kind, int length) => kind switch
    { 0 => new Skewness(length), 1 => new PercentRank(length), 2 => new MedianValue(length), _ => new MedianMa(length) };
    public static IEnumerable<object[]> Cases => from kind in new[] { 0, 1, 2, 3 }
        from length in new[] { int.MinValue, 0, 1, 2, 14, 65, 1024 } select new object[] { kind, length };
    [Theory, MemberData(nameof(Cases))]
    public async Task PeriodsKeepBitsErrorsAndOwnership(int kind, int length)
    {
        var root = Create(kind, length); Assert.True(ValuesBarExecution.SupportsOwned([root]));
        foreach (var prices in new double[][] { [], [1], [-0d, 0, double.Epsilon, -double.Epsilon],
            [double.MaxValue, -double.MaxValue, double.MaxValue, 0, 1, 2, -1],
            [1, Math.BitIncrement(1), Math.BitDecrement(1), 2, 4, 1],
            Enumerable.Range(0, 65).Select(i => Math.Sin(i * .7)).ToArray() })
            await Compare([root], BarsOf(prices));
    }
    [Theory] [InlineData(0)] [InlineData(1)] [InlineData(2)] [InlineData(3)]
    public async Task SourcesDuplicatesErrorsAndCancellationKeepContracts(int kind)
    {
        var root = Create(kind, 2); var selected = Create(kind, 2).Of(new Sma(2));
        Assert.False(ValuesBarExecution.SupportsOwned([selected])); var bars = BarsOf([1, 3, 3, 1, 2]);
        await Compare([selected], bars);
        IIndicator[] roots = [root, Create((kind + 1) % 4, 2), root]; Assert.True(ValuesBarExecution.SupportsOwned(roots));
        await Compare(roots, bars);
        foreach (var invalid in new[] { double.NaN, double.PositiveInfinity, double.NegativeInfinity })
            await Compare([root], [new(default, 1, 2, 0, 1, invalid)]);
        var builder = new StockIndicatorBuilder().ConfigureSource(Bars.From(bars)).ConfigureIndicators(root);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => builder.BuildAsync(new CancellationToken(true)));
        Assert.Null(builder.LastExecution);
    }
    [Theory] [InlineData(0)] [InlineData(1)] [InlineData(2)] [InlineData(3)]
    public void ResetReplaysTheNumericalWindow(int kind)
    {
        var type = typeof(ValuesBarExecution).GetNestedType("GeneratedWindowStatisticsState", System.Reflection.BindingFlags.NonPublic)!;
        using var disposable = (IDisposable)Activator.CreateInstance(type, System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic, null, [2, 5, kind], null)!;
        var state = (IIndicatorState)disposable;
        double[] Run() => BarsOf([1, 3, 3, 1, 2]).Select(bar => state.Update(in bar)).ToArray();
        var expected = Run(); state.Reset(); Bits(expected, Run());
    }
    [Theory] [InlineData(0)] [InlineData(1)] [InlineData(2)] [InlineData(3)]
    public async Task MaximumPeriodUsesBoundedPrefixStorage(int kind)
    {
        var root = Create(kind, int.MaxValue);
        double[] expected = kind <= 1 ? [0, 0, 0] : [1, 3, -2];
        foreach (var history in Enum.GetValues<IndicatorHistoryMode>())
        {
            using var run = await new StockIndicatorBuilder().ConfigureSource(Bars.From(BarsOf([1, 3, -2]))).ConfigureIndicators(root).ConfigureHistory(history).BuildAsync();
            Bits(expected, run[root.Value].ToArray());
        }
    }
    [Fact]
    public void LiveMedianStateGrowsWithTheBarsItSees()
    {
        // The live state used to allocate its whole window up front, so MedianValue(int.MaxValue) failed before
        // reading a bar. It holds what it has seen, and at small lengths the medians are unchanged.
        static double[] Run(int length, double[] prices)
        {
            using var state = new OoplesFinance.StockIndicators.Streaming.MedianValueState(length);
            return prices.Select((price, i) => state.Update(new OoplesFinance.StockIndicators.Streaming.OhlcvBar("T",
                OoplesFinance.StockIndicators.Streaming.BarTimeframe.Minutes(1), DateTime.UnixEpoch.AddMinutes(i),
                DateTime.UnixEpoch.AddMinutes(i), price, price, price, price, 1, true),
                isFinal: true, includeOutputs: false).Value).ToArray();
        }

        Bits([1, 3, -2], Run(int.MaxValue, [1, 3, -2]));
        Bits([1, 3, 1, 1, 1, 2], Run(3, [1, 3, -2, 1, 2, 4]));
        Bits([1, 2, 0.5, -0.5, 1.5], Run(2, [1, 3, -2, 1, 2]));
        Bits([5, 5, 7], Run(1, [5, 5, 7]));
    }
    [Fact]
    public void LiveMedianPreviewsDoNotCommitAndResetForgetsTheWindow()
    {
        using var state = new OoplesFinance.StockIndicators.Streaming.MedianValueState(3);
        double Step(int i, double price, bool isFinal) => state.Update(new OoplesFinance.StockIndicators.Streaming.OhlcvBar("T",
            OoplesFinance.StockIndicators.Streaming.BarTimeframe.Minutes(1), DateTime.UnixEpoch.AddMinutes(i),
            DateTime.UnixEpoch.AddMinutes(i), price, price, price, price, 1, isFinal), isFinal, includeOutputs: false).Value;

        // Repeated previews of a forming bar never enter the window, so the committed run matches
        // LiveMedianStateGrowsWithTheBarsItSees: medians 1, 3, 1, 1 over 1, 3, -2, 1.
        var committed = new List<double>();
        double[] prices = [1, 3, -2, 1];
        for (var i = 0; i < prices.Length; i++)
        {
            Step(i, 100, false); Step(i, -100, false);
            committed.Add(Step(i, prices[i], true));
        }
        Bits([1, 3, 1, 1], committed.ToArray());

        state.Reset();
        Bits([5, 7], new[] { Step(10, 5, true), Step(11, 7, true) });
    }
    [Fact]
    public async Task RankUsesStrictPriorWindowAndWaitsForItsLag()
    {
        var rank = new PercentRank(2);
        using var run = await new StockIndicatorBuilder().ConfigureSource(Bars.From(BarsOf([1, 1, 1, 2, 1, 0]))).ConfigureIndicators(rank).BuildAsync();
        Bits([0, 0, 0, 100, 0, 0], run[rank.Value].ToArray());
    }
    [Fact]
    public async Task MedianAliasesKeepOwnPriceWarmupAndExactEvenMean()
    {
        IIndicator[] roots = [new MedianValue(2), new MedianMa(2)];
        var bars = BarsOf([double.MaxValue, double.MaxValue, -double.MaxValue]);
        using var run = await new StockIndicatorBuilder().ConfigureSource(Bars.From(bars)).ConfigureIndicators(roots).BuildAsync();
        foreach (var root in roots) Bits([double.MaxValue, double.MaxValue, 0], run[root.Outputs[0]].ToArray());
    }
    private static Bar[] BarsOf(double[] prices) => prices.Select(v => new Bar(default, v / 2, Math.Abs(v), -Math.Abs(v), v, 1)).ToArray();
    private static async Task Compare(IIndicator[] roots, Bar[] bars)
    {
        foreach (var history in Enum.GetValues<IndicatorHistoryMode>())
        {
            StockIndicatorBuilder Builder() => new StockIndicatorBuilder().ConfigureSource(Bars.From(bars))
                .ConfigureIndicators(roots).ConfigureHistory(history);
            IIndicatorRun? expected = null;
            try
            {
                var expectedError = await Record.ExceptionAsync(async () => expected = await Builder().ConfigureBehavior(_ => { }).BuildAsync());
                var builder = Builder();
                for (var repeat = 0; repeat < 2; repeat++)
                {
                    IIndicatorRun? actual = null;
                    try
                    {
                        var actualError = await Record.ExceptionAsync(async () => actual = await builder.BuildAsync());
                        Assert.Equal(expectedError?.GetType(), actualError?.GetType());
                        Assert.Equal(expectedError?.Message, actualError?.Message);
                        if (expectedError is not null) { Assert.Null(builder.LastExecution); continue; }
                        Assert.NotNull(expected); Assert.NotNull(actual);
                        if (history == IndicatorHistoryMode.Full && ValuesBarExecution.SupportsOwned(roots))
                            Assert.False(((IndicatorRun)actual).HasLegacyRuntime);
                        foreach (var root in roots) foreach (var output in root.Outputs)
                            Bits(expected[output].ToArray(), actual[output].ToArray());
                        if (bars.Length > 0)
                        {
                            Assert.Equal(expected.Latest.Bar, actual.Latest.Bar);
                            Assert.Equal(expected.Latest.IsWarmedUp, actual.Latest.IsWarmedUp);
                        }
                        actual.Dispose();
                        foreach (var root in roots) foreach (var output in root.Outputs)
                            Assert.Equal(bars.Length, expected[output].ToArray().Length);
                    }
                    finally { actual?.Dispose(); }
                }
            }
            finally { expected?.Dispose(); }
        }
    }
    private static void Bits(double[] expected, double[] actual) =>
        Assert.Equal(expected.Select(BitConverter.DoubleToInt64Bits), actual.Select(BitConverter.DoubleToInt64Bits));
}
