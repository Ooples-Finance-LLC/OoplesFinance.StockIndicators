using OoplesFinance.StockIndicators.Builder;
using OoplesFinance.StockIndicators.Builder.Backtest;
using OoplesFinance.StockIndicators.Builder.Signals;
using OoplesFinance.StockIndicators.Builder.Trading;
using OoplesFinance.StockIndicators.Indicators;

namespace OoplesFinance.StockIndicators.Tests.Unit.IntegrationTests;

/// <summary>
/// Where a backtest's stops and targets fill. A stop is a stop-market order: it fills at its price, or at the open
/// when the bar opens through it, with slippage. A target is a limit order: it fills at its price, or at the open
/// when the bar opens through it, with none. When one bar reaches both, the high and low do not say which came
/// first, and <see cref="BacktestOptions.IntrabarFillOrder"/> decides.
/// </summary>
public sealed class BacktestFillTests
{
    private static readonly DateTime Day0 = new(2024, 1, 1);

    // Close crosses 150 on the second bar, so a long opens at 200 on its close.
    private static readonly ISignal Up = Condition.When(new Sma(1)).CrossesAbove(150);

    private static Bar At(int day, double open, double high, double low, double close) =>
        new(Day0.AddDays(day), open, high, low, close, 1000);

    private static Bar[] Entry(params Bar[] after) =>
        new[] { At(0, 100, 100, 100, 100), At(1, 200, 200, 200, 200) }.Concat(after).ToArray();

    // A $5 stop and a two-to-one target: stop 195, target 210 for the entry at 200.
    private static BacktestOptions StopAndTarget(Action<BacktestOptions>? more = null)
    {
        var options = new BacktestOptions
        {
            InitialCapital = 100_000,
            PositionSizing = new PositionSizingOptions { Method = PositionSizingMethod.FixedUnits, FixedUnits = 10 },
            RiskManagement = new RiskManagementOptions
            {
                StopLossType = StopLossType.FixedDollar,
                StopLossValue = 5,
                TakeProfitType = TakeProfitType.RiskRewardRatio,
                TakeProfitValue = 2
            }
        };
        more?.Invoke(options);
        return options;
    }

    private static async Task<TradeRecord> OnlyTradeAsync(Bar[] bars, BacktestOptions options, ISignal? sell = null)
    {
        var builder = new StockIndicatorBuilder().ConfigureSource(Bars.From(bars));
        builder = sell is null ? builder.ConfigureSignals(Up) : builder.ConfigureSignals(Up, sell);
        using var run = await builder
            .ConfigureAutoTrading(t =>
            {
                var adapter = t.AddAdapter(new NullAdapter()).OnSignal(Up).MarketBuy();
                if (sell is not null) adapter.OnSignal(sell).MarketSell();
            })
            .ConfigureBacktesting(options)
            .BuildAsync();
        return Assert.Single(run.Backtest.Trades);
    }

    [Fact]
    public async Task ABarThatGapsThroughTheStopFillsAtTheOpen()
    {
        var trade = await OnlyTradeAsync(Entry(At(2, 190, 192, 185, 191)), StopAndTarget());

        Assert.Equal(TradeExitReason.StopLoss, trade.ExitReason);
        Assert.Equal(190d, trade.ExitPrice);
    }

    [Fact]
    public async Task ABarThatGapsThroughTheTargetFillsAtTheOpen()
    {
        var trade = await OnlyTradeAsync(Entry(At(2, 215, 220, 214, 216)), StopAndTarget());

        Assert.Equal(TradeExitReason.TakeProfit, trade.ExitReason);
        Assert.Equal(215d, trade.ExitPrice);
    }

    [Fact]
    public async Task AWhipsawBarThatTouchesTheStopAndClosesHigherIsALossAtTheStop()
    {
        // Low 194 reaches the 195 stop; the close of 204 is a price the stopped-out position never saw.
        var trade = await OnlyTradeAsync(Entry(At(2, 200, 201, 194, 204)), StopAndTarget());

        Assert.Equal(TradeExitReason.StopLoss, trade.ExitReason);
        Assert.Equal(195d, trade.ExitPrice);
        Assert.True(trade.NetPnL < 0);
    }

    [Fact]
    public async Task AStopFillCarriesSlippageAndATargetFillDoesNot()
    {
        // 1% slippage: the entry fills at 202, so the $5 stop is 197 and the 2:1 target 212.
        var stopped = await OnlyTradeAsync(Entry(At(2, 200, 201, 194, 204)), StopAndTarget(o =>
        {
            o.SlippageModel = SlippageModel.Percent;
            o.SlippagePercent = 1;
        }));
        Assert.Equal(197 - 1.97, stopped.ExitPrice, 9);

        var target = await OnlyTradeAsync(Entry(At(2, 205, 213, 204, 206)), StopAndTarget(o =>
        {
            o.SlippageModel = SlippageModel.Percent;
            o.SlippagePercent = 1;
        }));
        Assert.Equal(TradeExitReason.TakeProfit, target.ExitReason);
        Assert.Equal(212d, target.ExitPrice);
    }

    [Fact]
    public async Task BothFeesAreChargedOnTheSlippedFillPrice()
    {
        // 1% slippage and a 1% fee on 10 units: the entry fills at 202 (fee 20.20, not 20.00 on the unslipped
        // 200 close), the stop at 197 fills at 197 - 1.97 = 195.03 (fee 19.503). Total 39.703.
        var trade = await OnlyTradeAsync(Entry(At(2, 200, 201, 194, 204)), StopAndTarget(o =>
        {
            o.SlippageModel = SlippageModel.Percent;
            o.SlippagePercent = 1;
            o.FeeModel = FeeModel.Percent;
            o.PercentFee = 1;
        }));

        Assert.Equal(202d, trade.EntryPrice, 9);
        Assert.Equal(195.03, trade.ExitPrice, 9);
        Assert.Equal(20.2 + 19.503, trade.Fees, 9);
    }

    [Theory]
    [InlineData(IntrabarFillOrder.WorstCase, TradeExitReason.StopLoss, 195)]
    [InlineData(IntrabarFillOrder.BestCase, TradeExitReason.TakeProfit, 210)]
    // Open 200: the low of 194 is 6 away, the high of 211 is 11 away, so the low came first.
    [InlineData(IntrabarFillOrder.OhlcPath, TradeExitReason.StopLoss, 195)]
    public async Task ABarThatReachesBothLevelsFillsTheOneTheOrderSays(IntrabarFillOrder order, TradeExitReason reason,
        double price)
    {
        var trade = await OnlyTradeAsync(Entry(At(2, 200, 211, 194, 200)), StopAndTarget(o => o.IntrabarFillOrder = order));

        Assert.Equal(reason, trade.ExitReason);
        Assert.Equal(price, trade.ExitPrice);
    }

    [Fact]
    public async Task OnTheOhlcPathTheNearerExtremeComesFirst()
    {
        // Open 205: the high of 211 is 6 away, the low of 194 is 11 away, so the high came first.
        var trade = await OnlyTradeAsync(Entry(At(2, 205, 211, 194, 200)),
            StopAndTarget(o => o.IntrabarFillOrder = IntrabarFillOrder.OhlcPath));

        Assert.Equal(TradeExitReason.TakeProfit, trade.ExitReason);
        Assert.Equal(210d, trade.ExitPrice);
    }

    [Fact]
    public void TheDefaultIsTheConservativeStopFirst()
    {
        Assert.Equal(IntrabarFillOrder.WorstCase, new BacktestOptions().IntrabarFillOrder);
    }

    [Fact]
    public async Task ATrailingStopIsNotRaisedByTheBarItIsTestedOn()
    {
        var options = StopAndTarget(o => o.RiskManagement = new RiskManagementOptions
        {
            StopLossType = StopLossType.TrailingDollar,
            StopLossValue = 5
        });

        // Bar 2's high of 210 would lift the stop to 205 and its low of 202 would then trip it, but the bar may
        // have made its low first. The stop on bar 2 is still 195; bar 3 is tested against 205 and goes through.
        var trade = await OnlyTradeAsync(Entry(At(2, 200, 210, 202, 208), At(3, 207, 207, 204, 205)), options);

        Assert.Equal(TradeExitReason.TrailingStop, trade.ExitReason);
        Assert.Equal(Day0.AddDays(3), trade.ExitTime);
        Assert.Equal(205d, trade.ExitPrice);
        // MAE and MFE still include every bar the position was open through.
        Assert.Equal((210d - 200) * 10, trade.MaxFavorableExcursion);
    }

    [Fact]
    public async Task TheTradingIntervalDoesNotHoldBackALiquidation()
    {
        var down = Condition.When(new Sma(1)).CrossesBelow(150);
        var options = new BacktestOptions
        {
            InitialCapital = 100_000,
            PositionSizing = new PositionSizingOptions { Method = PositionSizingMethod.FixedUnits, FixedUnits = 10 },
            MinTradingInterval = 5
        };
        var builder = new StockIndicatorBuilder().ConfigureSource(Bars.From(Entry(At(2, 100, 100, 100, 100), At(3, 100, 100, 100, 100))))
            .ConfigureSignals(Up, down)
            .ConfigureAutoTrading(t =>
            {
                t.OnSignal(Up).Buy().Execute();
                t.OnSignal(down).Sell().AllPositions();
            })
            .ConfigureBacktesting(options);
        using var run = await builder.BuildAsync();

        // The liquidation fires one bar after the entry, inside the five-bar interval, and still closes.
        var trade = Assert.Single(run.Backtest.Trades);
        Assert.Equal(TradeExitReason.Signal, trade.ExitReason);
        Assert.Equal(Day0.AddDays(2), trade.ExitTime);
    }

    [Fact]
    public async Task AnAccountWipedOutReportsMinusOneHundredPercentNotNaN()
    {
        // 1,000 units at 200 on 100,000 of capital; the price falls to 50, a 150,000 loss.
        var options = new BacktestOptions
        {
            InitialCapital = 100_000,
            PositionSizing = new PositionSizingOptions { Method = PositionSizingMethod.FixedUnits, FixedUnits = 1000 }
        };
        var bars = Entry(Enumerable.Range(2, 400).Select(day => At(day, 50, 50, 50, 50)).ToArray());
        using var run = await new StockIndicatorBuilder().ConfigureSource(Bars.From(bars)).ConfigureSignals(Up)
            .ConfigureAutoTrading(t => t.AddAdapter(new NullAdapter()).OnSignal(Up).MarketBuy())
            .ConfigureBacktesting(options).BuildAsync();

        Assert.True(run.Backtest.FinalCapital < 0);
        Assert.Equal(-100d, run.Backtest.Cagr);
    }

    [Fact]
    public async Task AnAnyStillHoldsWhenOneOfItsSeriesIsNotDefinedYet()
    {
        var wilder = new WilderStrengthOscillator(5);
        var always = Condition.When(new Sma(1)).IsAbove(0);
        var either = Condition.Any(Condition.When(wilder).IsBelow(30), always);
        var bars = new[] { 10d, 11, 12, 13, 14, 15, 16, 15, 14, 13, 12, 11, 10, 9, 8, 7 }
            .Select((close, i) => At(i, close, close, close, close)).ToArray();
        using var run = await new StockIndicatorBuilder().ConfigureSource(Bars.From(bars))
            .ConfigureIndicators(wilder).ConfigureSignals(either).BuildAsync();

        int? first = null;
        await foreach (var bar in run)
        {
            if (bar.IsWarmedUp)
            {
                first = bar.Index;
                break;
            }
        }

        // The undefined RSI leg reads false; the other leg holds, so the Any fires on the first bar evaluated.
        var defined = run[wilder.IsDefined].ToArray();
        Assert.NotNull(first);
        Assert.Equal(0d, defined[first ?? 0]);
        Assert.Equal(first, Assert.Single(run.Signals).Index);
    }

    private sealed class NullAdapter : IAutoTradeAdapter
    {
        public void Execute(TradeRequest request)
        {
        }
    }
}
