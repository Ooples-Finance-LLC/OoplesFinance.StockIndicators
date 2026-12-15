using OoplesFinance.StockIndicators.Builder.Signals;
using OoplesFinance.StockIndicators.Builder;
using OoplesFinance.StockIndicators.Indicators;

namespace OoplesFinance.StockIndicators.Tests.Unit.ModelsTests;

public sealed class SharedStateExecutionTests
{
    public static IEnumerable<object[]> Cases =>
        from family in Enumerable.Range(0, 5)
        from count in new[] { 0, 1, 41 }
        from composed in new[] { false, true }
        select new object[] { family, count, composed };

    private static IndicatorBase Create(int family) => family switch
    {
        0 => new FirstValueEma(7),
        1 => new RollingPriceSum(7),
        2 => new NormalizedConvolution(new[] { 1d, 2d, 3d }),
        3 => new WindowLinearRegression(7),
        _ => new WindowDispersion(7)
    };

    private static Bar[] Input(int count) => Enumerable.Range(0, count)
        .Select(i => new Bar(default, i + 2, i + 3, i, (i % 9 - 4) / 8d, 1)).ToArray();

    [Theory, MemberData(nameof(Cases))]
    public async Task ReviewedGraphsMatchLegacyBitsAndRetainOwnedSnapshots(int family, int count, bool composed)
    {
        var bars = Input(count);
        var indicator = Create(family);
        if (composed) indicator.Of(new FirstValueEma(3));
        StockIndicatorBuilder Builder() => new StockIndicatorBuilder().ConfigureSource(Bars.From(bars))
            .ConfigureIndicators(indicator);
        using var reference = await Builder().ConfigureBehavior(_ => { }).BuildAsync();
        var builder = Builder();
        var direct = await builder.BuildAsync();
        using var latest = await Builder().ConfigureHistory(IndicatorHistoryMode.LatestOnly).BuildAsync();
        Assert.True(((IndicatorRun)reference).HasLegacyRuntime);
        Assert.False(((IndicatorRun)direct).HasLegacyRuntime);
        foreach (var output in indicator.Outputs)
        {
            AssertBits(reference[output].ToArray(), direct[output].ToArray());
            AssertBits(reference[output].ToArray(), latest[output].ToArray());
        }
        direct.Dispose();
        Array.Clear(bars);
        foreach (var output in indicator.Outputs)
            AssertBits(reference[output].ToArray(), direct[output].ToArray());
        if (count != 0) Assert.Equal(Input(count)[count - 1], direct.Latest.Bar);
        // The lazy legacy bridge must use the owned bars, even after disposal.
        SeriesHandle price = default;
        using var legacy = builder.ConfigureIndicators(catalog => price = catalog.Price()).Build();
        legacy.Start();
        AssertBits(Input(count).Select(b => b.Close).ToArray(), legacy.GetSeries(price).ToArray());
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(31)]
    public async Task MixedScalarAndMultiOutputRootsPreserveIdentityAndReadiness(int count)
    {
        var bars = Input(count);
        var scalar = new FirstValueEma(7);
        var sameSettings = new FirstValueEma(7);
        var statistics = new WindowRegressionStatistics(7);
        IIndicator[] roots = [scalar, statistics, sameSettings, scalar, statistics];
        foreach (var history in Enum.GetValues<IndicatorHistoryMode>())
        {
            StockIndicatorBuilder Builder() => new StockIndicatorBuilder().ConfigureSource(Bars.From(bars))
                .ConfigureIndicators(roots).ConfigureHistory(history);
            using var expected = await Builder().ConfigureBehavior(_ => { }).BuildAsync();
            using var actual = await Builder().BuildAsync();
            foreach (var indicator in roots)
            foreach (var output in indicator.Outputs)
                AssertBits(expected[output].ToArray(), actual[output].ToArray());
            if (count != 0)
            {
                Assert.Equal(expected.Latest.IsWarmedUp, actual.Latest.IsWarmedUp);
                Assert.Equal(expected.Latest.Bar, actual.Latest.Bar);
            }
        }
    }

    [Fact]
    public async Task EveryLegacyConfigurationKeepsRuntime()
    {
        var configurations = new Action<StockIndicatorBuilder>[]
        {
            b => b.ConfigureBehavior(_ => { }), b => b.ConfigureIndicators(new Builder.IndicatorOptions()),
            b => b.ConfigureData(new DataOptions()), b => b.ConfigureSymbols(new SymbolOptions()),
            b => b.ConfigureBenchmarking()
        };
        foreach (var configure in configurations)
        {
            var builder = new StockIndicatorBuilder().ConfigureSource(Bars.From(Input(41)))
                .ConfigureIndicators(new RollingPriceSum(7));
            configure(builder);
            using var run = await builder.BuildAsync();
            Assert.True(((IndicatorRun)run).HasLegacyRuntime);
        }
    }

    // Signals, notifications, auto-trading and backtesting run on the v2 run itself (99e5192b4), so configuring
    // them is not a legacy configuration and must not pull the legacy runtime in.
    [Fact]
    public async Task RunNodeConfigurationsNeedNoRuntime()
    {
        // Each configuration adds a real node on the indicator, so the build has to wrap the run in a SignalRun; an
        // empty configuration would return the plain run and check nothing.
        var configurations = new Func<IIndicator, Action<StockIndicatorBuilder>>[]
        {
            sum => b => b.ConfigureSignals(Condition.When(sum).IsAbove(0)),
            sum => b => b.ConfigureNotifications(n => n.OnSignal(Condition.When(sum).IsAbove(0)).SendTo(new NullChannel())),
            sum => b => b.ConfigureAutoTrading(t => t.AddAdapter(new NullAdapter()).OnSignal(Condition.When(sum).IsAbove(0)).MarketBuy()),
            _ => b => b.ConfigureBacktesting(),
        };
        foreach (var configure in configurations)
        {
            var sum = new RollingPriceSum(7);
            var builder = new StockIndicatorBuilder().ConfigureSource(Bars.From(Input(41))).ConfigureIndicators(sum);
            configure(sum)(builder);
            using var run = await builder.BuildAsync();
            var signals = Assert.IsType<Builder.Signals.SignalRun>(run);
            Assert.False(((IndicatorRun)signals.Inner).HasLegacyRuntime);
        }
    }

    private sealed class NullChannel : Builder.Notifications.INotificationChannel
    {
        public Task NotifyAsync(Builder.Notifications.NotificationEvent notification, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;
    }

    private sealed class NullAdapter : Builder.Trading.IAutoTradeAdapter
    {
        public void Execute(Builder.Trading.TradeRequest request)
        {
            // Trades are not under test here; the adapter only makes the trading node real.
        }
    }

    [Fact]
    public async Task UnreviewedDependenciesAndCallbackIndicatorsKeepRuntime()
    {
        var calls = 0;
        var callback = new VariablePeriodClassicAverage(_ => { calls++; return 3; }, 2, 3);
        var external = new ExternalIndicator();
        foreach (var source in new IIndicator[] { callback, external, new Ema(3) })
        {
            var root = new RollingPriceSum(7);
            root.Of(source);
            using var run = await new StockIndicatorBuilder().ConfigureSource(Bars.From(Input(41)))
                .ConfigureIndicators(root).BuildAsync();
            Assert.True(((IndicatorRun)run).HasLegacyRuntime);
        }
        Assert.True(calls > 0);
    }

    [Fact]
    public async Task CancellationInvalidInputAndUnsupportedGpuInputsAreRejected()
    {
        StockIndicatorBuilder Builder(Bar[] bars) => new StockIndicatorBuilder()
            .ConfigureSource(Bars.From(bars)).ConfigureIndicators(new RollingPriceSum(7));
        var builder = Builder(Input(41));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => builder.BuildAsync(new CancellationToken(true)));
        Assert.Null(builder.LastExecution);
        // The original dyadic fixture is supported on GPU. Use an uncertified
        // price grid to check required-GPU rejection on every host instead.
        var unsupported = Input(41);
        unsupported[0] = new Bar(default, 2, 3, 0, .1, 1);
        builder = Builder(unsupported);
        await Assert.ThrowsAsync<NotSupportedException>(() => builder.ConfigureExecution(IndicatorExecutionBackend.Gpu).BuildAsync());
        Assert.Null(builder.LastExecution);
        var invalid = Input(41);
        invalid[3] = new Bar(default, double.NaN, 1, 1, 1, 1);
        var error = await Record.ExceptionAsync(() => Builder(invalid).BuildAsync());
        var legacyError = await Record.ExceptionAsync(() => Builder(invalid).ConfigureBehavior(_ => { }).BuildAsync());
        Assert.NotNull(error);
        Assert.Equal(legacyError!.GetType(), error.GetType());
        Assert.Equal(legacyError.Message, error.Message);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task ScalarOverflowPreservesInputAndRootFailureOrder(bool invalidTail, bool reverseRoots)
    {
        var bars = new[]
        {
            new Bar(default, 0, double.MaxValue, -double.MaxValue, double.MaxValue, 1),
            new Bar(default, 0, 1, -1, double.MaxValue, 1),
            new Bar(default, 0, 1, -1, 0, invalidTail ? double.NaN : 1)
        };
        IIndicator[] roots = [new RollingPriceSum(2), new TrueRange(1)];
        if (reverseRoots) Array.Reverse(roots);
        foreach (var history in Enum.GetValues<IndicatorHistoryMode>())
        {
            StockIndicatorBuilder Builder() => new StockIndicatorBuilder().ConfigureSource(Bars.From(bars))
                .ConfigureIndicators(roots).ConfigureHistory(history).ConfigureExecution(IndicatorExecutionBackend.Cpu);
            var expected = await Record.ExceptionAsync(() => Builder().ConfigureBehavior(_ => { }).BuildAsync());
            var builder = Builder();
            var actual = await Record.ExceptionAsync(() => builder.BuildAsync());
            Assert.NotNull(expected);
            Assert.NotNull(actual);
            Assert.Equal(expected.GetType(), actual.GetType());
            Assert.Equal(expected.Message, actual.Message);
            Assert.Null(builder.LastExecution);
            if (!invalidTail)
            {
                var outputError = Assert.IsType<Validation.IndicatorOutputException>(actual);
                Assert.Equal(roots[0].GetType(), outputError.IndicatorType);
                Assert.Equal(reverseRoots ? 0 : 1, outputError.BarIndex);
                Assert.Equal(0, outputError.OutputSlot);
            }
            else
                Assert.IsNotType<Validation.IndicatorOutputException>(actual);
        }
    }

    private static void AssertBits(double[] expected, double[] actual) => Assert.Equal(
        expected.Select(BitConverter.DoubleToInt64Bits), actual.Select(BitConverter.DoubleToInt64Bits));

    private sealed class ExternalIndicator : IndicatorBase
    {
        protected internal override object CreateState() => new State();
        private sealed class State : IIndicatorState
        {
            public double Update(in Bar bar) => bar.Close;
            public void Reset() { }
        }
    }
}
