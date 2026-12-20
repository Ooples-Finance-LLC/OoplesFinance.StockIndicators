using OoplesFinance.StockIndicators.Builder;
using OoplesFinance.StockIndicators.Builder.Notifications;
using OoplesFinance.StockIndicators.Builder.Signals;
using OoplesFinance.StockIndicators.Indicators;
using Xunit;

namespace OoplesFinance.StockIndicators.Tests.ValidationTests;

/// <summary>
/// Tests for signals and notifications on a v2 run.
/// </summary>
public class SignalNotificationTests
{
    private static Bar[] CreateTestData()
    {
        var bars = new Bar[50];
        var baseDate = new DateTime(2024, 1, 1);
        var random = AiDotNet.Tensors.Helpers.RandomHelper.CreateSeededRandom(42);

        double price = 100;
        for (int i = 0; i < bars.Length; i++)
        {
            var change = (random.NextDouble() - 0.5) * 2;
            price = Math.Max(50, Math.Min(150, price + change));
            var high = price * (1 + random.NextDouble() * 0.02);
            var low = price * (1 - random.NextDouble() * 0.02);
            var open = low + random.NextDouble() * (high - low);
            var close = low + random.NextDouble() * (high - low);
            bars[i] = new Bar(baseDate.AddDays(i), open, high, low, close, 1000000 + random.Next(500000));
        }

        return bars;
    }

    private static StockIndicatorBuilder Builder() => new StockIndicatorBuilder().ConfigureSource(Bars.From(CreateTestData()));

    // The default cross, as v1.1.0 defined it: the bar the series reaches the line from below.
    private static bool CrossedAbove(ReadOnlySpan<double> series, ReadOnlySpan<double> line, int i) =>
        i > 0 && series[i - 1] - line[i - 1] < 0 && series[i] - line[i] >= 0;

    private static bool CrossedAbove(ReadOnlySpan<double> series, double level, int i) =>
        i > 0 && series[i - 1] < level && series[i] >= level;

    private static bool CrossedBelow(ReadOnlySpan<double> series, double level, int i) =>
        i > 0 && series[i - 1] > level && series[i] <= level;

    /// <summary>The bars a signal can be evaluated on: warmed up, and for a cross, after a warmed-up bar.</summary>
    private static async Task<HashSet<int>> WarmedAsync(IIndicatorRun run)
    {
        var warmed = new HashSet<int>();
        await foreach (var bar in run)
            if (bar.IsWarmedUp) warmed.Add(bar.Index);
        return warmed;
    }

    private static int[] FiredIndices(IIndicatorRun run, ISignal signal) =>
        run.Signals.Where(fired => ReferenceEquals(fired.Signal, signal)).Select(fired => fired.Index).ToArray();

    [Fact]
    public async Task SignalWhen_FiresOnlyWhereItsSeriesCrosses()
    {
        var rsi = new Rsi(14);
        var overbought = Condition.When(rsi).CrossesAbove(70).Named("RSI Overbought");
        var oversold = Condition.When(rsi).CrossesBelow(30).Named("RSI Oversold");

        using var run = await Builder().ConfigureIndicators(rsi).ConfigureSignals(overbought, oversold).BuildAsync();

        var values = run[rsi].ToArray();
        foreach (var fired in run.Signals)
            Assert.Equal(values[fired.Index], fired.Value);

        // Exactly the crossing bars - every one of them, not only that those reported cross.
        var warmed = await WarmedAsync(run);
        var candidates = warmed.Where(i => warmed.Contains(i - 1)).OrderBy(i => i).ToArray();
        var up = candidates.Where(i => CrossedAbove(values, 70, i)).ToArray();
        var down = candidates.Where(i => CrossedBelow(values, 30, i)).ToArray();
        Assert.NotEmpty(up.Concat(down));
        Assert.Equal(up, FiredIndices(run, overbought));
        Assert.Equal(down, FiredIndices(run, oversold));
    }

    [Fact]
    public async Task AllSignal_FiresOnlyWhenEveryConditionHolds()
    {
        var rsi = new Rsi(14);
        var macd = new Macd(12, 26, 9);
        var strongBuy = Condition.All(Condition.When(rsi).IsBelow(30), Condition.When(macd.Value).CrossesAbove(macd.Signal))
            .Named("Strong Buy Signal");

        using var run = await Builder().ConfigureIndicators(rsi, macd).ConfigureSignals(strongBuy).BuildAsync();

        Assert.All(run.Signals, fired => Assert.Equal("Strong Buy Signal", fired.Name));
        var values = run[rsi].ToArray();
        var macdValue = run[macd.Value].ToArray();
        var macdSignal = run[macd.Signal].ToArray();
        var warmed = await WarmedAsync(run);
        var expected = warmed.Where(i => warmed.Contains(i - 1)).OrderBy(i => i)
            .Where(i => values[i] <= 30 && CrossedAbove(macdValue, macdSignal, i)).ToArray();
        Assert.Equal(expected, FiredIndices(run, strongBuy));
    }

    [Fact]
    public async Task AllSignal_LevelsFireOnTheFirstBarBothHold()
    {
        var rsi = new Rsi(14);
        var sma = new Sma(20);
        var bullish = Condition.All(Condition.When(rsi).IsAbove(50), Condition.When(sma).IsAbove(100)).Named("Bullish Trend");

        using var run = await Builder().ConfigureIndicators(rsi, sma).ConfigureSignals(bullish).BuildAsync();

        var warmedUp = new List<int>();
        await foreach (var bar in run)
            if (bar.IsWarmedUp) warmedUp.Add(bar.Index);
        bool Holds(int i) => run[rsi][i] > 50 && run[sma][i] > 100;
        var expected = warmedUp.Where(i => Holds(i) && (i == warmedUp[0] || !Holds(i - 1))).ToArray();
        Assert.Equal(expected, run.Signals.Select(fired => fired.Index).ToArray());
    }

    [Fact]
    public async Task NotificationCatalog_Console_BuildsWithoutSignals()
    {
        var rsi = new Rsi(14);
        using var run = await Builder().ConfigureIndicators(rsi).ConfigureNotifications(notify => notify.Console()).BuildAsync();

        Assert.Empty(run.Signals);
        Assert.Equal(50, run[rsi].Length);
    }

    [Fact]
    public async Task NotificationCatalog_WebSocket_BuildsWithoutSignals()
    {
        var rsi = new Rsi(14);
        using var run = await Builder().ConfigureIndicators(rsi)
            .ConfigureNotifications(notify => notify.WebSocket("ws://localhost:8080/signals")).BuildAsync();

        Assert.Empty(run.Signals);
    }

    [Fact]
    public async Task NotificationCatalog_OnSignal_RoutesOnlyMatchingNames()
    {
        var close = new Sma(1);
        var last = CreateTestData()[49].Close;
        var matching = Condition.When(close).IsBetween(last - 1e-9, last + 1e-9).Named("RSI Overbought");
        var other = Condition.When(close).IsBetween(last - 1e-9, last + 1e-9).Named("Something Else");
        var routed = new RecordingChannel();

        using var run = await Builder().ConfigureIndicators(close).ConfigureSignals(matching, other)
            .ConfigureNotifications(notify => notify.OnSignal("RSI Overbought").SendTo(routed)).BuildAsync();

        // Both fire on the last bar, the only bar a history notifies, and only the named one is routed.
        Assert.Contains(run.Signals, fired => fired.Index == 49 && ReferenceEquals(fired.Signal, matching));
        var sent = Assert.Single(routed.Received);
        Assert.Equal("RSI Overbought", sent.Name);
    }

    [Fact]
    public void NotificationRoute_Matches_ExactName()
    {
        var route = new NotificationRoute { SignalPattern = "RSI Overbought" };
        Assert.True(route.Matches(new NotificationEvent(null, "RSI Overbought", 75.5, DateTime.Now)));
    }

    [Fact]
    public void NotificationRoute_Matches_WildcardPattern()
    {
        var route = new NotificationRoute { SignalPattern = "RSI*" };
        Assert.True(route.Matches(new NotificationEvent(null, "RSI Overbought", 75.5, DateTime.Now)));
    }

    [Fact]
    public void NotificationRoute_Matches_StarWildcard()
    {
        var route = new NotificationRoute { SignalPattern = "*" };
        Assert.True(route.Matches(new NotificationEvent(null, "Any Signal Name", 50.0, DateTime.Now)));
    }

    [Fact]
    public void NotificationRoute_DoesNotMatch_DifferentName()
    {
        var route = new NotificationRoute { SignalPattern = "RSI Overbought" };
        Assert.False(route.Matches(new NotificationEvent(null, "MACD Cross", 0.5, DateTime.Now)));
    }

    [Fact]
    public void NotificationRoute_Matches_BySignalObject()
    {
        var close = new Sma(1);
        var signal = Condition.When(close).IsAbove(1);
        var lookalike = Condition.When(close).IsAbove(1);
        var route = new NotificationRoute { Signals = new List<ISignal> { signal } };

        Assert.True(route.Matches(new NotificationEvent(signal, "Some Signal", 1.0, DateTime.Now)));
        Assert.False(route.Matches(new NotificationEvent(lookalike, "Some Signal", 1.0, DateTime.Now)));
        Assert.False(route.Matches(new NotificationEvent(null, "Some Signal", 1.0, DateTime.Now)));
    }

    [Fact]
    public void WebSocketOptions_DefaultValues_AreCorrect()
    {
        var options = new WebSocketOptions();

        Assert.Equal(5000, options.ReconnectIntervalMs);
        Assert.True(options.AutoReconnect);
        Assert.Equal(10, options.MaxReconnectAttempts);
        Assert.Null(options.Uri);
        Assert.Null(options.Headers);
    }

    [Fact]
    public async Task NotificationRouteBuilder_SendWebSocket_SendsNothingWhenNothingFires()
    {
        var rsi = new Rsi(14);
        var never = Condition.When(rsi).CrossesAbove(1000).Named("Test Signal");

        using var run = await Builder().ConfigureIndicators(rsi).ConfigureSignals(never)
            .ConfigureNotifications(notify => notify.OnSignal(never).SendWebSocket("ws://localhost:8080")).BuildAsync();

        Assert.Empty(run.Signals);
    }

    [Fact]
    public async Task AnySignal_FiresWhenEitherConditionStartsToHold()
    {
        var rsi = new Rsi(14);
        var sma = new Sma(20);
        var entry = Condition.Any(Condition.When(rsi).IsAbove(70), Condition.When(sma).CrossesAbove(100)).Named("Entry Signal");

        using var run = await Builder().ConfigureIndicators(rsi, sma).ConfigureSignals(entry).BuildAsync();

        // Fires on the first bar of each run of bars where either holds.
        var rsiValues = run[rsi].ToArray();
        var smaValues = run[sma].ToArray();
        var warmed = await WarmedAsync(run);
        var expected = new List<int>();
        var held = false;
        foreach (var i in warmed.OrderBy(i => i))
        {
            var holds = rsiValues[i] >= 70 || (warmed.Contains(i - 1) && CrossedAbove(smaValues, 100, i));
            if (holds && !held) expected.Add(i);
            held = holds;
        }

        Assert.Equal(expected, FiredIndices(run, entry));
    }

    [Fact]
    public void ConsoleNotificationChannel_NotifyAsync_WritesToConsole()
    {
        var channel = new ConsoleNotificationChannel();
        var notification = new NotificationEvent(Condition.When(new Sma(1)).IsAbove(1), "Test Signal", 42.5,
            new DateTime(2024, 1, 15, 10, 30, 0));

        Assert.True(channel.NotifyAsync(notification).IsCompletedSuccessfully);
    }

    [Fact]
    public void NotificationEvent_Properties_AreSetCorrectly()
    {
        var signal = Condition.When(new Sma(1)).IsAbove(1);
        var timestamp = new DateTime(2024, 6, 15, 14, 30, 0);

        var notification = new NotificationEvent(signal, "Buy Signal", 75.5, timestamp);

        Assert.Same(signal, notification.Signal);
        Assert.Equal("Buy Signal", notification.Name);
        Assert.Equal(75.5, notification.Value);
        Assert.Equal(timestamp, notification.Timestamp);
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
}
