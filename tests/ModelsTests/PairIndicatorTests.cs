using FluentAssertions;
using OoplesFinance.StockIndicators.Builder;
using OoplesFinance.StockIndicators.Indicators;
using OoplesFinance.StockIndicators.Validation;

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

    /// <summary>The close, published as NaN for its first <c>startup</c> bars, as its startup contract allows.</summary>
    private sealed class LateClose(int startup) : IndicatorBase, IIndicatorStartupContract
    {
        public override int WarmupBars => startup;

        public IndicatorStartupPolicy StartupPolicy(int outputSlot) => IndicatorStartupPolicy.NaN;

        protected internal override object? CreateState() => new State(startup);

        private sealed class State(int startup) : IIndicatorState
        {
            private int _seen;

            public void Reset() => _seen = 0;

            public double Update(in Bar bar) => _seen++ < startup ? double.NaN : bar.Close;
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

    [Fact]
    public async Task NothingIsWarmedUpBeforeTheFirstFullWindow()
    {
        // Twenty bars make the first window of Correlation(20), so the run must not call the nineteenth ready.
        var correlation = new Correlation(20).Of(new CandleField(CandlePriceField.Close), new CandleField(CandlePriceField.Open));
        correlation.WarmupBars.Should().Be(20);

        var bars = Walk(40);
        var feed = Bars.Live();
        using var run = await new StockIndicatorBuilder().ConfigureSource(feed).ConfigureIndicators(correlation).BuildAsync();
        foreach (var bar in bars) feed.Publish(bar);
        feed.Complete();
        var published = new List<IBarSnapshot>();
        await foreach (var snapshot in run) published.Add(snapshot);

        published.Should().HaveCount(bars.Count - 19);
        published.Should().OnlyContain(snapshot => snapshot.IsWarmedUp);
        published[0][correlation].Should().NotBe(0, "the first published bar is the first full window");
    }

    [Fact]
    public void WarmupCountsTheBarOnWhichAnInputBecomesMeaningfulOnce()
    {
        // Sma(3) is first meaningful on the third bar, so Correlation(2) of it is first meaningful on the fourth.
        new Correlation(2).Of(new Sma(3), new CandleField(CandlePriceField.Close)).WarmupBars.Should().Be(4);
        new Correlation(int.MaxValue).Of(new Sma(3), new CandleField()).WarmupBars.Should().Be(int.MaxValue);
    }

    [Fact]
    public async Task AnInputThatStartsUpWithNaNIsCorrelatedFromItsFirstValue()
    {
        var bars = Walk(60);
        var history = History(new Correlation(10).Of(new LateClose(5), new CandleField(CandlePriceField.Open)), bars);
        var live = await LiveAsync(new Correlation(10).Of(new LateClose(5), new CandleField(CandlePriceField.Open)), bars);
        var reference = History(new Correlation(10).Of(new CandleField(CandlePriceField.Close), new CandleField(CandlePriceField.Open)),
            bars.Skip(5).ToList());

        history.Should().OnlyContain(v => double.IsFinite(v));
        history.Take(14).Should().OnlyContain(v => v == 0, "five bars have no close and nine more fill the window");
        history[14].Should().NotBe(0, "the fifteenth bar completes the first ten-pair window");
        // LateClose(5) declares five warm-up bars but, as its NaN startup contract allows, is NaN on all five
        // (indices 0-4), so its first value is index 5, not index 4 as an input meaningful on its fifth bar would
        // be. Ten pairs from index 5 end at index 14, the fifteenth bar: WarmupBars = 15. A warm-up of 14 would
        // mark index 13, whose window holds nine pairs and reads the startup zero, as warmed up.
        new Correlation(10).Of(new LateClose(5), new CandleField(CandlePriceField.Open)).WarmupBars.Should().Be(15);
        history.Skip(5).Should().Equal(reference);
        live.Should().Equal(history);
    }

    [Fact]
    public async Task ALiveRunPublishesNothingBeforeTheFirstFullWindowOfAnInputThatStartsUpWithNaN()
    {
        var bars = Walk(60);
        var correlation = new Correlation(10).Of(new LateClose(5), new CandleField(CandlePriceField.Open));
        var history = History(new Correlation(10).Of(new LateClose(5), new CandleField(CandlePriceField.Open)), bars);
        var feed = Bars.Live();
        using var run = await new StockIndicatorBuilder().ConfigureSource(feed).ConfigureIndicators(correlation).BuildAsync();
        foreach (var bar in bars) feed.Publish(bar);
        feed.Complete();

        var published = new List<IBarSnapshot>();
        await foreach (var snapshot in run) published.Add(snapshot);

        // Without PublishBeforeWarmup the first bar out is the fifteenth (index 14), whose window is full.
        published.Should().HaveCount(bars.Count - 14);
        published.Should().OnlyContain(snapshot => snapshot.IsWarmedUp);
        published[0][correlation].Should().Be(history[14]).And.NotBe(0);
    }

    [Fact]
    public async Task APairThatStartsUpWithNaNIsFiniteFromItsWarmUpAndNaNBefore()
    {
        // LateClose(5) is NaN on indices 0-4 and the spread passes that through, so under its NaN contract the
        // pair's first finite value, index 5, is its warm-up: NaN before it, finite from it, never a fault.
        var bars = Walk(30);
        var spread = new NaNSpread().Of(new LateClose(5), new CandleField(CandlePriceField.Open));
        spread.WarmupBars.Should().Be(5);

        var live = await LiveAsync(new NaNSpread().Of(new LateClose(5), new CandleField(CandlePriceField.Open)), bars);
        live.Take(5).Should().OnlyContain(v => double.IsNaN(v));
        live.Skip(5).Should().Equal(bars.Skip(5).Select(bar => bar.Close - bar.Open));
    }

    /// <summary>The spread, declaring the NaN startup its NaN-starting inputs give it.</summary>
    private sealed class NaNSpread : PairIndicatorBase, IIndicatorStartupContract
    {
        public IndicatorStartupPolicy StartupPolicy(int outputSlot) => IndicatorStartupPolicy.NaN;

        protected override IPairIndicatorState CreatePairState() => new State();

        private sealed class State : IPairIndicatorState
        {
            public void Reset() { }

            public double Update(double first, double second) => first - second;
        }
    }

    [Fact]
    public void PairsThatShareInputsMeasureTheirWarmUpOncePerPair()
    {
        // Each pair reads the two before it, so every input is reached along exponentially many paths.
        var counted = new List<CountingWarmup> { new(3), new(4) };
        IIndicator previous = counted[1], beforeThat = counted[0];
        for (var i = 0; i < 30; i++)
        {
            var next = new Correlation(2).Of(previous, beforeThat);
            beforeThat = previous;
            previous = next;
        }

        // Each step adds one bar to the deeper input: 4 + 30 * (2 - 1).
        previous.WarmupBars.Should().Be(34);
        // The first input is read by the first pair only, the second by the first two; every pair is measured
        // once, so nothing is read along the exponentially many paths through the pairs above.
        counted[0].Reads.Should().Be(1);
        counted[1].Reads.Should().Be(2);

        // The memory belongs to one walk: a second read walks again rather than reusing a stale answer.
        previous.WarmupBars.Should().Be(34);
        counted[0].Reads.Should().Be(2);
        counted[1].Reads.Should().Be(4);
    }

    /// <summary>The close, counting how often its warm-up is read.</summary>
    private sealed class CountingWarmup(int warmup) : IndicatorBase
    {
        public int Reads { get; private set; }

        public override int WarmupBars
        {
            get
            {
                Reads++;
                return warmup;
            }
        }

        protected internal override object? CreateState() => new State();

        private sealed class State : IIndicatorState
        {
            public void Reset() { }

            public double Update(in Bar bar) => bar.Close;
        }
    }

    [Fact]
    public void AnInputCannotBeMadeToReadThePairThatReadsIt()
    {
        var input = new Sma(3);
        var correlation = new Correlation(5).Of(input, new CandleField());
        var act = () => input.Of(correlation);
        act.Should().Throw<InvalidOperationException>().WithMessage("*computed from itself*");
    }

    [Fact]
    public void APairIndicatorRefusesASingleSourceItWouldIgnore()
    {
        var correlation = new Correlation(5).Of(new CandleField(), new CandleField(CandlePriceField.Open));
        correlation.Of(new Sma(2));
        var act = () => History(correlation, Walk(10));
        act.Should().Throw<InvalidOperationException>().WithMessage("*Of(first, second)*");
    }

    [Fact]
    public void EachCandleFieldCopiesItsOwnField()
    {
        var bars = Walk(30);
        History(new Spread().Of(new CandleField(CandlePriceField.High), new CandleField(CandlePriceField.Low)), bars)
            .Should().Equal(bars.Select(b => b.High - b.Low));
        History(new Spread().Of(new CandleField(CandlePriceField.Open), new CandleField(CandlePriceField.Close)), bars)
            .Should().Equal(bars.Select(b => b.Open - b.Close));
    }

    /// <summary>The close, except one bar that reads <c>bad</c> instead.</summary>
    private sealed class CloseWithGap(int at, double bad) : IndicatorBase
    {
        protected internal override object? CreateState() => new State(at, bad);

        private sealed class State(int at, double bad) : IIndicatorState
        {
            private int _seen;

            public void Reset() => _seen = 0;

            public double Update(in Bar bar) => _seen++ == at ? bad : bar.Close;
        }
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    public void AnInputThatGoesNonFiniteAfterWarmUpStopsTheRunInsteadOfReachingThePair(double bad)
    {
        // The output contract refuses the input's bar, so the correlation never measures it. (The pair's own
        // state also restarts its window on a non-finite pair, for an input whose contract lets one through.)
        var bars = Walk(60);
        foreach (var pair in new[]
        {
            new Correlation(10).Of(new CloseWithGap(30, bad), new CandleField(CandlePriceField.Open)),
            new Correlation(10).Of(new CandleField(CandlePriceField.Open), new CloseWithGap(30, bad)),
        })
        {
            var run = () => History(pair, bars);
            run.Should().Throw<IndicatorOutputException>().WithMessage("*CloseWithGap*bar 30*");
        }
    }

    [Fact]
    public void ASeriesAgainstItsNegationReadsExactlyMinusOne()
    {
        var close = new CandleField(CandlePriceField.Close);
        var values = History(new Correlation(10).Of(close, new Spread().Of(new Constant(0), close)), Walk());
        values.Skip(9).Should().OnlyContain(v => v == -1);
    }

    [Fact]
    public void AFlatSeriesReadsZeroWhereTheCorrelationIsUndefined()
    {
        var close = new CandleField(CandlePriceField.Close);
        History(new Correlation(10).Of(new Constant(3), close), Walk(40)).Should().OnlyContain(v => v == 0);
        History(new Correlation(10).Of(close, new Constant(3)), Walk(40)).Should().OnlyContain(v => v == 0);
        History(new Correlation(10).Of(new Constant(3), new Constant(4)), Walk(40)).Should().OnlyContain(v => v == 0);
    }

    [Fact]
    public void APairCannotReadItself()
    {
        var pair = new Correlation(5);
        var self = () => pair.Of(pair, new CandleField());
        self.Should().Throw<InvalidOperationException>();
        var viaInput = () => pair.Of(new Sma(3).Of(pair), new CandleField());
        viaInput.Should().Throw<InvalidOperationException>();
    }

    [Fact]
    public void OfKeepsTheCorrelationType()
    {
        Correlation chained = new Correlation(7).Of(new CandleField(), new CandleField(CandlePriceField.Open));
        chained.Length.Should().Be(7);
    }

    /// <summary>One value on every bar.</summary>
    private sealed class Constant(double value) : IndicatorBase
    {
        protected internal override object? CreateState() => new State(value);

        private sealed class State(double value) : IIndicatorState
        {
            public void Reset() { }

            public double Update(in Bar bar) => value;
        }
    }
}
