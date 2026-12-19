using FluentAssertions;
using OoplesFinance.StockIndicators.Builder;
using OoplesFinance.StockIndicators.Builder.Signals;
using OoplesFinance.StockIndicators.Indicators;

namespace OoplesFinance.StockIndicators.Tests.Unit.ModelsTests;

/// <summary>
/// Knobs the typed indicators expose: each is honoured on every route, live and composed, and counted in
/// the warm-up.
/// </summary>
public sealed class TypedKnobReviewTests
{
    private static IReadOnlyList<Bar> Closes(params double[] closes)
    {
        var start = new DateTime(2021, 1, 4, 14, 30, 0, DateTimeKind.Utc);
        return closes.Select((close, i) => new Bar(start.AddMinutes(i), close, close + 1, close - 1, close, 1000 + i)).ToList();
    }

    private static async Task<double[]> HistoryAsync(IIndicator indicator, IReadOnlyList<Bar> bars)
    {
        using var run = await new StockIndicatorBuilder().ConfigureSource(Bars.From(bars)).ConfigureIndicators(indicator).BuildAsync();
        return run[indicator].ToArray();
    }

    private static async Task<double[]> LiveAsync(IIndicator indicator, IReadOnlyList<Bar> bars)
    {
        var feed = Bars.Live();
        using var run = await new StockIndicatorBuilder().ConfigureSource(feed).PublishBeforeWarmup()
            .ConfigureIndicators(indicator).BuildAsync();
        foreach (var bar in bars) feed.Publish(bar);
        feed.Complete();
        var values = new List<double>();
        await foreach (var snapshot in run) values.Add(snapshot[indicator]);
        return values.ToArray();
    }

    [Fact]
    public async Task DmiStochasticOverOneBarMatchesBatchLive()
    {
        var bars = Closes(10, 9, 11, 8, 12, 7, 13);
        var history = await HistoryAsync(new DMIStochastic(length: 1, length2: 1, length3: 1, length4: 1), bars);
        var live = await LiveAsync(new DMIStochastic(length: 1, length2: 1, length3: 1, length4: 1), bars);
        live.Should().Equal(history);
        history.Should().Contain(v => v != 0, "the batch's range spans at least two bars");
    }

    [Fact]
    public async Task AnAverageWithAKnobAwayFromItsDefaultKeepsItAsAComponent()
    {
        var bars = Closes(50, 52, 51, 55, 53, 57, 56, 60);
        var alone = await HistoryAsync(new DoubleExponentialSmoothing(alpha: 1, gamma: 0), bars);
        var bands = new BollingerBands(2, 2, new DoubleExponentialSmoothing(alpha: 1, gamma: 0));

        // The knob must never be dropped silently. The graph route honours it where the average can run a bar at
        // a time; double smoothing cannot yet, so the build refuses rather than answering with the default.
        IIndicatorRun? run = null;
        try
        {
            run = await new StockIndicatorBuilder().ConfigureSource(Bars.From(bars)).ConfigureIndicators(bands).BuildAsync();
        }
        catch (NotSupportedException)
        {
            return;
        }

        using (run)
        {
            run[bands.Middle].ToArray().Should().Equal(alone);
        }
    }

    [Fact]
    public void AnUnsetNullableLengthCountsAtItsResolvedValueInTheWarmup()
    {
        new PriceVolumeOscillator(2, length2: 100).WarmupBars.Should().BeGreaterThanOrEqualTo(100);
        new PriceVolumeOscillator(2).WarmupBars.Should().BeGreaterThanOrEqualTo(14, "an unset length2 resolves to 14");
    }

    [Fact]
    public async Task AFailedSignalBuildReportsNoExecution()
    {
        var bars = Closes(1, 2, 3, 4, 5);
        var builder = new StockIndicatorBuilder().ConfigureSource(Bars.From(bars)).ConfigureIndicators(new Sma(2));
        using (await builder.BuildAsync())
        {
        }

        builder.LastExecution.Should().NotBeNull();
        var sma = new Sma(2);
        builder.ConfigureHistory(IndicatorHistoryMode.LatestOnly).ConfigureSignals(Condition.When(sma).IsAbove(1));
        await builder.Invoking(b => b.BuildAsync()).Should().ThrowAsync<NotSupportedException>();
        builder.LastExecution.Should().BeNull();
    }

    [Fact]
    public void ACorrelationKeepsItsDefaultLength() => new Correlation().Length.Should().Be(20);
}
