using OoplesFinance.StockIndicators.Builder;
using System.Runtime.CompilerServices;
using OoplesFinance.StockIndicators.Indicators;

namespace OoplesFinance.StockIndicators.Tests.Unit.StreamingTests;

/// <summary>
/// Component substitution against a source that has not run out. Every value a live run publishes for an
/// indicator handed its averages as components must be the value the finite source computes for the same
/// bars, bar by bar and bit for bit.
/// </summary>
public sealed class ComponentSubstitutionStreamingParityTests
{
    /// <summary>
    /// A caller's own exponential average, written from scratch rather than borrowed from the library, so
    /// nothing can collapse it into a MovingAvgType.
    /// </summary>
    private sealed class CallerEma(int length) : IndicatorBase, IMovingAverage
    {
        public override int WarmupBars => length;

        protected internal override object? CreateState() => new State(2d / (length + 1));

        private sealed class State(double alpha) : IIndicatorState
        {
            private double _previous;
            private bool _seeded;

            public void Reset()
            {
                _previous = 0;
                _seeded = false;
            }

            public double Update(in Bar bar)
            {
                _previous = _seeded ? alpha * bar.Close + (1 - alpha) * _previous : bar.Close;
                _seeded = true;
                return _previous;
            }
        }
    }

    public static TheoryData<string> Cases() => new()
    {
        "BollingerBands with Hma",
        "BollingerBands with a caller's average",
        "AwesomeOscillator with two built-in stages",
        "AwesomeOscillator with a caller's slow stage",
        "Rsi with second and third averages",
        "Rsi with a caller's averages",
        "Ppo with three stages",
        "StochasticOscillator with two stages",
        "TrueStrengthIndex with five stages",
    };

    private static IIndicator Create(string name) => name switch
    {
        "BollingerBands with Hma" => new BollingerBands(20, 2, average: new Hma(20)),
        "BollingerBands with a caller's average" => new BollingerBands(20, 2, average: new CallerEma(20)),
        "AwesomeOscillator with two built-in stages" => new AwesomeOscillator(5, new Sma(3), new Sma(11)),
        "AwesomeOscillator with a caller's slow stage" => new AwesomeOscillator(5, new Sma(5), new CallerEma(34)),
        "Rsi with second and third averages" => new Rsi(14, new Wwma(14), new Ema(14), new Sma(9)),
        "Rsi with a caller's averages" => new Rsi(14, new CallerEma(14), new CallerEma(14), new Sma(9)),
        "Ppo with three stages" => new Ppo(12, 26, new Ema(12), 9, new CallerEma(26), new Sma(9)),
        "StochasticOscillator with two stages" =>
            new StochasticOscillator(14, 3, 3, new Sma(3), new CallerEma(3)),
        "TrueStrengthIndex with five stages" => new TrueStrengthIndex(25, 13, 7,
            new Ema(25), new CallerEma(13), new Ema(25), new CallerEma(13), new Sma(7)),
        _ => throw new ArgumentOutOfRangeException(nameof(name), name, "No such case."),
    };

    [Theory]
    [MemberData(nameof(Cases))]
    public async Task EveryStreamedValueIsTheBatchValue(string name)
    {
        var indicator = Create(name);
        var bars = Walk(160);
        var expected = await BatchAsync(indicator, bars);

        var feed = Bars.Live();
        using var live = await new StockIndicatorBuilder().ConfigureSource(feed).PublishBeforeWarmup()
            .ConfigureIndicators(indicator).BuildAsync();
        foreach (var bar in bars) feed.Publish(bar);
        feed.Complete();

        var streamed = await DrainAsync(live, indicator);
        AssertSame(indicator, expected, streamed, 0);
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public async Task WarmingFromHistoryContinuesTheBatchValues(string name)
    {
        var indicator = Create(name);
        var bars = Walk(160);
        var expected = await BatchAsync(indicator, bars);
        const int warmup = 100;

        var feed = Bars.Live();
        using var live = await new StockIndicatorBuilder().PublishBeforeWarmup()
            .ConfigureSource(feed.WarmedWith(bars.Take(warmup).ToArray()))
            .ConfigureIndicators(indicator).BuildAsync();
        foreach (var bar in bars.Skip(warmup)) feed.Publish(bar);
        feed.Complete();

        var streamed = await DrainAsync(live, indicator);
        AssertSame(indicator, expected, streamed, warmup);
    }

    public static TheoryData<string> ChainedCases() => new()
    {
        "Atr chained to a rate of change",
        "Atr with a caller's average, chained to a rate of change",
        "StochasticOscillator with two stages, chained to a rate of change",
    };

    // A rate of change is a few percent, far outside every candle's range near 100, so the chained series is
    // its own scale and its range comes from it rather than from the candle.
    private static IIndicator CreateChained(string name) => name switch
    {
        "Atr chained to a rate of change" => new Atr(14).Of(new Roc(1)),
        "Atr with a caller's average, chained to a rate of change" => new Atr(14, new CallerEma(14)).Of(new Roc(1)),
        "StochasticOscillator with two stages, chained to a rate of change" =>
            new StochasticOscillator(14, 3, 3, new Sma(3), new CallerEma(3)).Of(new Roc(1)),
        _ => throw new ArgumentOutOfRangeException(nameof(name), name, "No such case."),
    };

    [Theory]
    [MemberData(nameof(ChainedCases))]
    public async Task AChainedParentStreamsTheBatchValues(string name)
    {
        var indicator = CreateChained(name);
        var bars = Walk(160);
        var expected = await BatchAsync(indicator, bars);
        var streamed = await LiveAsync(indicator, bars);
        AssertSame(indicator, expected, streamed, 0);
    }

    [Fact]
    public async Task DistinctDidiStagesBindToTheSameRolesLiveAsInBatch()
    {
        // Three different averages, so a live run that hands the short stage the medium average's role
        // publishes different numbers from the batch. The first is not a simple average: Didi keeps its own
        // rounded window for that type and would refuse the substitution live instead.
        var indicator = new DidiIndex(3, 8, 20, new Ema(3), new CallerEma(8), new Sma(20));
        var bars = Walk(160);
        var expected = await BatchAsync(indicator, bars);
        var streamed = await LiveAsync(indicator, bars);
        AssertSame(indicator, expected, streamed, 0);
    }

    /// <summary>An identity average that, standing alone, only accepts a positive close.</summary>
    private sealed class PositiveIdentity : IndicatorBase, IMovingAverage,
        OoplesFinance.StockIndicators.Validation.IIndicatorInputDomainContract
    {
        public override int WarmupBars => 1;

        public OoplesFinance.StockIndicators.Validation.IndicatorInputDomain InputDomain =>
            OoplesFinance.StockIndicators.Validation.IndicatorInputDomain.PositiveClose;

        protected internal override object? CreateState() => new State();

        private sealed class State : IIndicatorState
        {
            public void Reset() { }

            public double Update(in Bar bar) => bar.Close;
        }
    }

    [Fact]
    public async Task APrivateSubstituteIsValidatedOnTheSeriesItSmoothsNotOnTheBars()
    {
        // Prices below zero, true ranges of two: the average only ever sees the true range, which is positive,
        // so both routes accept these bars and agree.
        var bars = Enumerable.Range(0, 40).Select(i =>
        {
            var close = -10 - Math.Sin(i * .4);
            return new Bar(DateTime.UnixEpoch.AddMinutes(i), close, close + 1, close - 1, close, 1000);
        }).ToArray();
        var indicator = new Atr(14, new PositiveIdentity());
        var expected = await BatchAsync(indicator, bars);
        var streamed = await LiveAsync(indicator, bars);
        AssertSame(indicator, expected, streamed, 0);
    }

    [Fact]
    public async Task AnAverageAlsoConfiguredAloneIsStillValidatedOnTheBars()
    {
        var bars = Enumerable.Range(0, 40).Select(i =>
            new Bar(DateTime.UnixEpoch.AddMinutes(i), -10, -9, -11, -10, 1000)).ToArray();
        var average = new PositiveIdentity();
        var build = () => new StockIndicatorBuilder().ConfigureSource(Bars.From(bars))
            .ConfigureIndicators(new Atr(14, average), average).BuildAsync();
        await build.Should().ThrowAsync<ArgumentException>();
    }

    [Fact]
    public async Task TheCallersAverageChangesTheAnswer()
    {
        // Parity alone would pass if both runs dropped the component; the substituted stage must matter.
        var bars = Walk(160);
        var named = await BatchAsync(new AwesomeOscillator(5, new Sma(5), new Sma(34)), bars);
        var indicator = new AwesomeOscillator(5, new Sma(5), new CallerEma(34));
        var substituted = await BatchAsync(indicator, bars);

        substituted[indicator.Outputs[0]].Skip(40).Should()
            .NotEqual(named.Values.First().Skip(40), "the caller's slow stage is not a simple average");
    }

    /// <summary>An exponential average that counts every bar its state is asked to take.</summary>
    private sealed class CountingEma(int length, StrongBox<long> updates) : IndicatorBase, IMovingAverage
    {
        public override int WarmupBars => length;

        protected internal override object? CreateState() => new State(2d / (length + 1), updates);

        private sealed class State(double alpha, StrongBox<long> updates) : IIndicatorState
        {
            private double _previous;
            private bool _seeded;

            public void Reset()
            {
                _previous = 0;
                _seeded = false;
            }

            public double Update(in Bar bar)
            {
                updates.Value++;
                _previous = _seeded ? alpha * bar.Close + (1 - alpha) * _previous : bar.Close;
                _seeded = true;
                return _previous;
            }
        }
    }

    [Theory]
    [InlineData(10_000)]
    [InlineData(20_000)]
    public async Task EachComponentAdvancesOncePerBar(int count)
    {
        // An operation count rather than a clock: replaying the history on every bar would make these
        // n(n+1)/2 per component - 50 million at 10,000 bars - where a bar at a time is exactly n.
        var slow = new StrongBox<long>();
        var signal = new StrongBox<long>();
        var indicator = new Ppo(12, 26, new Ema(12), 9, new CountingEma(26, slow), new CountingEma(9, signal));
        var bars = Walk(count);

        // Room for every bar, so publishing them all before draining cannot block on a full feed.
        var feed = new LiveBarSource(count);
        using var live = await new StockIndicatorBuilder().ConfigureSource(feed).PublishBeforeWarmup()
            .ConfigureIndicators(indicator).BuildAsync();
        foreach (var bar in bars) feed.Publish(bar);
        feed.Complete();
        var published = 0;
        await foreach (var _ in live) published++;

        published.Should().Be(count);
        slow.Value.Should().Be(count, "the slow stage takes each bar once");
        signal.Value.Should().Be(count, "the signal stage takes each bar once");
    }

    private static async Task<Dictionary<IIndicatorOutput, double[]>> BatchAsync(IIndicator indicator,
        IReadOnlyList<Bar> bars)
    {
        using var history = await new StockIndicatorBuilder().ConfigureSource(Bars.From(bars))
            .ConfigureIndicators(indicator).BuildAsync();
        return indicator.Outputs.ToDictionary(output => output, output => history[output].ToArray());
    }

    private static async Task<Dictionary<IIndicatorOutput, List<double>>> DrainAsync(IIndicatorRun run,
        IIndicator indicator)
    {
        var streamed = indicator.Outputs.ToDictionary(output => output, _ => new List<double>());
        await foreach (var snapshot in run)
        {
            foreach (var output in indicator.Outputs) streamed[output].Add(snapshot[output]);
        }

        return streamed;
    }

    private static void AssertSame(IIndicator indicator, Dictionary<IIndicatorOutput, double[]> expected,
        Dictionary<IIndicatorOutput, List<double>> streamed, int skip)
    {
        foreach (var output in indicator.Outputs)
        {
            var batch = expected[output].Skip(skip).ToArray();
            batch.Should().Contain(value => !double.IsNaN(value) && Math.Abs(value) > 1e-9,
                "a series of zeros would agree with anything");
            streamed[output].Should().Equal(batch,
                indicator.GetType().Name + " slot " + output + " must stream what the batch computes");
        }
    }

    private static Bar[] Walk(int count) => Enumerable.Range(0, count).Select(i =>
    {
        var close = 100 + 6 * Math.Sin(i * .23) + 2.5 * Math.Cos(i * .71) + .05 * i;
        var open = close - 1.1 * Math.Sin(i * .37);
        var high = Math.Max(open, close) + 1 + .6 * Math.Abs(Math.Sin(i * .19));
        var low = Math.Min(open, close) - 1 - .5 * Math.Abs(Math.Cos(i * .29));
        return new Bar(DateTime.UnixEpoch.AddMinutes(i), open, high, low, close, 1000 + 40 * (i % 9));
    }).ToArray();
    private static Bar Flat(int i, double close) =>
        new(DateTime.UnixEpoch.AddMinutes(i), close, close + 1, close - 1, close, 1000);

    private static async Task<Dictionary<IIndicatorOutput, List<double>>> LiveAsync(IIndicator indicator, Bar[] bars)
    {
        var feed = Bars.Live();
        using var live = await new StockIndicatorBuilder().ConfigureSource(feed).PublishBeforeWarmup()
            .ConfigureIndicators(indicator).BuildAsync();
        foreach (var bar in bars) feed.Publish(bar);
        feed.Complete();
        return await DrainAsync(live, indicator);
    }

    /// <summary>A parent that smooths twice each close through the one average it is handed.</summary>
    private sealed class DoublingParent : OoplesFinance.StockIndicators.Streaming.IStreamingIndicatorState, IDisposable
    {
        private readonly OoplesFinance.StockIndicators.Streaming.IMovingAverageSmoother _average =
            OoplesFinance.StockIndicators.Streaming.MovingAverageSmootherFactory.Create(MovingAvgType.SimpleMovingAverage, 2);
        public IndicatorName Name => IndicatorName.SimpleMovingAverage;
        public void Reset() => _average.Reset();
        public OoplesFinance.StockIndicators.Streaming.StreamingIndicatorStateResult Update(OoplesFinance.StockIndicators.Streaming.OhlcvBar bar,
            bool isFinal, bool includeOutputs) => new(_average.Next(2 * bar.Close, isFinal), null);
        public void Dispose() => _average.Dispose();
    }

    /// <summary>
    /// VWAP's state reads the typical price by default. As a component it must average the value it is handed,
    /// which arrives as the bar's close, as the finite route runs it over that series: here twice the close, so
    /// on equal volumes the component is the running mean of 2, 4, 6, not of the bars' typical prices.
    /// </summary>
    [Fact]
    public void AComponentThatReadsAnotherSeriesByDefaultAveragesTheValueItIsHanded()
    {
        using var state = OoplesFinance.StockIndicators.Builder.ComponentSubstitutionState.TryCreate(new Rsi(14, new CallerEma(3)),
            _ => new OoplesFinance.StockIndicators.Streaming.VolumeWeightedAveragePriceState(), () => new DoublingParent(), out var refusal)
            ?? throw new InvalidOperationException(refusal);
        var start = new DateTime(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var values = new[] { 1d, 2, 3 }.Select((close, i) => state.Update(new OoplesFinance.StockIndicators.Streaming.OhlcvBar("T",
            OoplesFinance.StockIndicators.Streaming.BarTimeframe.Minutes(1), start.AddMinutes(i), start.AddMinutes(i + 1),
            close, 50, -50, close, 1, true), true, false).Value).ToArray();
        values.Should().Equal(2, 3, 4);
    }

    /// <summary>
    /// A component with stages of its own would be rebuilt from its options, which hold one average, so a live
    /// run refuses it by name rather than quietly computing something else.
    /// </summary>
    [Fact]
    public async Task AComponentWithItsOwnComponentsIsRefusedLiveByName()
    {
        var indicator = new AwesomeOscillator(5, new Sma(3), new Tma(11, new Sma(4), new CallerEma(6)));
        var build = async () =>
        {
            using var live = await new StockIndicatorBuilder().ConfigureSource(Bars.Live()).ConfigureIndicators(indicator).BuildAsync();
        };
        (await build.Should().ThrowAsync<NotSupportedException>()).WithMessage("*Tma has components of its own*");
    }

    // A built-in component state is built from options, which name one average per stage. A caller average or an
    // extra stage nested below a single built-in child passes a direct-children check yet would still be dropped,
    // and the live run would answer with the default smoother.
    [Fact]
    public async Task ANestedSecondStageIsRefusedLiveByName()
    {
        var indicator = new AwesomeOscillator(5, new Sma(3), new Tma(11, new Tma(4, new Sma(2), new Sma(3))));
        var build = async () =>
        {
            using var live = await new StockIndicatorBuilder().ConfigureSource(Bars.Live()).ConfigureIndicators(indicator).BuildAsync();
        };
        (await build.Should().ThrowAsync<NotSupportedException>()).WithMessage("*Tma has components of its own*");
    }

    [Fact]
    public async Task ANestedCallerAverageIsRefusedLiveByName()
    {
        var indicator = new AwesomeOscillator(5, new Sma(3), new Tma(11, new Tma(4, new CallerEma(6))));
        var build = async () =>
        {
            using var live = await new StockIndicatorBuilder().ConfigureSource(Bars.Live()).ConfigureIndicators(indicator).BuildAsync();
        };
        (await build.Should().ThrowAsync<NotSupportedException>()).WithMessage("*Tma has components of its own*");
    }

    /// <summary>A parent that takes one supplied average and records whether it was disposed.</summary>
    private sealed class TrackedParent : OoplesFinance.StockIndicators.Streaming.IStreamingIndicatorState, IDisposable
    {
        internal TrackedParent() => OoplesFinance.StockIndicators.Streaming.MovingAverageSmootherFactory.Create(MovingAvgType.SimpleMovingAverage, 2);
        internal bool Disposed { get; private set; }
        public IndicatorName Name => IndicatorName.SimpleMovingAverage;
        public void Reset() { }
        public OoplesFinance.StockIndicators.Streaming.StreamingIndicatorStateResult Update(OoplesFinance.StockIndicators.Streaming.OhlcvBar bar,
            bool isFinal, bool includeOutputs) => new(0, null);
        public void Dispose() => Disposed = true;
    }

    /// <summary>The parent built before the one-bar probe belongs to the attempt; a probe that throws must not leak it.</summary>
    [Fact]
    public void AParentBuiltBeforeAFailingProbeIsDisposed()
    {
        var built = new List<TrackedParent>();
        var indicator = new Rsi(14, new CallerEma(3));
        var attempt = () => OoplesFinance.StockIndicators.Builder.ComponentSubstitutionState.TryCreate(indicator,
            component => ((IndicatorBase)component).CreateState(),
            () =>
            {
                if (built.Count == 1) throw new InvalidOperationException("probe failed");
                var parent = new TrackedParent(); built.Add(parent); return parent;
            }, out _);

        attempt.Should().Throw<InvalidOperationException>().WithMessage("probe failed");
        built.Should().ContainSingle().Which.Disposed.Should().BeTrue();
    }

    /// <summary>A component smooths what its parent hands it, so a source given to it with Of() is refused on both routes.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AComponentWithItsOwnSourceIsRefusedByName(bool live)
    {
        var sourced = new CallerEma(6); sourced.Of(new Sma(2));
        var indicator = new AwesomeOscillator(5, new Sma(3), sourced);
        var build = async () =>
        {
            using var run = await new StockIndicatorBuilder().ConfigureSource(live ? Bars.Live() : Bars.From(Walk(40)))
                .ConfigureIndicators(indicator).BuildAsync();
        };
        (await build.Should().ThrowAsync<NotSupportedException>()).WithMessage("*cannot also read the source given with Of()*");
    }

    /// <summary>A state built while another override is armed answers its own requests and leaves the outer supply intact.</summary>
    [Fact]
    public void ANestedOverrideScopeRestoresTheOuterSupply()
    {
        var outer = new OoplesFinance.StockIndicators.Streaming.IMovingAverageSmoother[]
        {
            OoplesFinance.StockIndicators.Streaming.MovingAverageSmootherFactory.Create(MovingAvgType.SimpleMovingAverage, 2),
        };
        var inner = new OoplesFinance.StockIndicators.Streaming.IMovingAverageSmoother[]
        {
            OoplesFinance.StockIndicators.Streaming.MovingAverageSmootherFactory.Create(MovingAvgType.ExponentialMovingAverage, 2),
        };
        using (var outerScope = OoplesFinance.StockIndicators.Streaming.MovingAverageSmootherFactory.Override(outer))
        {
            using (var innerScope = OoplesFinance.StockIndicators.Streaming.MovingAverageSmootherFactory.Override(inner))
            {
                OoplesFinance.StockIndicators.Streaming.MovingAverageSmootherFactory.Create(MovingAvgType.SimpleMovingAverage, 9)
                    .Should().BeSameAs(inner[0]);
                innerScope.Unused.Should().Be(0);
            }

            outerScope.Unused.Should().Be(1, "the outer supply is back once the inner scope closes");
            OoplesFinance.StockIndicators.Streaming.MovingAverageSmootherFactory.Create(MovingAvgType.SimpleMovingAverage, 9)
                .Should().BeSameAs(outer[0]);
        }

        OoplesFinance.StockIndicators.Streaming.MovingAverageSmootherFactory.HasOverrides.Should().BeFalse();
    }

    [Fact]
    public async Task WarmUpWaitsForTheLongestSubstitutedComponent()
    {
        var indicator = new AwesomeOscillator(5, new Sma(5), new Sma(34));
        var bars = Walk(60);
        var feed = Bars.Live();
        using var live = await new StockIndicatorBuilder().ConfigureSource(feed).ConfigureIndicators(indicator).BuildAsync();
        foreach (var bar in bars) feed.Publish(bar);
        feed.Complete();
        var published = 0;
        await foreach (var snapshot in live) published++;
        // Sma(34) has its first full window on bar 34 (WarmupBars 34, longer than the oscillator's own 5), so bars
        // 34 through 60 publish: 60 - 34 + 1 = 27. Fewer would suppress settled bars; more would publish a bar
        // whose slow average had not filled.
        new Sma(34).WarmupBars.Should().Be(34);
        published.Should().Be(60 - 34 + 1);
    }

    [Fact]
    public async Task RsiOnAnUnchangedPriceMatchesBatchWithSuppliedAverages()
    {
        var indicator = new Rsi(2, new Wwma(2), new Sma(2), new Sma(1));
        var bars = new[] { 10d, 9, 10, 10, 10, 11, 11 }.Select((c, i) => Flat(i, c)).ToArray();
        var expected = await BatchAsync(indicator, bars);
        var streamed = await LiveAsync(indicator, bars);
        foreach (var output in indicator.Outputs) streamed[output].Should().Equal(expected[output]);
    }

    [Fact]
    public async Task AChainedSubstitutedIndicatorReadsItsSourceInBothRuns()
    {
        // The finite route used to ignore Of() and compute over the bars. The chained source here is a
        // two-bar mean of the close, so a run that ignores it gives clearly different numbers. The batch
        // median of a chained series and the live state's reading of it are separate arithmetic routes, so
        // they are compared to a few ulps rather than bit for bit; what this guards is that both read the chain.
        var indicator = new AwesomeOscillator(2, new Sma(2), new Sma(3)).Of(new Sma(2));
        var unchained = new AwesomeOscillator(2, new Sma(2), new Sma(3));
        var bars = Walk(40);
        var expected = await BatchAsync(indicator, bars);
        var ignoringSource = await BatchAsync(unchained, bars);
        var streamed = await LiveAsync(indicator, bars);
        var output = indicator.Outputs[0];
        expected[output].Skip(5).Should().NotEqual(ignoringSource[unchained.Outputs[0]].Skip(5));
        for (var i = 0; i < bars.Length; i++)
            streamed[output][i].Should().BeApproximately(expected[output][i], 1e-12 * Math.Max(1, Math.Abs(expected[output][i])));
    }

    [Fact]
    public async Task AChainedSubstitutedStateThatReadsTheCloseRunsLive()
    {
        var indicator = new Rsi(14, new Wwma(14), new Ema(14), new Sma(9)).Of(new Sma(2));
        var bars = Walk(60);
        var expected = await BatchAsync(indicator, bars);
        var streamed = await LiveAsync(indicator, bars);
        foreach (var output in indicator.Outputs) streamed[output].Should().Equal(expected[output]);
    }

    [Fact]
    public async Task AtrStreamsItsCallersAverage()
    {
        var indicator = new Atr(7, new CallerEma(3));
        var bars = Walk(60);
        var expected = await BatchAsync(indicator, bars);
        var streamed = await LiveAsync(indicator, bars);
        foreach (var output in indicator.Outputs) streamed[output].Should().Equal(expected[output]);
    }
}
