using OoplesFinance.StockIndicators.Builder;
using OoplesFinance.StockIndicators.Builder.Backtest;
using OoplesFinance.StockIndicators.Builder.Notifications;
using OoplesFinance.StockIndicators.Builder.Signals;
using OoplesFinance.StockIndicators.Builder.Trading;
using OoplesFinance.StockIndicators.Enums;
using OoplesFinance.StockIndicators.Indicators;

namespace OoplesFinance.StockIndicators.Tests.Unit.IntegrationTests;

/// <summary>
/// What a signal run must never do with real money or with information it did not have: place an order from
/// a backtest, past an emergency stop or a required confirmation, at an invented price, twice, or on a value
/// that depends on later bars or is only a startup placeholder.
/// </summary>
public sealed class SignalSafetyTests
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

    [Fact]
    public async Task ABacktestThatFiresOnItsLastBarPlacesNoOrderButStillNotifies()
    {
        var close = new Sma(1);
        var up = Condition.When(close).CrossesAbove(2).Named("up");
        var adapter = new RecordingAdapter();
        var broker = new RecordingBroker();
        var channel = new RecordingChannel();
        using var run = await RunAsync(BarsOf(1, 3), b => b.ConfigureSignals(up)
            .ConfigureNotifications(n => n.AddChannel(channel))
            .ConfigureAutoTrading(t =>
            {
                t.AddAdapter(adapter).OnSignal(up).MarketBuy();
                t.UseBroker(broker);
                t.OnSignal(up).Buy().Execute();
            })
            .ConfigureBacktesting(new BacktestOptions()));

        Assert.Equal(1, Assert.Single(run.Signals).Index);
        Assert.Empty(adapter.Received);
        Assert.Empty(broker.Submitted);
        Assert.Single(channel.Received);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task AnAdapterOrderIsRefusedByEmergencyStopAndRequiredConfirmation(bool emergencyStop, bool confirm)
    {
        var close = new Sma(1);
        var up = Condition.When(close).CrossesAbove(2);
        var adapter = new RecordingAdapter();
        using var run = await RunAsync(BarsOf(1, 3), b => b.ConfigureSignals(up)
            .ConfigureAutoTrading(t =>
            {
                t.EmergencyStop = emergencyStop;
                t.RequireConfirmation = confirm;
                t.AddAdapter(adapter).OnSignal(up).MarketBuy();
            }));

        Assert.Empty(adapter.Received);
        Assert.IsType<InvalidOperationException>(Assert.Single(Assert.Single(run.Signals).DispatchFailures));
    }

    [Fact]
    public async Task TheBrokerRefusesWhenConfirmationIsRequired()
    {
        var broker = new RecordingBroker { Positions = { new BrokerPosition { Symbol = "SPY", CurrentPrice = 50m } } };
        var settings = new TradingSettings { RequireConfirmation = true };
        var rules = new[] { new ExtendedAutoTradeRule { SignalPattern = "*", Action = TradeAction.MarketBuy } };
        using var engine = new TradeExecutionEngine(broker, settings, rules);

        var result = await engine.ProcessSignalAsync("go", 1);

        Assert.False(result.Success);
        Assert.NotNull(result.BlockedReason);
        Assert.Empty(broker.Submitted);
    }

    [Fact]
    public async Task TheBrokerRefusesAnOrderItHasNoPriceFor()
    {
        var broker = new RecordingBroker();
        var rules = new[]
        {
            new ExtendedAutoTradeRule { SignalPattern = "*", Action = TradeAction.MarketBuy, PositionSize = PositionSize.PercentOfEquity(5) }
        };
        using var engine = new TradeExecutionEngine(broker, new TradingSettings(), rules);

        var result = await engine.ProcessSignalAsync("go", 1);

        Assert.False(result.Success);
        Assert.Contains("No price", result.BlockedReason);
        Assert.Empty(broker.Submitted);
    }

    [Fact]
    public async Task ASignalRunPricesABrokerOrderFromTheBarItFiredOn()
    {
        var close = new Sma(1);
        var up = Condition.When(close).CrossesAbove(200).Named("up");
        var broker = new RecordingBroker();
        using var run = await RunAsync(BarsOf(100, 500), b => b.ConfigureSignals(up)
            .ConfigureAutoTrading(t =>
            {
                t.UseBroker(broker);
                t.OnSignal(up).Buy().WithSize(PositionSize.PercentOfEquity(5)).Execute();
            }));

        // 5% of $100,000 at the bar's $500 close is 10 shares; the old $100 placeholder made it 50.
        Assert.Equal(10m, Assert.Single(broker.Submitted).Quantity);
    }

    [Fact]
    public async Task ADaysGainIsNotALossAndALossStillLetsPositionsClose()
    {
        var gaining = new RecordingBroker { Positions = { new BrokerPosition { Symbol = "SPY", CurrentPrice = 50m } } };
        gaining.Account.DayPnL = 5_000m;
        var buy = new[] { new ExtendedAutoTradeRule { SignalPattern = "*", Action = TradeAction.MarketBuy } };
        using (var engine = new TradeExecutionEngine(gaining, new TradingSettings(), buy))
        {
            Assert.True((await engine.ProcessSignalAsync("go", 1)).Success);
        }

        var losing = new RecordingBroker { Positions = { new BrokerPosition { Symbol = "SPY", CurrentPrice = 50m } } };
        losing.Account.DayPnL = -5_000m;
        using (var engine = new TradeExecutionEngine(losing, new TradingSettings(), buy))
        {
            Assert.False((await engine.ProcessSignalAsync("go", 1)).Success);
        }

        var closeAll = new[] { new ExtendedAutoTradeRule { SignalPattern = "*", CloseAllPositions = true } };
        using (var engine = new TradeExecutionEngine(losing, new TradingSettings(), closeAll))
        {
            await engine.ProcessSignalAsync("go", 1);
        }

        Assert.True(losing.ClosedAll);
    }

    [Fact]
    public async Task ASignalConfiguredTwiceFiresAndTradesOnce()
    {
        var close = new Sma(1);
        var up = Condition.When(close).CrossesAbove(2);
        var adapter = new RecordingAdapter();
        using var run = await RunAsync(BarsOf(1, 3), b => b.ConfigureSignals(up, up).ConfigureSignals(up)
            .ConfigureAutoTrading(t => t.AddAdapter(adapter).OnSignal(up).MarketBuy()));

        Assert.Single(run.Signals);
        Assert.Single(adapter.Received);
    }

    [Fact]
    public async Task SellingAllPositionsClosesTheLongWithoutGoingShort()
    {
        var close = new Sma(1);
        var up = Condition.When(close).CrossesAbove(11);
        var down = Condition.When(close).CrossesBelow(11);
        using var run = await RunAsync(BarsOf(10, 12, 9, 8), b => b.ConfigureSignals(up, down)
            .ConfigureAutoTrading(t =>
            {
                t.OnSignal(up).Buy().Execute();
                t.OnSignal(down).Sell().AllPositions();
            })
            .ConfigureBacktesting(new BacktestOptions()));

        var trade = Assert.Single(run.Backtest.Trades);
        Assert.Equal(1, trade.Direction);
        Assert.Equal(TradeExitReason.Signal, trade.ExitReason);
    }

    [Fact]
    public async Task TheBacktestHonoursTheRulesSizeStopAndSymbol()
    {
        var close = new Sma(1);
        var up = Condition.When(close).CrossesAbove(11);
        using var run = await RunAsync(BarsOf(10, 20, 17, 25), b => b.ConfigureSignals(up)
            .ConfigureAutoTrading(t => t.OnSignal(up).Buy().WithSize(PositionSize.Fixed(5))
                .WithStopLoss(StopLoss.Percent(10)).Execute())
            .ConfigureBacktesting(new BacktestOptions()));

        var trade = Assert.Single(run.Backtest.Trades);
        Assert.Equal(5, trade.Quantity);
        Assert.Equal(TradeExitReason.StopLoss, trade.ExitReason);
        Assert.Equal(2, trade.ExitTime.Day - 1);
        Assert.Equal("SPY", trade.Symbol);

        var other = new StockIndicatorBuilder().ConfigureSource(Bars.From(BarsOf(10, 20))).ConfigureSignals(up)
            .ConfigureAutoTrading(t => t.OnSignal(up).Buy().ForSymbol("AAPL").Execute())
            .ConfigureBacktesting(new BacktestOptions());
        await Assert.ThrowsAsync<NotSupportedException>(() => other.BuildAsync());
    }

    [Fact]
    public async Task SlippageIsCountedOnceAndTheTradesAddUpToTheEquity()
    {
        var close = new Sma(1);
        var up = Condition.When(close).CrossesAbove(50);
        var options = new BacktestOptions
        {
            InitialCapital = 100_000,
            SlippageModel = SlippageModel.Percent,
            SlippagePercent = 1,
            PositionSizing = new PositionSizingOptions { Method = PositionSizingMethod.FixedUnits, FixedUnits = 100 }
        };
        using var run = await RunAsync(BarsOf(10, 100, 100), b => b.ConfigureSignals(up)
            .ConfigureAutoTrading(t => t.OnSignal(up).Buy().Execute())
            .ConfigureBacktesting(options));

        var trade = Assert.Single(run.Backtest.Trades);
        // Bought at 101, sold at 99 around a flat 100: nothing gained before slippage, and the $200 the fills cost
        // is the slippage and all of the loss - taken off once (NetPnL = GrossPnL - Fees - Slippage).
        Assert.Equal(0d, trade.GrossPnL, 6);
        Assert.Equal(200d, trade.Slippage, 6);
        Assert.Equal(-200d, trade.NetPnL, 6);
        Assert.Equal(100_000d + trade.NetPnL, run.Backtest.FinalCapital, 6);
    }

    [Fact]
    public async Task TheDrawdownLimitSeesAnOpenLoss()
    {
        var close = new Sma(1);
        var up = Condition.When(close).CrossesAbove(50);
        var options = new BacktestOptions
        {
            InitialCapital = 10_000,
            PositionSizing = new PositionSizingOptions { Method = PositionSizingMethod.FixedUnits, FixedUnits = 100 },
            RiskManagement = new RiskManagementOptions { MaxDrawdownPercent = 10 }
        };
        // 100 shares at 100 is all the capital; a fall to 85 is a 15% drawdown while the position is open.
        using var run = await RunAsync(BarsOf(10, 100, 85, 80), b => b.ConfigureSignals(up)
            .ConfigureAutoTrading(t => t.OnSignal(up).Buy().Execute())
            .ConfigureBacktesting(options));

        var trade = Assert.Single(run.Backtest.Trades);
        Assert.Equal(TradeExitReason.RiskLimit, trade.ExitReason);
        Assert.Equal(85d, trade.ExitPrice);
    }

    [Fact]
    public async Task ASignalOnAnIndicatorThatDependsOnLaterBarsIsRefused()
    {
        var fractals = new RetrospectiveFractals();
        var builder = new StockIndicatorBuilder().ConfigureSource(Bars.From(BarsOf(1, 2, 5, 2, 1, 1)))
            .ConfigureSignals(Condition.When(fractals.Bear).IsAbove(0));

        await Assert.ThrowsAsync<NotSupportedException>(() => builder.BuildAsync());
    }

    [Fact]
    public async Task AStartupPlaceholderIsNotAReading()
    {
        var wilder = new WilderStrengthOscillator(5);
        var low = Condition.When(wilder).IsBelow(30);
        using var run = await RunAsync(BarsOf(10, 11, 12, 13, 14, 15, 16, 15, 14, 13, 12, 11, 10, 9, 8, 7),
            b => b.ConfigureIndicators(wilder).ConfigureSignals(low));

        var defined = run[wilder.IsDefined].ToArray();
        Assert.Contains(0d, defined);
        Assert.All(run.Signals, fired => Assert.Equal(1d, defined[fired.Index]));
        Assert.NotEmpty(run.Signals);
    }

    [Fact]
    public async Task LiveWarmupPrimesTheSignals()
    {
        var close = new Sma(1);
        var cross = Condition.When(close).CrossesAbove(2);
        var level = Condition.When(close).IsAbove(2);
        var source = Bars.Live();
        var warm = BarsOf(1, 3);
        using var run = await new StockIndicatorBuilder()
            .ConfigureSource(source.WarmedWith(new[] { warm[0] }))
            .ConfigureSignals(cross).BuildAsync();
        source.Publish(new Bar(new DateTime(2024, 2, 1), 3, 3, 3, 3, 1000));
        source.Complete();
        await foreach (var _ in run) { }

        // The cross is against the warm-up close of 1.
        Assert.Single(run.Signals);

        var held = Bars.Live();
        using var levelRun = await new StockIndicatorBuilder()
            .ConfigureSource(held.WarmedWith(new[] { warm[1] }))
            .ConfigureSignals(level).BuildAsync();
        held.Publish(new Bar(new DateTime(2024, 2, 1), 4, 4, 4, 4, 1000));
        held.Complete();
        await foreach (var _ in levelRun) { }

        // Already above 2 through the warm-up: nothing became true on the first published bar.
        Assert.Empty(levelRun.Signals);
    }

    [Fact]
    public async Task ARunThatFailsToStartReleasesTheBuilderSocketItAcquired()
    {
        var close = new Sma(1);
        var up = Condition.When(close).CrossesAbove(2).Named("up");
        var socket = new WebSocketNotificationChannel(new WebSocketOptions()) { CreatedByBuilder = true };

        // A backtest refuses a rule for another symbol, after the signal node has been planned.
        await Assert.ThrowsAsync<NotSupportedException>(() => RunAsync(BarsOf(1, 3), b => b.ConfigureSignals(up)
            .ConfigureNotifications(n => n.AddChannel(socket))
            .ConfigureAutoTrading(t => t.OnSignal(up).Buy().ForSymbol("QQQ").Execute())
            .ConfigureBacktesting(new BacktestOptions())));

        Assert.Equal(0, socket.Users);
    }

    [Fact]
    public void ACrossCannotBeRequiredToHoldForSeveralBars()
    {
        var sma = new Sma(1);
        var cross = Condition.When(sma).CrossesAbove(2);
        var level = Condition.When(sma).IsAbove(2);

        Assert.Throws<ArgumentException>(() => cross.ForBars(2));
        Assert.Throws<ArgumentException>(() => cross.Named("x").ForBars(3));
        Assert.Throws<ArgumentException>(() => Condition.All(cross, level).ForBars(2));
        Assert.Throws<ArgumentException>(() => Condition.AtLeast(2, cross, level).ForBars(2));

        // One bar is the cross itself, and a level can still carry an Any.
        Assert.Same(cross, cross.ForBars(1));
        Assert.NotNull(Condition.Any(cross, level).ForBars(2));
        Assert.NotNull(Condition.AtLeast(1, cross, level).ForBars(2));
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

    private sealed class RecordingAdapter : IAutoTradeAdapter
    {
        public List<TradeRequest> Received { get; } = new();

        public void Execute(TradeRequest request) => Received.Add(request);
    }

    private sealed class RecordingBroker : IBroker
    {
        public BrokerAccount Account { get; } = new()
        {
            AccountId = "TEST",
            Equity = 100_000m,
            Cash = 100_000m,
            BuyingPower = 100_000m,
            TradingEnabled = true,
            IsPaper = true
        };

        public List<BrokerPosition> Positions { get; } = new();

        public List<ExtendedTradeRequest> Submitted { get; } = new();

        public bool ClosedAll { get; private set; }

        public Task<BrokerAccount> GetAccountAsync(CancellationToken cancellationToken = default) => Task.FromResult(Account);

        public Task<IReadOnlyList<BrokerPosition>> GetPositionsAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<BrokerPosition>>(Positions);

        public Task<BrokerOrder> SubmitOrderAsync(ExtendedTradeRequest request, CancellationToken cancellationToken = default)
        {
            Submitted.Add(request);
            return Task.FromResult(new BrokerOrder { OrderId = Submitted.Count.ToString(), Symbol = request.Symbol, Quantity = request.Quantity });
        }

        public Task<bool> CancelOrderAsync(string orderId, CancellationToken cancellationToken = default) => Task.FromResult(true);

        public Task<BrokerOrder> GetOrderAsync(string orderId, CancellationToken cancellationToken = default) =>
            Task.FromResult(new BrokerOrder { OrderId = orderId });

        public Task<BrokerOrder> ClosePositionAsync(string symbol, CancellationToken cancellationToken = default) =>
            Task.FromResult(new BrokerOrder { Symbol = symbol });

        public Task<IReadOnlyList<BrokerOrder>> CloseAllPositionsAsync(CancellationToken cancellationToken = default)
        {
            ClosedAll = true;
            Positions.Clear();
            return Task.FromResult<IReadOnlyList<BrokerOrder>>(new[] { new BrokerOrder { Symbol = "SPY" } });
        }
    }
}
