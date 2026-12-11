using FluentAssertions;
using OoplesFinance.StockIndicators.Builder;
using OoplesFinance.StockIndicators.Indicators;

namespace OoplesFinance.StockIndicators.Tests.Unit.ModelsTests;

/// <summary>
/// Multi-input: <c>new Correlation(60).Of(first, second)</c>. The inputs are components, so they are computed
/// once per run, either can be a caller's own indicator, and history and a live feed agree bit for bit.
/// </summary>
public sealed class PairIndicatorTests
{
    /// <summary>A caller's own single-series indicator: one candle field.</summary>
    private sealed class Field(CandlePriceField field) : IndicatorBase
    {
        public int Updates;

        protected internal override object? CreateState() => new State(this, field);

        private sealed class State(Field owner, CandlePriceField field) : IIndicatorState
        {
            public void Reset() { }

            public double Update(in Bar bar)
            {
                owner.Updates++;
                return field switch
                {
                    CandlePriceField.Open => bar.Open,
                    CandlePriceField.High => bar.High,
                    CandlePriceField.Low => bar.Low,
                    _ => bar.Close
                };
            }
        }
    }

    /// <summary>A caller's own two-input indicator: the first series less the second.</summary>
    private sealed class Spread : PairIndicatorBase
    {
        protected override IPairIndicatorState CreatePairState() => new State();

        private sealed class State : IPairIndicatorState
        {
            public void Reset() { }

            public double Update(double first, double second) => first - second;
        }
    }

    private static IReadOnlyList<Bar> Walk(int count = 120)
    {
        var bars = new List<Bar>(count);
        var start = new DateTime(2021, 1, 4, 14, 30, 0, DateTimeKind.Utc);
        for (var i = 0; i < count; i++)
        {
            // Deterministic and irregular: two incommensurate cycles, so neither field is a scaled copy of the other.
            var open = 100 + (5 * Math.Sin(i * 0.37)) + (0.25 * i);
            var close = open + (2 * Math.Cos(i * 0.91)) - (0.5 * Math.Sin(i * 0.13));
            bars.Add(new Bar(start.AddMinutes(i), open, Math.Max(open, close) + 1, Math.Min(open, close) - 1, close, 1000 + i));
        }

        return bars;
    }

    private static double[] History(IIndicator indicator, IReadOnlyList<Bar> bars, params IIndicator[] others)
    {
        using var run = new StockIndicatorBuilder()
            .ConfigureSource(Bars.From(bars))
            .ConfigureIndicators(others.Prepend(indicator))
            .BuildAsync().GetAwaiter().GetResult();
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
    public void CorrelationOfTwoSeriesMatchesTheSameWindowOverTwoFieldsBitForBit()
    {
        var bars = Walk();
        var correlation = new Correlation(20).Of(new Field(CandlePriceField.Open), new Field(CandlePriceField.Close));
        var reference = new WindowCorrelation(20, CandlePriceField.Open, CandlePriceField.Close, flatZero: true);

        var actual = History(correlation, bars);
        var expected = History(reference, bars);

        actual.Should().Equal(expected);
        actual.Take(19).Should().OnlyContain(v => v == 0, "the window is not full yet");
        actual.Skip(19).Should().Contain(v => Math.Abs(v) > 0.1);
    }

    [Fact]
    public void ASeriesCorrelatedWithItselfReadsExactlyOne()
    {
        var close = new Field(CandlePriceField.Close);
        var values = History(new Correlation(10).Of(close, close), Walk());
        values.Skip(9).Should().OnlyContain(v => v == 1);
    }

    [Fact]
    public async Task HistoryAndLiveAgreeBitForBit()
    {
        var bars = Walk();
        var history = History(new Correlation(15).Of(new Sma(3), new Field(CandlePriceField.Open)), bars);
        var live = await LiveAsync(new Correlation(15).Of(new Sma(3), new Field(CandlePriceField.Open)), bars);
        live.Should().Equal(history);
    }

    [Fact]
    public void ACallersOwnPairIndicatorReadsBothInputsPerBar()
    {
        var bars = Walk(30);
        var values = History(new Spread().Of(new Field(CandlePriceField.High), new Field(CandlePriceField.Low)), bars);
        values.Should().Equal(bars.Select(b => b.High - b.Low));
    }

    [Fact]
    public void AnInputSharedWithAnotherConfiguredIndicatorIsComputedOnce()
    {
        var bars = Walk(40);
        var open = new Field(CandlePriceField.Open);
        var correlation = new Correlation(5).Of(open, new Field(CandlePriceField.Close));
        History(correlation, bars, open, new Sma(4).Of(open));
        open.Updates.Should().Be(bars.Count);
    }

    [Fact]
    public void WarmupCountsFromTheLaterInput()
    {
        new Correlation(20).Of(new Sma(50), new Sma(5)).WarmupBars.Should().Be(19 + new Sma(50).WarmupBars);
    }

    [Fact]
    public void AnIndicatorCannotReadItself()
    {
        var correlation = new Correlation(5);
        var reader = new Sma(3).Of(correlation);
        var act = () => correlation.Of(reader, new Field(CandlePriceField.Close));
        act.Should().Throw<InvalidOperationException>().WithMessage("*computed from itself*");
    }

    [Fact]
    public void APairIndicatorWithoutInputsRefusesToBuild()
    {
        var act = () => History(new Correlation(5), Walk(10));
        act.Should().Throw<InvalidOperationException>().WithMessage("*Of(first, second)*");
    }

    [Fact]
    public void NullInputsAndShortWindowsAreRejected()
    {
        var correlation = new Correlation(5);
#pragma warning disable CS8625 // The null is the point of the test.
        ((Action)(() => correlation.Of(null, new Sma(2)))).Should().Throw<ArgumentNullException>();
        ((Action)(() => correlation.Of(new Sma(2), null))).Should().Throw<ArgumentNullException>();
#pragma warning restore CS8625
        ((Action)(() => _ = new Correlation(1))).Should().Throw<ArgumentOutOfRangeException>();
    }
}
