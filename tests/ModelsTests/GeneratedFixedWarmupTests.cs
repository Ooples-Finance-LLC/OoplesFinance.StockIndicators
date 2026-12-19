using FluentAssertions;
using OoplesFinance.StockIndicators.Builder;
using OoplesFinance.StockIndicators.Indicators;

namespace OoplesFinance.StockIndicators.Tests.Unit.ModelsTests;

/// <summary>
/// WarmupBars counts bars, as an Sma(n) is ready on its n-th: on a constant series a finite filter is exactly
/// the input from its warm-up bar on, and not on the bar before it.
/// </summary>
public sealed class GeneratedFixedWarmupTests
{
    private static IReadOnlyList<Bar> Constant(int count)
    {
        var start = new DateTime(2021, 1, 4, 14, 30, 0, DateTimeKind.Utc);
        return Enumerable.Range(0, count).Select(i => new Bar(start.AddMinutes(i), 1, 1, 1, 1, 1000)).ToList();
    }

    public static TheoryData<string> FiniteFilters() => new() { "fir", "spencer15", "spencer21", "alpha" };

    private static IIndicator Create(string name) => name switch
    {
        "fir" => new EhlersFiniteImpulseResponseFilter(),
        "spencer15" => new Spencer15PointMovingAverage(),
        "spencer21" => new Spencer21PointMovingAverage(),
        _ => new AlphaDecreasingEma(),
    };

    [Theory]
    [MemberData(nameof(FiniteFilters))]
    public async Task AFiniteFilterIsTheInputFromItsWarmupBarAndNotBefore(string name)
    {
        var indicator = Create(name);
        var warmup = indicator.WarmupBars;
        using var run = await new StockIndicatorBuilder().ConfigureSource(Bars.From(Constant(warmup + 5)))
            .ConfigureIndicators(indicator).BuildAsync();
        var values = run[indicator].ToArray();

        values.Skip(warmup - 1).Should().OnlyContain(v => Math.Abs(v - 1) < 1e-12, "the filter has a full history");
        Math.Abs(values[warmup - 2] - 1).Should().BeGreaterThan(1e-12, "the bar before warm-up is still incomplete");
    }

    /// <summary>
    /// Cumulative indicators whose only length had no effect: VWAP and the step filter are the first bar's price
    /// on that bar, and CVI and Williams A/D first move on the second bar, when a close has one before it.
    /// </summary>
    [Fact]
    public async Task ACumulativeIndicatorWarmsUpOnTheFirstBarItsValueReads()
    {
        var start = new DateTime(2021, 1, 4, 14, 30, 0, DateTimeKind.Utc);
        var bars = Enumerable.Range(0, 6).Select(i => new Bar(start.AddMinutes(i), 10 + i, 11 + i, 9 + i, 10 + i, 1000)).ToList();
        var vwap = new Vwap(); var step = new SettingLessTrendStepFiltering();
        var cvi = new CumulativeVolumeIndex(); var wad = new WilliamsAccumulationDistribution();
        using var run = await new StockIndicatorBuilder().ConfigureSource(Bars.From(bars)).ConfigureIndicators(vwap, step, cvi, wad).BuildAsync();

        vwap.WarmupBars.Should().Be(1); step.WarmupBars.Should().Be(1); cvi.WarmupBars.Should().Be(2); wad.WarmupBars.Should().Be(2);
        run[vwap].ToArray()[0].Should().Be(10, "the first typical price is (11 + 9 + 10) / 3");
        run[step].ToArray()[0].Should().Be(10, "the step filter starts at the first price");
        run[cvi].ToArray()[0].Should().Be(0); run[cvi].ToArray()[1].Should().Be(1000, "the second close is up on volume 1000");
        run[wad].ToArray()[0].Should().Be(0); run[wad].ToArray()[1].Should().Be(1, "close 11 less min(low 10, previous close 10)");
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(5)]
    public void AFractalWaitsForTheBarsEitherSideOfItsCandidate(int length)
    {
        new WilliamsFractals(length).WarmupBars.Should().Be(length + 3);
        new WilliamsFractalsUp(length).WarmupBars.Should().Be(length + 3);
        new WilliamsFractalsDown(length).WarmupBars.Should().Be(length + 3);
    }

    [Fact]
    public void AFractalWarmupSaturatesRatherThanOverflowing() =>
        new WilliamsFractals(int.MaxValue).WarmupBars.Should().Be(int.MaxValue);

    [Fact]
    public async Task TrendScoreBelowItsFirstLookbackScoresZeroLiveAsInBatch()
    {
        // The score sums lookbacks 11 through length, an empty range below 11.
        var bars = Constant(14).Select((b, i) => new Bar(b.Time, 1 + i, 1 + i, 1 + i, 1 + i, b.Volume)).ToList();
        var indicator = new TrendScore(10);
        using var history = await new StockIndicatorBuilder().ConfigureSource(Bars.From(bars)).ConfigureIndicators(indicator).BuildAsync();
        history[indicator].ToArray().Should().OnlyContain(v => v == 0);

        var feed = Bars.Live();
        using var live = await new StockIndicatorBuilder().ConfigureSource(feed).PublishBeforeWarmup()
            .ConfigureIndicators(indicator).BuildAsync();
        foreach (var bar in bars) feed.Publish(bar);
        feed.Complete();
        var streamed = new List<double>();
        await foreach (var snapshot in live) streamed.Add(snapshot[indicator]);
        streamed.Should().Equal(history[indicator].ToArray());
    }

    [Fact]
    public async Task OneBarAroonMatchesBatchLive()
    {
        var bars = Constant(4).Select((b, i) => new Bar(b.Time, 1 + i, 1 + i, 1 + i, 1 + i, b.Volume)).ToList();
        var indicator = new Aroon(1);
        using var history = await new StockIndicatorBuilder().ConfigureSource(Bars.From(bars)).ConfigureIndicators(indicator).BuildAsync();

        var feed = Bars.Live();
        using var live = await new StockIndicatorBuilder().ConfigureSource(feed).PublishBeforeWarmup()
            .ConfigureIndicators(indicator).BuildAsync();
        foreach (var bar in bars) feed.Publish(bar);
        feed.Complete();
        var streamed = new List<double>();
        await foreach (var snapshot in live) streamed.Add(snapshot[indicator]);
        streamed.Should().Equal(history[indicator].ToArray());
        streamed.Skip(1).Should().OnlyContain(v => v == 100, "a rising close is a new high every bar");
    }
}
