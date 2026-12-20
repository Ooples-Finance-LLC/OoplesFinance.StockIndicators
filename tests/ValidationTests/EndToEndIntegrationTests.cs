using OoplesFinance.StockIndicators.Builder;
using OoplesFinance.StockIndicators.Builder.Catalogs;
using OoplesFinance.StockIndicators.Builder.Notifications;
using OoplesFinance.StockIndicators.Builder.Signals;
using OoplesFinance.StockIndicators.Builder.Trading;
using OoplesFinance.StockIndicators.Indicators;
using OoplesFinance.StockIndicators.Models;
using Xunit;

namespace OoplesFinance.StockIndicators.Tests.ValidationTests;

/// <summary>
/// End-to-end integration tests demonstrating all V2 features working together (Phase 11).
/// </summary>
public class EndToEndIntegrationTests
{
    private static List<TickerData> CreateRealisticTestData(int bars = 252)
    {
        var data = new List<TickerData>();
        var baseDate = new DateTime(2024, 1, 1);
        var random = new Random(42); // Deterministic for reproducibility

        // Simulate realistic price movement with trend and volatility
        double price = 100;
        double trend = 0.0002; // Slight upward trend
        double volatility = 0.02; // 2% daily volatility

        for (int i = 0; i < bars; i++)
        {
            var dailyReturn = trend + (random.NextDouble() - 0.5) * 2 * volatility;
            price *= (1 + dailyReturn);
            price = Math.Max(50, Math.Min(200, price)); // Keep within bounds

            var dayVolatility = 0.5 + random.NextDouble() * 1.5; // 0.5-2% daily range
            var high = price * (1 + dayVolatility / 100);
            var low = price * (1 - dayVolatility / 100);
            var open = low + random.NextDouble() * (high - low);
            var close = low + random.NextDouble() * (high - low);

            data.Add(new TickerData
            {
                Date = baseDate.AddDays(i),
                Open = open,
                High = high,
                Low = low,
                Close = close,
                Volume = 1000000 + random.Next(2000000)
            });
        }

        return data;
    }

    [Fact]
    public void FullWorkflow_IndicatorsOnly_BuildsSuccessfully()
    {
        // Arrange
        var testData = CreateRealisticTestData();
        var stockData = new StockData(testData);
        var source = IndicatorDataSource.FromBatch(stockData);
        var builder = new StockIndicatorBuilder(source);

        // Act - Configure only indicators
        SeriesHandle rsi = default;
        SeriesHandle macdLine = default;
        SeriesHandle macdSignal = default;
        SeriesHandle atr = default;
        SeriesHandle sma = default;
        SeriesHandle ema = default;

        builder.ConfigureIndicators(catalog =>
        {
            rsi = catalog.Rsi(14);
            var macd = catalog.Macd(12, 26, 9);
            macdLine = macd.Primary;
            macdSignal = macd.Signal;
            atr = catalog.Atr(14);
            sma = catalog.Sma(20);
            ema = catalog.Ema(9);
        });

        using var runtime = builder.Build();

        // Assert
        Assert.NotNull(runtime);
    }

    [Fact]
    public async Task FullWorkflow_IndicatorsAndSignals_BuildsSuccessfully()
    {
        // Arrange
        var rsi = new Rsi(14);
        var macd = new Macd(12, 26, 9);
        var oversoldExit = Condition.When(rsi).CrossesAbove(30).Named("RSI Oversold Exit");
        var overboughtExit = Condition.When(rsi).CrossesBelow(70).Named("RSI Overbought Exit");
        var strongBuy = Condition.All(Condition.When(rsi).IsBelow(30), Condition.When(macd.Value).CrossesAbove(macd.Signal))
            .Named("Strong Buy Signal");

        // Act
        using var run = await Builder().ConfigureIndicators(rsi, macd)
            .ConfigureSignals(oversoldExit, overboughtExit, strongBuy).BuildAsync();

        // Assert - every firing is one of ours, in bar order, at a bar the run read
        Assert.Equal(252, run.BarCount);
        Assert.All(run.Signals, fired => Assert.Contains(fired.Signal, new[] { oversoldExit, overboughtExit, strongBuy }));
        Assert.Equal(run.Signals.Select(fired => fired.Index).OrderBy(i => i), run.Signals.Select(fired => fired.Index));
        Assert.Contains(run.Signals, fired => ReferenceEquals(fired.Signal, oversoldExit) || ReferenceEquals(fired.Signal, overboughtExit));
    }

    [Fact]
    public async Task FullWorkflow_SignalsAndNotifications_BuildsSuccessfully()
    {
        // Arrange
        var rsi = new Rsi(14);
        var buy = Condition.When(rsi).CrossesAbove(30).Named("Buy Signal");
        var sell = Condition.When(rsi).CrossesBelow(70).Named("Sell Signal");
        var buyRoute = new RecordingChannel();
        var sellRoute = new RecordingChannel();
        var everything = new RecordingChannel();

        // Act
        using var run = await Builder().ConfigureIndicators(rsi).ConfigureSignals(buy, sell)
            .ConfigureNotifications(notify =>
            {
                notify.Console();
                notify.OnSignal("Buy Signal").SendConsole().SendTo(buyRoute);
                notify.OnSignal("Sell Signal").SendConsole().SendTo(sellRoute);
                notify.OnSignal("*").SendTo(everything);
            })
            .BuildAsync();

        // Assert - a history notifies what fired on its last bar, through every route that matches it
        var last = run.Signals.Where(fired => fired.Index == run.BarCount - 1).ToArray();
        Assert.Equal(last.Select(fired => fired.Name), everything.Received.Select(sent => sent.Name));
        Assert.Equal(last.Count(fired => fired.Name == "Buy Signal"), buyRoute.Received.Count);
        Assert.Equal(last.Count(fired => fired.Name == "Sell Signal"), sellRoute.Received.Count);
    }

    [Fact]
    public async Task FullWorkflow_SignalsAndAutoTrading_BuildsSuccessfully()
    {
        // Arrange
        var rsi = new Rsi(14);
        var macd = new Macd(12, 26, 9);
        var rsiBuy = Condition.When(rsi).CrossesAbove(30).Named("RSI Buy");
        var rsiSell = Condition.When(rsi).CrossesBelow(70).Named("RSI Sell");
        var macdBullish = Condition.When(macd.Value).CrossesAbove(macd.Signal).Named("MACD Bullish");

        // Act
        using var run = await Builder().ConfigureIndicators(rsi, macd).ConfigureSignals(rsiBuy, rsiSell, macdBullish)
            .ConfigureAutoTrading(trading =>
            {
                trading.MaxPositions = 5;
                trading.MaxPositionSize = 10m;
                trading.DailyLossLimit = 0.02m;
                trading.DefaultSymbol = "AAPL";
                trading.OnSignal("RSI Buy").Buy().WithSize(PositionSize.Fixed(100)).WithStopLoss(StopLoss.Percent(2)).Execute();
                trading.OnSignal(macdBullish).Buy().WithSize(PositionSize.PercentOfEquity(5))
                    .WithStopLoss(StopLoss.TrailingPercent(3)).WithTakeProfit(TakeProfit.Percent(10)).Execute();
                trading.OnSignal("RSI Sell").Sell().AllPositions();
            })
            .BuildAsync();

        // Assert - no broker was configured, so nothing could fail to dispatch
        Assert.NotEmpty(run.Signals);
        Assert.All(run.Signals, fired => Assert.Empty(fired.DispatchFailures));
    }

    [Fact]
    public async Task FullWorkflow_CompleteIntegration_AllFeatures()
    {
        // Arrange
        var rsi = new Rsi(14);
        var macd = new Macd(12, 26, 9);
        var atr = new Atr(14);
        var sma = new Sma(50);
        var oversoldExit = Condition.When(rsi).CrossesAbove(30).Named("RSI Oversold Exit");
        var overboughtExit = Condition.When(rsi).CrossesBelow(70).Named("RSI Overbought Exit");
        var strongBuy = Condition.All(Condition.When(rsi).IsBelow(30), Condition.When(macd.Value).CrossesAbove(macd.Signal))
            .Named("Strong Buy Signal");
        var macdBuy = Condition.When(macd.Value).CrossesAbove(macd.Signal).Named("MACD Buy");
        var macdSell = Condition.When(macd.Value).CrossesBelow(macd.Signal).Named("MACD Sell");
        var strongRoute = new RecordingChannel();
        var macdRoute = new RecordingChannel();

        // Act
        using var run = await Builder().ConfigureIndicators(rsi, macd, atr, sma)
            .ConfigureSignals(oversoldExit, overboughtExit, strongBuy, macdBuy, macdSell)
            .ConfigureNotifications(notify =>
            {
                notify.Console();
                notify.OnSignal("Strong Buy Signal").SendConsole().SendTo(strongRoute);
                notify.OnSignal("MACD*").SendTo(macdRoute);
            })
            .ConfigureBacktesting(new BacktestOptions
            {
                InitialCapital = 100000,
                SlippageModel = SlippageModel.Percent,
                SlippagePercent = 0.05
            })
            .ConfigureAutoTrading(trading =>
            {
                trading.MaxPositions = 10;
                trading.MaxPositionSize = 5m;
                trading.DailyLossLimit = 0.02m;
                trading.RequireConfirmation = false;
                trading.OnSignal("Strong Buy Signal").Buy().WithSize(PositionSize.Fixed(100))
                    .WithStopLoss(StopLoss.Percent(2)).WithTakeProfit(TakeProfit.Percent(6)).Execute();
                trading.OnSignal("RSI Overbought Exit").Sell().AllPositions();
            })
            .BuildAsync();

        // Assert - the backtest acted on exactly the firings of the two traded signals
        var results = run.Backtest;
        Assert.Equal(100000, results.InitialCapital);
        Assert.Equal(252, results.EquityCurve.Count);
        var traded = run.Signals.Count(fired => fired.Name is "Strong Buy Signal" or "RSI Overbought Exit");
        Assert.True(results.TotalTrades <= traded, "every simulated trade is opened by a firing");
        Assert.All(results.Trades, trade => Assert.Contains(trade.EntrySignal, new[] { "Strong Buy Signal", "RSI Overbought Exit" }));
        Assert.All(macdRoute.Received, sent => Assert.StartsWith("MACD", sent.Name));
        Assert.All(strongRoute.Received, sent => Assert.Equal("Strong Buy Signal", sent.Name));
    }

    [Fact]
    public void FullWorkflow_MultipleIndicatorTypes_BuildsSuccessfully()
    {
        // Test that many different indicator types work together
        var testData = CreateRealisticTestData();
        var stockData = new StockData(testData);
        var source = IndicatorDataSource.FromBatch(stockData);
        var builder = new StockIndicatorBuilder(source);

        // Act - Configure a variety of indicators
        builder.ConfigureIndicators(catalog =>
        {
            // Moving averages
            catalog.Sma(20);
            catalog.Ema(12);
            catalog.Wma(14);
            catalog.Hma(9);

            // Oscillators
            catalog.Rsi(14);
            catalog.Stochastic(14, 3);
            catalog.Cci(20);
            catalog.WilliamsR(14);

            // Trend indicators
            catalog.Macd(12, 26, 9);
            catalog.Adx(14);

            // Volatility
            catalog.Atr(14);
            catalog.BollingerBands(20, 2);

            // Volume
            catalog.Obv();
        });

        using var runtime = builder.Build();

        // Assert
        Assert.NotNull(runtime);
    }

    [Fact]
    public async Task FullWorkflow_CompoundSignals_AllOperators()
    {
        // Arrange
        var rsi = new Rsi(14);
        var sma = new Sma(20);
        var ema = new Ema(9);
        ISignal[] signals =
        [
            Condition.All(Condition.When(rsi).IsAbove(50), Condition.When(sma).IsAbove(100)).Named("Bull Market"),
            Condition.All(Condition.When(rsi).IsBelow(50), Condition.When(sma).IsAbove(100)).Named("Bearish RSI Bullish Price"),
            Condition.When(rsi).CrossesAbove(30).Named("RSI Recovery"),
            Condition.When(ema).CrossesAbove(sma).Named("Golden Cross"),
            Condition.When(rsi).CrossesBelow(70).Named("RSI Peak"),
            Condition.Any(Condition.When(rsi).IsBelow(30), Condition.When(sma).CrossesAbove(100)).Named("Entry Conditions"),
            Condition.All(Condition.When(rsi).IsAbove(50), Condition.When(sma).CrossesAbove(100)).Named("Bullish Confluence"),
            Condition.Any(Condition.When(rsi).IsBelow(30), Condition.When(sma).IsBelow(90)).Named("Potential Bottom")
        ];

        // Act
        using var run = await Builder().ConfigureIndicators(rsi, sma, ema).ConfigureSignals(signals).BuildAsync();

        // Assert - a golden cross fires exactly where the averages cross
        var golden = run.Signals.Where(fired => fired.Name == "Golden Cross").Select(fired => fired.Index).ToArray();
        var fast = run[ema];
        var slow = run[sma];
        foreach (var i in golden)
            Assert.True(fast[i - 1] <= slow[i - 1] && fast[i] > slow[i]);
        Assert.All(run.Signals, fired => Assert.Contains(fired.Signal, signals));
    }

    [Fact]
    public async Task FullWorkflow_TradingRules_AllPositionSizes()
    {
        // Arrange
        var rsi = new Rsi(14);
        ISignal[] signals =
        [
            Condition.When(rsi).CrossesAbove(30).Named("Signal1"),
            Condition.When(rsi).CrossesBelow(70).Named("Signal2"),
            Condition.When(rsi).IsAbove(50).Named("Signal3"),
            Condition.When(rsi).IsBelow(50).Named("Signal4")
        ];

        // Act
        using var run = await Builder().ConfigureIndicators(rsi).ConfigureSignals(signals)
            .ConfigureAutoTrading(trading =>
            {
                trading.OnSignal("Signal1").Buy().WithSize(PositionSize.Fixed(100)).Execute();
                trading.OnSignal("Signal2").Buy().WithSize(PositionSize.PercentOfEquity(5)).Execute();
                trading.OnSignal("Signal3").Buy().WithSize(PositionSize.RiskBased(500)).WithStopLoss(StopLoss.Percent(2)).Execute();
                trading.OnSignal("Signal4").Sell().AllPositions();
            })
            .BuildAsync();

        // Assert - Signal3 and Signal4 are complements, so they alternate
        var levels = run.Signals.Where(fired => fired.Name is "Signal3" or "Signal4").Select(fired => fired.Name).ToArray();
        for (var i = 1; i < levels.Length; i++) Assert.NotEqual(levels[i - 1], levels[i]);
    }

    [Fact]
    public async Task FullWorkflow_TradingRules_AllStopLossTypes()
    {
        // Arrange
        var rsi = new Rsi(14);
        ISignal[] signals =
        [
            Condition.When(rsi).CrossesAbove(20).Named("StopLossPercent"),
            Condition.When(rsi).CrossesAbove(25).Named("StopLossDollars"),
            Condition.When(rsi).CrossesAbove(30).Named("TrailingPercent"),
            Condition.When(rsi).CrossesAbove(35).Named("TrailingDollars")
        ];

        // Act
        using var run = await Builder().ConfigureIndicators(rsi).ConfigureSignals(signals)
            .ConfigureAutoTrading(trading =>
            {
                trading.OnSignal("StopLossPercent").Buy().WithSize(PositionSize.Fixed(100)).WithStopLoss(StopLoss.Percent(2)).Execute();
                trading.OnSignal("StopLossDollars").Buy().WithSize(PositionSize.Fixed(100)).WithStopLoss(StopLoss.Dollars(50)).Execute();
                trading.OnSignal("TrailingPercent").Buy().WithSize(PositionSize.Fixed(100)).WithStopLoss(StopLoss.TrailingPercent(3)).Execute();
                trading.OnSignal("TrailingDollars").Buy().WithSize(PositionSize.Fixed(100)).WithStopLoss(StopLoss.TrailingDollars(25)).Execute();
            })
            .BuildAsync();

        // Assert
        Assert.All(run.Signals, fired => Assert.Contains(fired.Signal, signals));
        Assert.All(run.Signals, fired => Assert.Empty(fired.DispatchFailures));
    }

    [Fact]
    public async Task FullWorkflow_NotificationRouting_AllPatterns()
    {
        // Arrange
        var rsi = new Rsi(14);
        var close = new Sma(1);
        var buy = Condition.When(rsi).CrossesAbove(30).Named("RSI Buy Signal");
        var sell = Condition.When(rsi).CrossesBelow(70).Named("RSI Sell Signal");
        var extreme = Condition.When(rsi).IsAbove(80).Named("Extreme Overbought");
        var everyBar = Condition.When(close).IsAbove(0).Named("Heartbeat");
        var buyRoute = new RecordingChannel();
        var rsiRoute = new RecordingChannel();
        var allRoute = new RecordingChannel();

        // Act
        using var run = await Builder().ConfigureIndicators(rsi).ConfigureSignals(buy, sell, extreme, everyBar)
            .ConfigureNotifications(notify =>
            {
                notify.Console();
                notify.OnSignal("RSI Buy Signal").SendConsole().SendTo(buyRoute);
                notify.OnSignal("RSI*").SendTo(rsiRoute);
                notify.OnSignal("*").SendTo(allRoute);
            })
            .BuildAsync();

        // Assert
        var last = run.Signals.Where(fired => fired.Index == run.BarCount - 1).Select(fired => fired.Name).ToArray();
        Assert.Equal(last, allRoute.Received.Select(sent => sent.Name));
        Assert.Equal(last.Where(name => name.StartsWith("RSI", StringComparison.Ordinal)), rsiRoute.Received.Select(sent => sent.Name));
        Assert.Equal(last.Where(name => name == "RSI Buy Signal"), buyRoute.Received.Select(sent => sent.Name));
    }

    [Fact]
    public async Task FullWorkflow_BacktestOptions_AllSettings()
    {
        // Arrange
        var rsi = new Rsi(14);

        // Act
        using var run = await Builder().ConfigureIndicators(rsi)
            .ConfigureBacktesting(new BacktestOptions
            {
                InitialCapital = 50000,
                SlippageModel = SlippageModel.Percent,
                SlippagePercent = 0.05,
                WarmupBars = 30
            })
            .BuildAsync();

        // Assert
        Assert.Equal(50000, run.Backtest.InitialCapital);
        Assert.Equal(50000, run.Backtest.FinalCapital);
    }

    [Fact]
    public void FullWorkflow_EmptyConfiguration_BuildsWithDefaults()
    {
        // Test that empty configuration still works
        var testData = CreateRealisticTestData(50);
        var stockData = new StockData(testData);
        var source = IndicatorDataSource.FromBatch(stockData);
        var builder = new StockIndicatorBuilder(source);

        // Act - No configuration at all
        using var runtime = builder.Build();

        // Assert - Should build with defaults
        Assert.NotNull(runtime);
    }

    [Fact]
    public async Task FullWorkflow_MinimalData_HandlesEdgeCases()
    {
        // Arrange - minimal data, just enough to warm up
        var rsi = new Rsi(14);
        var buy = Condition.When(rsi).CrossesAbove(30).Named("Buy");

        // Act
        using var run = await Builder(30).ConfigureIndicators(rsi).ConfigureSignals(buy).BuildAsync();

        // Assert
        Assert.Equal(30, run.BarCount);
        Assert.All(run.Signals, fired => Assert.Same(buy, fired.Signal));
    }

    private static StockIndicatorBuilder Builder(int bars = 252) => new StockIndicatorBuilder()
        .ConfigureSource(Bars.From(CreateRealisticTestData(bars), t => new Bar(t.Date, t.Open, t.High, t.Low, t.Close, t.Volume)));

    private sealed class RecordingChannel : INotificationChannel
    {
        public List<NotificationEvent> Received { get; } = new();

        public Task NotifyAsync(NotificationEvent notification, CancellationToken cancellationToken = default)
        {
            Received.Add(notification);
            return Task.CompletedTask;
        }
    }
}
