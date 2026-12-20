using OoplesFinance.StockIndicators.Builder;
using OoplesFinance.StockIndicators.Builder.Backtest;
using OoplesFinance.StockIndicators.Builder.Notifications;
using OoplesFinance.StockIndicators.Builder.Signals;
using OoplesFinance.StockIndicators.Builder.Trading;
using OoplesFinance.StockIndicators.Enums;
using OoplesFinance.StockIndicators.Indicators;

namespace OoplesFinance.StockIndicators.Tests.Unit.IntegrationTests;

/// <summary>
/// Signals, notifications, auto-trading and the backtest as nodes on a v2 run. Every expected index and amount
/// is fixed by the closes in the test, so each can be checked by hand.
/// </summary>
public sealed class SignalRunTests
{
    private static Bar[] BarsOf(params double[] closes) => closes
        .Select((close, i) => new Bar(new DateTime(2024, 1, 1).AddDays(i), close, close, close, close, 1000))
        .ToArray();

    private static async Task<IIndicatorRun> RunAsync(Bar[] bars, Action<StockIndicatorBuilder> configure)
    {
        var builder = new StockIndicatorBuilder().ConfigureSource(Bars.From(bars));
        configure(builder);
        return await builder.BuildAsync();
    }

    private static int[] FiredAt(IIndicatorRun run, ISignal signal) =>
        run.Signals.Where(fired => ReferenceEquals(fired.Signal, signal)).Select(fired => fired.Index).ToArray();

    [Fact]
    public async Task LevelFiresOnTheBarItIsFirstMetAndAgainOnlyAfterItStopsHolding()
    {
        var close = new Sma(1);
        var high = Condition.When(close).IsAbove(2.5);
        using var run = await RunAsync(BarsOf(1, 2, 3, 4, 2, 1, 3), b => b.ConfigureIndicators(close).ConfigureSignals(high));

        Assert.Equal(new[] { 2, 6 }, FiredAt(run, high));
        Assert.All(run.Signals, fired => Assert.Equal(run[close][fired.Index], fired.Value));
    }

    [Fact]
    public async Task CrossesFireOnlyOnTheCrossingBar()
    {
        var close = new Sma(1);
        var up = Condition.When(close).CrossesAbove(2, CrossMode.Leave);
        var down = Condition.When(close).CrossesBelow(2, CrossMode.Leave);
        using var run = await RunAsync(BarsOf(1, 3, 4, 1, 2, 3), b => b.ConfigureIndicators(close).ConfigureSignals(up, down));

        // In Leave mode touching the line is not a cross; leaving it upward from the line is.
        // SignalCompatibilityTests covers the default Reach mode.
        Assert.Equal(new[] { 1, 5 }, FiredAt(run, up));
        Assert.Equal(new[] { 3 }, FiredAt(run, down));
    }

    [Fact]
    public async Task SeriesCrossReadsBothSidesOnTheSameBar()
    {
        var fast = new Sma(1);
        var slow = new Sma(2);
        var golden = Condition.When(fast).CrossesAbove(slow);
        var death = Condition.When(fast).CrossesBelow(slow);
        // slow: -, 2, 2.5, 2, 2.5. fast - slow: -, -1, +1, -2, +1.
        using var run = await RunAsync(BarsOf(3, 1, 4, 0, 5), b => b.ConfigureSignals(golden, death));

        Assert.Equal(new[] { 2, 4 }, FiredAt(run, golden));
        Assert.Equal(new[] { 3 }, FiredAt(run, death));
    }

    [Fact]
    public async Task SlopesCompareWithThePreviousBar()
    {
        var close = new Sma(1);
        var rising = Condition.When(close).IsRising();
        var falling = Condition.When(close).IsFalling();
        using var run = await RunAsync(BarsOf(1, 2, 3, 2, 2, 3), b => b.ConfigureSignals(rising, falling));

        Assert.Equal(new[] { 1, 5 }, FiredAt(run, rising));
        Assert.Equal(new[] { 3 }, FiredAt(run, falling));
    }

    [Fact]
    public async Task RangesIncludeTheirBounds()
    {
        var close = new Sma(1);
        var inside = Condition.When(close).IsBetween(2, 3, ThresholdMode.Inclusive);
        var outside = Condition.When(close).IsOutside(2, 3);
        using var run = await RunAsync(BarsOf(1, 2, 3, 4, 3), b => b.ConfigureSignals(inside, outside));

        Assert.Equal(new[] { 1, 4 }, FiredAt(run, inside));
        Assert.Equal(new[] { 0, 3 }, FiredAt(run, outside));
    }

    [Fact]
    public async Task CompositesCountTheirConditionsOnTheSameBar()
    {
        var close = new Sma(1);
        var aboveTwo = Condition.When(close).IsAbove(2);
        var belowFive = Condition.When(close).IsBelow(5);
        var rising = Condition.When(close).IsRising();
        var all = Condition.All(aboveTwo, belowFive, rising);
        var any = Condition.Any(Condition.When(close).IsAbove(5), Condition.When(close).IsBelow(1.5));
        var two = Condition.AtLeast(2, Condition.When(close).IsAbove(2), Condition.When(close).IsBelow(5), Condition.When(close).IsRising());
        using var run = await RunAsync(BarsOf(1, 3, 4, 3, 6, 7), b => b.ConfigureSignals(all, any, two));

        // all three hold on bars 1 and 2 only; bar 3 is not rising and bar 4 is not below five.
        Assert.Equal(new[] { 1 }, FiredAt(run, all));
        Assert.Equal(new[] { 0, 4 }, FiredAt(run, any));
        Assert.Equal(new[] { 1 }, FiredAt(run, two));
        Assert.Throws<ArgumentOutOfRangeException>(() => Condition.AtLeast(3, aboveTwo, belowFive));
        Assert.Throws<ArgumentException>(() => Condition.All());
    }

    [Fact]
    public async Task ForBarsWaitsForTheConditionToHoldThatLong()
    {
        var close = new Sma(1);
        var sustained = Condition.When(close).IsAbove(2).ForBars(3);
        using var run = await RunAsync(BarsOf(3, 3, 1, 3, 3, 3, 3, 1, 3), b => b.ConfigureSignals(sustained));

        Assert.Equal(new[] { 5 }, FiredAt(run, sustained));
        Assert.Throws<ArgumentOutOfRangeException>(() => Condition.When(close).IsAbove(2).ForBars(0));
    }

    [Fact]
    public async Task NamesDescribeTheConditionUnlessTheCallerNamesIt()
    {
        var rsi = new Rsi(14);
        var plain = Condition.When(rsi).CrossesBelow(30);
        var named = plain.Named("RSI oversold");

        Assert.Equal("Rsi(14, WildersSmoothingMethod) crosses below 30", plain.Name);
        Assert.Equal("RSI oversold", named.Name);
        Assert.Throws<ArgumentException>(() => plain.Named(" "));

        // Rsi(14) has nothing to say over three bars; a signal that does fire there carries its given name.
        var firing = Condition.When(new Sma(1)).CrossesBelow(2).Named("Closes under 2");
        using var run = await RunAsync(BarsOf(3, 2, 1), b => b.ConfigureSignals(firing));
        Assert.Equal("Closes under 2", Assert.Single(run.Signals).Name);
    }

    [Fact]
    public async Task ASignalComputesTheSeriesItReadsWithoutThemBeingConfigured()
    {
        var unconfigured = new Sma(2);
        var signal = Condition.When(unconfigured).IsAbove(1.5, ThresholdMode.Strict);
        using var run = await RunAsync(BarsOf(1, 2, 3), b => b.ConfigureSignals(signal));

        Assert.Equal(new[] { 2 }, FiredAt(run, signal));
        Assert.Equal(2.5, run[unconfigured][2]);
    }

    [Fact]
    public async Task SnapshotsSayWhichSignalsFiredOnTheirBar()
    {
        var close = new Sma(1);
        var high = Condition.When(close).IsAbove(2);
        var other = Condition.When(close).IsBelow(0);
        using var run = await RunAsync(BarsOf(1, 3, 1, 3), b => b.ConfigureSignals(high, other));

        var seen = new List<(int Index, bool High, int Count)>();
        await foreach (var bar in run)
            seen.Add((bar.Index, bar[high], bar.Signals.Count));

        Assert.Equal(new[] { (0, false, 0), (1, true, 1), (2, false, 0), (3, true, 1) }, seen);
        Assert.True(run.Latest[high]);
        Assert.False(run.Latest[other]);
        Assert.Throws<KeyNotFoundException>(() => run.Latest[Condition.When(close).IsAbove(9)]);
    }

    [Fact]
    public async Task ARunWithoutSignalsAnswersEmptyAndRefusesAnUnconfiguredSignal()
    {
        var close = new Sma(1);
        using var run = await RunAsync(BarsOf(1, 2), b => b.ConfigureIndicators(close));

        Assert.Empty(run.Signals);
        Assert.Empty(run.Latest.Signals);
        Assert.Throws<KeyNotFoundException>(() => run.Latest[Condition.When(close).IsAbove(0)]);
#pragma warning disable CS8625 // A null argument is the point of the check.
        Assert.Throws<ArgumentNullException>(() => run.Latest[(ISignal)null]);
#pragma warning restore CS8625
        Assert.Throws<InvalidOperationException>(() => run.Backtest);
    }

    [Fact]
    public async Task OneSignalObjectKeepsSeparateMemoryOnEveryRun()
    {
        var close = new Sma(1);
        var up = Condition.When(close).CrossesAbove(2);
        using var first = await RunAsync(BarsOf(1, 3, 1, 3), b => b.ConfigureSignals(up));
        using var second = await RunAsync(BarsOf(3, 3, 1, 3), b => b.ConfigureSignals(up));

        Assert.Equal(new[] { 1, 3 }, FiredAt(first, up));
        Assert.Equal(new[] { 3 }, FiredAt(second, up));
    }

    [Fact]
    public async Task HistoryAndLiveFireOnTheSameBars()
    {
        var closes = new double[] { 5, 4, 6, 7, 3, 2, 8, 9, 1, 6, 7, 2 };
        var bars = BarsOf(closes);
        var fast = new Sma(2);
        var slow = new Sma(4);
        ISignal[] Signals() =>
        [
            Condition.When(fast).CrossesAbove(slow), Condition.When(fast).IsAbove(6).ForBars(2), Condition.When(slow).IsFalling()
        ];

        var historySignals = Signals();
        using var history = await RunAsync(bars, b => b.ConfigureSignals(historySignals));

        var liveSignals = Signals();
        var source = Bars.Live();
        using var live = await new StockIndicatorBuilder().ConfigureSource(source).ConfigureSignals(liveSignals).BuildAsync();
        foreach (var bar in bars) source.Publish(bar);
        source.Complete();
        await foreach (var _ in live) { }

        string Describe(IIndicatorRun run, ISignal[] signals) => string.Join(";",
            run.Signals.Select(e => Array.IndexOf(signals, e.Signal) + "@" + e.Time.Ticks + "=" + e.Value.ToString("R")));
        Assert.NotEmpty(history.Signals);
        Assert.Equal(Describe(history, historySignals), Describe(live, liveSignals));
    }

    [Fact]
    public async Task AFiniteRunNotifiesOnlyWhatFiredOnItsLastBar()
    {
        var close = new Sma(1);
        var up = Condition.When(close).CrossesAbove(2).Named("up");
        var down = Condition.When(close).CrossesBelow(2).Named("down");
        var all = new RecordingChannel();
        var routed = new RecordingChannel();
        var unrelated = new RecordingChannel();
        using var run = await RunAsync(BarsOf(1, 3, 1, 3), b => b.ConfigureSignals(up, down)
            .ConfigureNotifications(n =>
            {
                n.AddChannel(all);
                n.OnSignal(up).SendTo(routed);
                n.OnSignal("dow*").SendTo(unrelated);
            }));

        Assert.Equal(new[] { 1, 3 }, FiredAt(run, up));
        var sent = Assert.Single(all.Received);
        Assert.Same(up, sent.Signal);
        Assert.Equal("up", sent.Name);
        Assert.Equal(3, sent.Value);
        Assert.Equal(new DateTime(2024, 1, 4), sent.Timestamp);
        Assert.Same(up, Assert.Single(routed.Received).Signal);
        Assert.Empty(unrelated.Received);
    }

    [Fact]
    public async Task ALiveRunNotifiesEachBarBeforeHandingItOver()
    {
        var close = new Sma(1);
        var up = Condition.When(close).CrossesAbove(2);
        var channel = new RecordingChannel();
        var source = Bars.Live();
        using var run = await new StockIndicatorBuilder().ConfigureSource(source).ConfigureSignals(up)
            .ConfigureNotifications(n => n.AddChannel(channel)).BuildAsync();
        foreach (var bar in BarsOf(1, 3, 1, 3)) source.Publish(bar);
        source.Complete();

        var receivedWhenHandedOver = new List<int>();
        await foreach (var _ in run) receivedWhenHandedOver.Add(channel.Received.Count);

        Assert.Equal(new[] { 0, 1, 1, 2 }, receivedWhenHandedOver);
        Assert.True(run.IsComplete);
    }

    [Fact]
    public async Task AFailingChannelIsKeptOnTheEventAndDoesNotStopTheOthers()
    {
        var close = new Sma(1);
        var up = Condition.When(close).CrossesAbove(2);
        var after = new RecordingChannel();
        var failure = new InvalidOperationException("channel down");
        using var run = await RunAsync(BarsOf(1, 3), b => b.ConfigureSignals(up)
            .ConfigureNotifications(n => n.AddChannel(new FailingChannel(failure)).AddChannel(after)));

        var fired = Assert.Single(run.Signals);
        Assert.Same(failure, Assert.Single(fired.DispatchFailures));
        Assert.Single(after.Received);
    }

    [Fact]
    public async Task AdaptersTradeTheSignalTheirRuleNames()
    {
        var close = new Sma(1);
        var up = Condition.When(close).CrossesAbove(2);
        var down = Condition.When(close).CrossesBelow(2);
        var adapter = new RecordingAdapter();
        using var run = await RunAsync(BarsOf(3, 1, 3), b => b.ConfigureSignals(up, down)
            .ConfigureAutoTrading(t => t.AddAdapter(adapter).OnSignal(up).MarketBuy().OnSignal(down).MarketSell()));

        var request = Assert.Single(adapter.Received);
        Assert.Same(up, request.Signal);
        Assert.Equal(TradeAction.MarketBuy, request.Action);
        Assert.Equal(new DateTime(2024, 1, 3), request.Timestamp);
    }

    [Fact]
    public async Task ATradeAdapterThatThrowsIsKeptOnTheEvent()
    {
        var close = new Sma(1);
        var up = Condition.When(close).CrossesAbove(2);
        var failure = new InvalidOperationException("adapter down");
        using var run = await RunAsync(BarsOf(1, 3), b => b.ConfigureSignals(up)
            .ConfigureAutoTrading(t => t.AddAdapter(new FailingAdapter(failure)).OnSignal(up).MarketBuy()));

        Assert.Same(failure, Assert.Single(Assert.Single(run.Signals).DispatchFailures));
    }

    [Fact]
    public async Task TheBacktestFillsTheTradeRulesOnEveryBarWithoutTouchingTheAdapters()
    {
        var close = new Sma(1);
        var up = Condition.When(close).CrossesAbove(11);
        var down = Condition.When(close).CrossesBelow(11);
        var adapter = new RecordingAdapter();
        var options = new BacktestOptions
        {
            InitialCapital = 100_000,
            FeeModel = FeeModel.Fixed,
            FixedFee = 1,
            PositionSizing = new PositionSizingOptions { Method = PositionSizingMethod.FixedUnits, FixedUnits = 100 }
        };
        using var run = await RunAsync(BarsOf(10, 12, 15, 9, 7), b => b.ConfigureSignals(up, down)
            .ConfigureAutoTrading(t => t.AddAdapter(adapter).OnSignal(up).MarketBuy().OnSignal(down).MarketSell())
            .ConfigureBacktesting(options));

        var results = run.Backtest;
        // Long 100 at 12, reversed at 9 (-300), short 100 at 9, closed at the end at 7 (+200). Four $1 fees.
        Assert.Equal(2, results.TotalTrades);
        Assert.Equal(new[] { 1, -1 }, results.Trades.Select(trade => trade.Direction));
        Assert.Equal(new[] { -300d, 200d }, results.Trades.Select(trade => trade.GrossPnL));
        Assert.Equal(new[] { TradeExitReason.Signal, TradeExitReason.EndOfBacktest }, results.Trades.Select(trade => trade.ExitReason));
        Assert.Equal(100_000d - 100 - 4, results.FinalCapital);
        Assert.Equal(5, results.EquityCurve.Count);
        // The last bar fired nothing, so nothing reached the adapter even though the simulation traded twice.
        Assert.Empty(adapter.Received);
    }

    [Fact]
    public async Task BrokerRulesByNameDriveTheBacktestToo()
    {
        var close = new Sma(1);
        var up = Condition.When(close).CrossesAbove(11).Named("Breakout");
        var exit = Condition.When(close).CrossesBelow(14).Named("Fade");
        using var run = await RunAsync(BarsOf(10, 12, 15, 13, 13), b => b.ConfigureSignals(up, exit)
            .ConfigureAutoTrading(t =>
            {
                t.OnSignal("Break*").Buy().Execute();
                t.OnSignal(exit).Close().Execute();
            })
            .ConfigureBacktesting(new BacktestOptions()));

        var trade = Assert.Single(run.Backtest.Trades);
        Assert.Equal(12, trade.EntryPrice);
        Assert.Equal(13, trade.ExitPrice);
        Assert.Equal("Breakout", trade.EntrySignal);
        Assert.Equal("Fade", trade.ExitSignal);
    }

    [Fact]
    public async Task ALiveBacktestReportsThePaperResultsToDate()
    {
        var close = new Sma(1);
        var up = Condition.When(close).CrossesAbove(11);
        var source = Bars.Live();
        using var run = await new StockIndicatorBuilder().ConfigureSource(source).ConfigureSignals(up)
            .ConfigureAutoTrading(t => t.AddAdapter(new RecordingAdapter()).OnSignal(up).MarketBuy())
            .ConfigureBacktesting(new BacktestOptions()).BuildAsync();
        foreach (var bar in BarsOf(10, 12, 15)) source.Publish(bar);
        source.Complete();

        var openTrades = new List<int>();
        await foreach (var _ in run) openTrades.Add(run.Backtest.TotalTrades);

        Assert.Equal(new[] { 0, 0, 0 }, openTrades);
        var closed = Assert.Single(run.Backtest.Trades);
        Assert.Equal(300d, closed.GrossPnL);
    }

    [Fact]
    public async Task SignalsNeedTheHistoryALatestOnlyRunDoesNotKeep()
    {
        var builder = new StockIndicatorBuilder().ConfigureSource(Bars.From(BarsOf(1, 2)))
            .ConfigureHistory(IndicatorHistoryMode.LatestOnly)
            .ConfigureSignals(Condition.When(new Sma(1)).IsAbove(0));

        await Assert.ThrowsAsync<NotSupportedException>(() => builder.BuildAsync());
    }

    [Fact]
    public void ConfigureSignalsRejectsNull()
    {
        var builder = new StockIndicatorBuilder();
#pragma warning disable CS8625 // A null argument is the point of the check.
        Assert.Throws<ArgumentNullException>(() => builder.ConfigureSignals((ISignal[])null));
        Assert.Throws<ArgumentNullException>(() => builder.ConfigureSignals(new ISignal[] { null }));
        Assert.Throws<ArgumentNullException>(() => Condition.When((IIndicator)null));
#pragma warning restore CS8625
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

    private sealed class FailingChannel(Exception failure) : INotificationChannel
    {
        public Task NotifyAsync(NotificationEvent notification, CancellationToken cancellationToken = default) =>
            Task.FromException(failure);
    }

    private sealed class RecordingAdapter : IAutoTradeAdapter
    {
        public List<TradeRequest> Received { get; } = new();

        public void Execute(TradeRequest request) => Received.Add(request);
    }

    private sealed class FailingAdapter(Exception failure) : IAutoTradeAdapter
    {
        public void Execute(TradeRequest request) => throw failure;
    }
}
