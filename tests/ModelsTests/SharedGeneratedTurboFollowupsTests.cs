using OoplesFinance.StockIndicators.Builder;
using OoplesFinance.StockIndicators.Indicators;
namespace OoplesFinance.StockIndicators.Tests.Unit.ModelsTests;

public sealed class SharedGeneratedTurboFollowupsTests
{
    private static MultiOutputIndicatorBase Create(int kind, int length) => kind switch
    {
        0 => new TurboTrigger(length), 1 => new TurboStochasticsFast(length, 7, 2),
        _ => new TurboStochasticsSlow(length, 7, 2)
    };
    public static IEnumerable<object[]> Cases => from kind in Enumerable.Range(0, 3) from length in new[] { int.MinValue, 0, 1, 2, 14, 32 } select new object[] { kind, length };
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
    [Theory, InlineData(0), InlineData(1), InlineData(2)]
    public async Task SourcesDuplicatesErrorsAndCancellationKeepContracts(int kind)
    {
        var root = Create(kind, 14); var selected = Create(kind, 14).Of(new Sma(2));
        Assert.False(ValuesBarExecution.SupportsOwned([selected])); var bars = BarsOf([1, 3, 3, 1, 2]);
        await Compare([selected], bars);
        IIndicator[] roots = [root, Create(kind, 3), root]; Assert.True(ValuesBarExecution.SupportsOwned(roots));
        await Compare(roots, bars);
        foreach (var invalid in new[] { double.NaN, double.PositiveInfinity, double.NegativeInfinity })
            await Compare([root], [new(default, 1, 2, 0, 1, invalid)]);
        var builder = new StockIndicatorBuilder().ConfigureSource(Bars.From(bars)).ConfigureIndicators(root);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => builder.BuildAsync(new CancellationToken(true)));
        Assert.Null(builder.LastExecution);
    }
    [Theory, InlineData(0), InlineData(1), InlineData(2)]
    public void ResetReplaysTheNumericalWindow(int kind)
    {
        var type = typeof(ValuesBarExecution).GetNestedType("GeneratedTurboFollowupState", System.Reflection.BindingFlags.NonPublic)!;
        using var disposable = (IDisposable)Activator.CreateInstance(type, System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic,
            null, [14, 7, 2, 40, kind], null)!;
        var state = (IMultiOutputState)disposable;
        double[] Run()
        {
            var values = new List<double>();
            foreach (var bar in BarsOf(Enumerable.Range(0, 40).Select(i => Math.Sin(i * .7)).ToArray()))
            {
                var outputs = new double[2]; state.Update(in bar, outputs); values.AddRange(outputs);
            }
            return values.ToArray();
        }
        var expected = Run(); state.Reset(); Bits(expected, Run());
    }
    [Theory, InlineData(0), InlineData(1), InlineData(2)]
    public void OutputSlotsRetainPrimary(int kind)
    {
        var root = Create(kind, 14);
        Assert.Equal(2, root.Outputs.Count); Assert.Same(root.Outputs[0], root.PrimaryOutput);
    }
    [Fact]
    public async Task DistinctPeriodsAndCustomAveragesKeepContracts()
    {
        await Compare([new TurboStochasticsFast(3, 7, int.MinValue), new TurboStochasticsSlow(4, 8, int.MaxValue)],
            BarsOf(Enumerable.Range(0, 65).Select(i => 5 + Math.Sin(i * .7)).ToArray()));
        IIndicator[] custom = [new TurboTrigger(3, new Wma()),
            new TurboStochasticsFast(3, 7, 2, new Ema()), new TurboStochasticsSlow(3, 7, 2, new Ema())];
        foreach (var root in custom)
        {
            Assert.False(ValuesBarExecution.SupportsOwned([root]));
            await Compare([root], BarsOf([1, 3, 3, 1, 2]));
        }
    }
    [Theory, InlineData(0), InlineData(1), InlineData(2)]
    public void MaximumPeriodsKeepIndependentPrefixValuesAndReset(int kind)
    {
        var bars = BarsOf([1, 3, 3, 1, 2]);
        var expected = kind == 0
            ? OoplesFinance.StockIndicators.Validation.BuiltInFormulaReferences.TurboTriggerOutputs(bars, int.MaxValue, 2, 1)
            : OoplesFinance.StockIndicators.Validation.BuiltInFormulaReferences.TurboStochasticsOutputs(bars,
                kind == 1 ? (IBuiltInIndicator)new TurboStochasticsFast(int.MaxValue, int.MaxValue, int.MaxValue)
                    : new TurboStochasticsSlow(int.MaxValue, int.MaxValue, int.MaxValue));
        var type = typeof(ValuesBarExecution).GetNestedType("GeneratedTurboFollowupState", System.Reflection.BindingFlags.NonPublic)!;
        using var disposable = (IDisposable)Activator.CreateInstance(type, System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic,
            null, [int.MaxValue, int.MaxValue, int.MaxValue, bars.Length, kind], null)!;
        var state = (IMultiOutputState)disposable;
        for (var repeat = 0; repeat < 2; repeat++)
        {
            for (var i = 0; i < bars.Length; i++)
            {
                var outputs = new double[2]; state.Update(in bars[i], outputs);
                Bits([expected[kind == 0 ? "BullLine" : "Tsf"][i], expected[kind == 0 ? "Trigger" : "Signal"][i]], outputs);
            }
            state.Reset();
        }
    }
    [Fact]
    public async Task DeprecatedTriggerMultiplierRetainsLegacyBehavior()
    {
        var factors = new[] { -1d, 0, double.MaxValue, double.NaN, double.PositiveInfinity };
        var bars = BarsOf([1, 3, 3, 1, 2]);
        await Compare([new TurboTrigger(3)], bars);
        await InertOptionCheck.RemovedSignatureMatchesCurrent(new TurboTrigger(3), [typeof(int), typeof(double)],
            factors.Select(factor => new object?[] { 3, factor }), bars);
        InertOptionCheck.OptionsAgree(OoplesFinance.StockIndicators.Enums.IndicatorName.TurboTrigger,
            factors.Select(factor => (OoplesFinance.StockIndicators.Builder.Specs.IIndicatorSpecOptions)new OoplesFinance.StockIndicators.Builder.Specs.TurboTriggerSpecOptions(3, factor)).ToArray(), bars);
    }
    private static Bar[] BarsOf(double[] prices) => prices.Select(v => new Bar(default, v / 2, Math.Abs(v) + 1, -Math.Abs(v) - 2, v, 1)).ToArray();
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
