using OoplesFinance.StockIndicators.Builder;
using OoplesFinance.StockIndicators.Builder.Backtest;
using OoplesFinance.StockIndicators.Builder.Notifications;
using OoplesFinance.StockIndicators.Builder.Signals;
using OoplesFinance.StockIndicators.Builder.Trading;
using OoplesFinance.StockIndicators.Indicators;

namespace OoplesFinance.StockIndicators.Tests.Unit.IntegrationTests;

/// <summary>
/// What a backtest on a run reports: the period it covers, live and in history alike, the options it is given,
/// the units of a stop, and the published definitions of drawdown, Sharpe and Sortino. Also what a signal run
/// owes concurrent callers and the channels it sends through.
/// </summary>
public sealed class SignalBacktestAccountingTests
{
    private static readonly DateTime Day0 = new(2024, 1, 1);

    private static Bar[] BarsOf(params double[] closes) => closes
        .Select((close, i) => new Bar(Day0.AddDays(i), close, close, close, close, 1000))
        .ToArray();

    private static BacktestOptions Units(int units, Action<BacktestOptions>? more = null)
    {
        var options = new BacktestOptions
        {
            InitialCapital = 100_000,
            PositionSizing = new PositionSizingOptions { Method = PositionSizingMethod.FixedUnits, FixedUnits = units }
        };
        more?.Invoke(options);
        return options;
    }

    private static async Task<IIndicatorRun> BacktestAsync(Bar[] bars, BacktestOptions options, ISignal buy, ISignal? sell = null)
    {
        var builder = new StockIndicatorBuilder().ConfigureSource(Bars.From(bars));
        builder = sell is null ? builder.ConfigureSignals(buy) : builder.ConfigureSignals(buy, sell);
        return await builder
            .ConfigureAutoTrading(t =>
            {
                var adapter = t.AddAdapter(new NullAdapter()).OnSignal(buy).MarketBuy();
                if (sell is not null) adapter.OnSignal(sell).MarketSell();
            })
            .ConfigureBacktesting(options)
            .BuildAsync();
    }

    [Fact]
    public async Task WarmupBarsAreNotTradedOrCounted()
    {
        var close = new Sma(1);
        var up = Condition.When(close).CrossesAbove(11);
        using var run = await BacktestAsync(BarsOf(10, 12, 15, 9, 7), Units(100, o => o.WarmupBars = 2), up);

        // The only cross is on bar 1, inside the two warm-up bars.
        Assert.Equal(1, Assert.Single(run.Signals).Index);
        Assert.Empty(run.Backtest.Trades);
        Assert.Equal(Day0.AddDays(2), run.Backtest.StartDate);
        Assert.Equal(3, run.Backtest.EquityCurve.Count);
    }

    [Fact]
    public async Task OpposingSignalsOnOneBarTradeOnce()
    {
        var close = new Sma(1);
        var buy = Condition.When(close).IsAbove(11);
        var sell = Condition.When(close).IsAbove(11.5);
        using var run = await BacktestAsync(BarsOf(10, 12, 13), Units(100), buy, sell);

        // Both fire on bar 1. The default interval of one bar lets the first act and not the second, which
        // used to close the long it had just opened and go short on the same close.
        Assert.Equal(2, run.Signals.Count);
        var trade = Assert.Single(run.Backtest.Trades);
        Assert.Equal(1, trade.Direction);
        Assert.Equal(TradeExitReason.EndOfBacktest, trade.ExitReason);
    }

    [Fact]
    public async Task TradesAreAtLeastTheMinimumIntervalApart()
    {
        var close = new Sma(1);
        var up = Condition.When(close).CrossesAbove(11);
        var down = Condition.When(close).CrossesBelow(11);
        using var run = await BacktestAsync(BarsOf(10, 12, 10, 12, 10, 12), Units(100, o => o.MinTradingInterval = 3), up, down);

        // Up fires on bars 1, 3 and 5, down on 2 and 4. Long on 1; the sell on 2 is one bar later and refused;
        // the sell on 4 is three bars later and reverses; the buy on 5 is refused; the end closes the short.
        var trades = run.Backtest.Trades;
        Assert.Equal(new[] { 1, -1 }, trades.Select(trade => trade.Direction));
        Assert.Equal(new[] { Day0.AddDays(1), Day0.AddDays(4) }, trades.Select(trade => trade.EntryTime));
        Assert.Equal(new[] { Day0.AddDays(4), Day0.AddDays(5) }, trades.Select(trade => trade.ExitTime));
    }

    [Fact]
    public async Task TheCurveEndsOnTheCapitalReportedAfterTheLastFill()
    {
        var close = new Sma(1);
        var up = Condition.When(close).CrossesAbove(11);
        using var run = await BacktestAsync(BarsOf(10, 12, 15), Units(100, o =>
        {
            o.FeeModel = FeeModel.Fixed;
            o.FixedFee = 1;
        }), up);

        var results = run.Backtest;
        // Long 100 at 12, closed at 15 when the history ends: +300 less two $1 fees.
        Assert.Equal(100_000d + 300 - 2, results.FinalCapital);
        Assert.Equal(results.FinalCapital, results.EquityCurve[results.EquityCurve.Count - 1].Equity);
        Assert.Equal(3, results.EquityCurve.Count);
    }

    [Fact]
    public async Task ALiveBacktestCountsTheOpenPositionAndClosesItAtTheEndDate()
    {
        var close = new Sma(1);
        var up = Condition.When(close).CrossesAbove(11);
        var source = Bars.Live();
        using var run = await new StockIndicatorBuilder().ConfigureSource(source).ConfigureSignals(up)
            .ConfigureAutoTrading(t => t.AddAdapter(new NullAdapter()).OnSignal(up).MarketBuy())
            .ConfigureBacktesting(Units(100, o => o.EndDate = Day0.AddDays(2))).BuildAsync();
        foreach (var bar in BarsOf(10, 12, 15, 20)) source.Publish(bar);

        var finalCapital = new List<double>();
        var seen = 0;
        await foreach (var _ in run)
        {
            finalCapital.Add(run.Backtest.FinalCapital);
            if (++seen == 4) break;
        }

        // Long 100 at 12: worth +300 at 15 while still open. The bar after the end date closes it at 15, and
        // the source never completing does not keep it open.
        Assert.Equal(new[] { 100_000d, 100_000d, 100_300d, 100_300d }, finalCapital);
        var trade = Assert.Single(run.Backtest.Trades);
        Assert.Equal(TradeExitReason.EndOfBacktest, trade.ExitReason);
        Assert.Equal(Day0.AddDays(2), trade.ExitTime);
        Assert.Equal(Day0.AddDays(2), run.Backtest.EndDate);
        source.Complete();
    }

    [Fact]
    public async Task LiveAndHistoryBacktestTheSameBars()
    {
        var sma = new Sma(3);
        var up = Condition.When(sma).CrossesAbove(11);
        var closes = new double[] { 10, 10, 10, 12, 14, 15 };

        using var history = await BacktestAsync(BarsOf(closes), Units(10), up);

        var source = Bars.Live();
        using var live = await new StockIndicatorBuilder().ConfigureSource(source).ConfigureSignals(up)
            .ConfigureAutoTrading(t => t.AddAdapter(new NullAdapter()).OnSignal(up).MarketBuy())
            .ConfigureBacktesting(Units(10)).BuildAsync();
        foreach (var bar in BarsOf(closes)) source.Publish(bar);
        source.Complete();
        var published = 0;
        await foreach (var _ in live) published++;

        // The caller still sees only the warmed-up bars, but both backtests start on the first bar.
        Assert.Equal(4, published);
        Assert.Equal(history.Backtest.StartDate, live.Backtest.StartDate);
        Assert.Equal(Day0, live.Backtest.StartDate);
        Assert.Equal(history.Backtest.EquityCurve.Count, live.Backtest.EquityCurve.Count);
        Assert.Equal(history.Backtest.FinalCapital, live.Backtest.FinalCapital);
        Assert.Equal(history.Backtest.SharpeRatio, live.Backtest.SharpeRatio);
    }

    [Fact]
    public async Task ADollarStopIsDollarsInTheRiskRewardTarget()
    {
        var close = new Sma(1);
        var up = Condition.When(close).CrossesAbove(150);
        var bars = new[]
        {
            new Bar(Day0, 100, 100, 100, 100, 1000),
            new Bar(Day0.AddDays(1), 200, 200, 200, 200, 1000),
            new Bar(Day0.AddDays(2), 200, 212, 199, 205, 1000),
        };
        using var run = await BacktestAsync(bars, Units(10, o => o.RiskManagement = new RiskManagementOptions
        {
            StopLossType = StopLossType.FixedDollar,
            StopLossValue = 5,
            TakeProfitType = TakeProfitType.RiskRewardRatio,
            TakeProfitValue = 2
        }), up);

        // A $5 risk at two to one is a target $10 above 200. Read as 5% it was $20 away, and 212 did not reach it.
        var trade = Assert.Single(run.Backtest.Trades);
        Assert.Equal(TradeExitReason.TakeProfit, trade.ExitReason);
        Assert.Equal(Day0.AddDays(2), trade.ExitTime);
    }

    [Fact]
    public async Task RiskSizingDividesByTheDollarStop()
    {
        var close = new Sma(1);
        var up = Condition.When(close).CrossesAbove(150);
        var options = new BacktestOptions
        {
            InitialCapital = 100_000,
            PositionSizing = new PositionSizingOptions { Method = PositionSizingMethod.RiskPercent, EquityPercent = 2 },
            RiskManagement = new RiskManagementOptions { StopLossType = StopLossType.FixedDollar, StopLossValue = 5 }
        };
        using var run = await BacktestAsync(BarsOf(100, 200, 201), options, up);

        // 2% of 100,000 is 2,000 at risk; $5 a share is 400 shares. Read as 5% of 200 it was 200.
        Assert.Equal(400d, Assert.Single(run.Backtest.Trades).Quantity);
    }

    [Fact]
    public async Task AnAtrStopIsAMultipleOfTheAverageTrueRange()
    {
        var close = new Sma(1);
        var up = Condition.When(close).CrossesAbove(97);
        var bars = new[]
        {
            new Bar(Day0, 94, 95, 93, 94, 1000),               // true range 2
            new Bar(Day0.AddDays(1), 100, 101, 99, 100, 1000), // true range 101 - 94 = 7; entry here
            new Bar(Day0.AddDays(2), 95, 100, 91.5, 95, 1000), // above the stop
            new Bar(Day0.AddDays(3), 92, 96, 89.5, 92, 1000),  // through it
            new Bar(Day0.AddDays(4), 92, 93, 91, 92, 1000),
        };
        using var run = await BacktestAsync(bars, Units(10, o => o.RiskManagement = new RiskManagementOptions
        {
            StopLossType = StopLossType.AtrBased,
            AtrPeriod = 14,
            AtrStopMultiplier = 2
        }), up);

        // The ATR at entry averages the two true ranges seen, (2 + 7) / 2 = 4.5, so the stop is 2 x 4.5 under 100.
        // It fell through to a price of zero before, and never triggered.
        var trade = Assert.Single(run.Backtest.Trades);
        Assert.Equal(TradeExitReason.StopLoss, trade.ExitReason);
        Assert.Equal(Day0.AddDays(3), trade.ExitTime);
    }

    [Fact]
    public async Task TheDeepestFallInPercentIsReportedEvenWhenALaterFallIsLargerInDollars()
    {
        var close = new Sma(1);
        var up = Condition.When(close).CrossesAbove(75);
        using var run = await BacktestAsync(BarsOf(50, 100, 80, 300, 270), Units(1000), up);

        // Equity 100k, 80k, 300k, 270k: a 20% fall of $20k, then a 10% fall of $30k.
        var results = run.Backtest;
        Assert.Equal(30_000d, results.MaxDrawdown, 6);
        Assert.Equal(20d, results.MaxDrawdownPercent, 6);
        // The first fall lasted from the opening peak on day 0 to day 2, the second only one day.
        Assert.Equal(2, results.MaxDrawdownDurationDays);
    }

    [Fact]
    public async Task SharpeAndSortinoFollowTheirDefinitionsOverTheBarsInAYear()
    {
        var close = new Sma(1);
        var up = Condition.When(close).CrossesAbove(75);
        var closes = new double[] { 50, 100, 104, 101, 108, 110, 109, 115 };
        var bars = closes.Select((c, i) => new Bar(Day0.AddHours(i), c, c, c, c, 1000)).ToArray();
        using var run = await BacktestAsync(bars, Units(100), up);

        var curve = run.Backtest.EquityCurve.Select(point => point.Equity).ToArray();
        var returns = Enumerable.Range(1, curve.Length - 1).Select(i => (curve[i] - curve[i - 1]) / curve[i - 1]).ToArray();
        var mean = returns.Average();
        var sd = Math.Sqrt(returns.Sum(r => (r - mean) * (r - mean)) / (returns.Length - 1));
        var downside = Math.Sqrt(returns.Sum(r => r < 0 ? r * r : 0) / returns.Length);
        // Seven hourly returns over seven hours: that many hours make a year, not 252.
        var perYear = returns.Length / (7 / 24d / 365.25);

        Assert.Equal(2, returns.Count(r => r < 0));
        Assert.Equal(mean / sd * Math.Sqrt(perYear), run.Backtest.SharpeRatio, 6);
        Assert.Equal(mean / downside * Math.Sqrt(perYear), run.Backtest.SortinoRatio, 6);
    }

    [Fact]
    public async Task ASingleLossStillHasADownsideDeviation()
    {
        var close = new Sma(1);
        var up = Condition.When(close).CrossesAbove(75);
        using var run = await BacktestAsync(BarsOf(50, 100, 104, 101, 108), Units(100), up);

        Assert.True(run.Backtest.SortinoRatio > 0 && !double.IsInfinity(run.Backtest.SortinoRatio));
    }

    [Fact]
    public async Task MonthlyReturnsCountAnOpenPositionInTheMonthItMoved()
    {
        var close = new Sma(1);
        var up = Condition.When(close).CrossesAbove(95);
        var dates = new[] { new DateTime(2024, 1, 29), new DateTime(2024, 1, 30), new DateTime(2024, 1, 31), new DateTime(2024, 2, 1), new DateTime(2024, 2, 2) };
        var closes = new double[] { 90, 100, 105, 108, 110 };
        var bars = dates.Select((d, i) => new Bar(d, closes[i], closes[i], closes[i], closes[i], 1000)).ToArray();
        using var run = await BacktestAsync(bars, Units(10), up);

        // Long 10 at 100 on 30 January, worth 105 at the month's end and closed at 110 in February.
        var monthly = run.Backtest.MonthlyReturns;
        Assert.Equal(50d, monthly["2024-01"], 6);
        Assert.Equal(50d, monthly["2024-02"], 6);
        Assert.Equal(run.Backtest.FinalCapital - 100_000, monthly.Values.Sum(), 6);
    }

    [Fact]
    public async Task TheTradeAndCurveDetailsCanBeLeftOut()
    {
        var close = new Sma(1);
        var up = Condition.When(close).CrossesAbove(11);
        using var run = await BacktestAsync(BarsOf(10, 12, 15), Units(100, o =>
        {
            o.IncludeTradeDetails = false;
            o.IncludeEquityCurve = false;
        }), up);

        Assert.Empty(run.Backtest.Trades);
        Assert.Empty(run.Backtest.EquityCurve);
        Assert.Equal(1, run.Backtest.TotalTrades);
        Assert.Equal(100_300d, run.Backtest.FinalCapital);
    }

    [Fact]
    public async Task TheDrawdownLimitStopsTrading()
    {
        var close = new Sma(1);
        var up = Condition.When(close).CrossesAbove(50);
        var options = new BacktestOptions
        {
            InitialCapital = 10_000,
            PositionSizing = new PositionSizingOptions { Method = PositionSizingMethod.FixedUnits, FixedUnits = 100 },
            RiskManagement = new RiskManagementOptions { MaxDrawdownPercent = 10 }
        };
        using var run = await BacktestAsync(BarsOf(10, 100, 85, 40, 100), options, up);

        // The cross on bar 4 comes after the limit closed the first trade on bar 2.
        Assert.Equal(new[] { 1, 4 }, run.Signals.Select(fired => fired.Index));
        Assert.Equal(TradeExitReason.RiskLimit, Assert.Single(run.Backtest.Trades).ExitReason);
    }

    [Fact]
    public async Task ConcurrentBuildsFromOneBuilderEachComputeTheSignalsInputs()
    {
        var configured = new Sma(1);
        var read = new Sma(2);
        var signal = Condition.When(read).IsAbove(0);
        var builder = new StockIndicatorBuilder().ConfigureSource(Bars.From(BarsOf(1, 2, 3, 4)))
            .ConfigureIndicators(configured).ConfigureSignals(signal);

        var runs = await Task.WhenAll(Enumerable.Range(0, 16).Select(_ => Task.Run(() => builder.BuildAsync())));
        try
        {
            foreach (var run in runs)
            {
                Assert.Equal(3.5, run[read][3]);
                Assert.Equal(4, run[configured][3]);
            }
        }
        finally
        {
            foreach (var run in runs) run.Dispose();
        }
    }

    [Fact]
    public async Task ALiveRunHandsOutSnapshotsAndHasOneEnumerator()
    {
        var close = new Sma(1);
        var level = Condition.When(close).IsAbove(2);
        var source = Bars.Live();
        using var run = await new StockIndicatorBuilder().ConfigureSource(source).ConfigureSignals(level).BuildAsync();
        foreach (var bar in BarsOf(3, 1, 3)) source.Publish(bar);

        IReadOnlyList<SignalEvent>? early = null;
        var seen = 0;
        await foreach (var _ in run)
        {
            if (++seen == 1)
            {
                early = run.Signals;
                await using var second = run.GetAsyncEnumerator();
                await Assert.ThrowsAsync<InvalidOperationException>(async () => await second.MoveNextAsync());
            }

            if (seen == 3) break;
        }

        Assert.NotNull(early);
        Assert.Single(early);
        Assert.Equal(2, run.Signals.Count);
        source.Complete();
    }

    [Fact]
    public async Task AnEqualButUnconfiguredSignalIsNotConfigured()
    {
        var inputs = Condition.When(new Sma(1)).IsAbove(0).Inputs;
        var configured = new EqualSignal(inputs);
        using var run = await new StockIndicatorBuilder().ConfigureSource(Bars.From(BarsOf(1, 2)))
            .ConfigureSignals(configured).BuildAsync();

        var other = new EqualSignal(inputs);
        Assert.Equal(configured, other);
        Assert.Throws<KeyNotFoundException>(() => run.Latest[other]);
        Assert.False(run.Latest[configured]); // configured, and it fired on the first bar, not this one
    }

    [Fact]
    public async Task AChannelsOwnTimeoutIsItsFailureNotTheCallersCancellation()
    {
        var close = new Sma(1);
        var up = Condition.When(close).CrossesAbove(2);
        var after = new RecordingChannel();
        using var run = await new StockIndicatorBuilder().ConfigureSource(Bars.From(BarsOf(1, 3))).ConfigureSignals(up)
            .ConfigureNotifications(n => n.AddChannel(new TimingOutChannel()).AddChannel(after)).BuildAsync();

        var fired = Assert.Single(run.Signals);
        Assert.IsType<TaskCanceledException>(Assert.Single(fired.DispatchFailures));
        Assert.Single(after.Received);
    }

    [Fact]
    public async Task ABuiltInChannelThatCannotDeliverSaysSo()
    {
        var close = new Sma(1);
        var up = Condition.When(close).CrossesAbove(2);
        using var run = await new StockIndicatorBuilder().ConfigureSource(Bars.From(BarsOf(1, 3))).ConfigureSignals(up)
            .ConfigureNotifications(n => n.Webhook(new WebhookOptions())).BuildAsync();

        var failure = Assert.Single(Assert.Single(run.Signals).DispatchFailures);
        Assert.Contains("URL missing", failure.Message);

        // Called directly, the channel still prints and returns, as it always has.
        await new WebhookNotificationChannel(new WebhookOptions()).NotifyAsync(
            new NotificationEvent(up, up.Name, 3, Day0));
    }

    [Fact]
    public void ANaNLevelIsRefusedRatherThanNeverFiring()
    {
        var series = Condition.When(new Sma(1));
        Assert.Throws<ArgumentException>(() => series.IsAbove(double.NaN));
        Assert.Throws<ArgumentException>(() => series.IsBelow(double.NaN, ThresholdMode.Strict));
        Assert.Throws<ArgumentException>(() => series.IsBetween(double.NaN, 1));
        Assert.Throws<ArgumentException>(() => series.IsOutside(0, double.NaN));
        Assert.Throws<ArgumentException>(() => series.CrossesAbove(double.NaN));
        Assert.Throws<ArgumentException>(() => series.CrossesBelow(double.NaN, CrossMode.Leave));
    }

    private sealed record EqualSignal(IReadOnlyList<IIndicatorOutput> Inputs) : ISignal
    {
        public string Name => "equal";

        public ISignalState CreateState() => new Always();

        private sealed class Always : ISignalState
        {
            public bool Evaluate(IBarSnapshot bar, out double value)
            {
                value = 1;
                return true;
            }
        }
    }

    private sealed class TimingOutChannel : INotificationChannel
    {
        public Task NotifyAsync(NotificationEvent notification, CancellationToken cancellationToken = default) =>
            Task.FromException(new TaskCanceledException("The request timed out."));
    }

    private sealed class RecordingChannel : INotificationChannel
    {
        public List<NotificationEvent> Received { get; } = new();

        public Task NotifyAsync(NotificationEvent notification, CancellationToken cancellationToken = default)
        {
            Received.Add(notification);
            return Task.CompletedTask;
        }
    }

    private sealed class NullAdapter : IAutoTradeAdapter
    {
        public void Execute(TradeRequest request)
        {
        }
    }
}
