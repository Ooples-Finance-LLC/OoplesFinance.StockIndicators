using FluentAssertions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using OoplesFinance.StockIndicators.Builder;
using OoplesFinance.StockIndicators.Enums;
using OoplesFinance.StockIndicators.Indicators;

namespace OoplesFinance.StockIndicators.Tests.Unit.ModelsTests;

/// <summary>
/// The "Writing an Indicator" base: a caller overrides Compute and nothing else, and the type plugs into
/// input substitution, component substitution and multi-input like any built-in.
/// </summary>
public sealed class IndicatorAuthoringTests
{
    [Indicator("Gap Percent", IndicatorType.Momentum)]
    private sealed class GapPercent : IndicatorBase, IMomentumIndicator
    {
        protected override double Compute(in Bar bar) =>
            Previous.Close > 0 ? (bar.Open - Previous.Close) / Previous.Close * 100 : 0;
    }

    [Indicator("Highest Close", IndicatorType.Trend)]
    private sealed class HighestClose : IndicatorBase, ITrendIndicator
    {
        private readonly Rolling.Max _max;

        public HighestClose(int length = 20)
        {
            Length = length;
            _max = Track(() => new Rolling.Max(length));
        }

        [Warmup] public int Length { get; }

        protected override double Compute(in Bar bar) => _max.Add(bar.Close);
    }

    /// <summary>A caller's own average, built from the library's smoother so it can be held to bit equality.</summary>
    private sealed class MyAverage : IndicatorBase, IMovingAverage
    {
        private readonly Smooth.Sma _sma;

        public MyAverage(int length)
        {
            Length = length;
            _sma = Track(() => new Smooth.Sma(length));
        }

        [Warmup] public int Length { get; }

        protected override double Compute(in Bar bar) => _sma.Add(bar.Close);
    }

    /// <summary>Counts how often it computes, to show a shared component runs once per bar.</summary>
    private sealed class CountingClose : IndicatorBase
    {
        // Deliberately not tracked, so every per-run copy shares it: that is what makes it a counter across
        // the whole run rather than per copy.
        public readonly System.Runtime.CompilerServices.StrongBox<int> Calls = new(0);

        protected override double Compute(in Bar bar)
        {
            Calls.Value++;
            return bar.Close;
        }
    }

    /// <summary>Bands around a component the caller chose, per the artifact's VolatilityBands.</summary>
    private sealed class OffsetBands : MultiOutputIndicatorBase
    {
        private readonly Component _basis;

        public OffsetBands(IIndicator basis, double offset) : base(2)
        {
            Offset = offset;
            _basis = Use(basis);
        }

        public double Offset { get; }

        public IIndicatorOutput Upper => Outputs[0];

        public IIndicatorOutput Lower => Outputs[1];

        protected override void Compute(in Bar bar, Span<double> outputs)
        {
            outputs[0] = _basis.Value + Offset;
            outputs[1] = _basis.Value - Offset;
        }
    }

    private sealed class Momentum3 : IndicatorBase
    {
        protected override int Lookback => 3;

        protected override double Compute(in Bar bar) => PreviousAt(3).Close > 0 ? bar.Close - PreviousAt(3).Close : 0;
    }

    /// <summary>Two fields share one tracked window, and an array holds one maximum per length.</summary>
    private sealed class SharedAndArrayed : IndicatorBase
    {
        private readonly Rolling.Window _window;
        private readonly Rolling.Window _sameWindow;
        private readonly Rolling.Max[] _maxima;

        public SharedAndArrayed()
        {
            _window = Track(() => new Rolling.Window(4));
            _sameWindow = _window;
            _maxima = [Track(() => new Rolling.Max(3)), Track(() => new Rolling.Max(5))];
        }

        protected override double Compute(in Bar bar)
        {
            _window.Add(bar.Close);
            // Read through the second field: it must see what the first one added.
            return _sameWindow.Count * 1000 + _maxima[0].Add(bar.Close) + _maxima[1].Add(bar.Close);
        }
    }

    private sealed class LazyTracker : IndicatorBase
    {
        private Rolling.Max? _max;

        protected override double Compute(in Bar bar) => (_max ??= Track(() => new Rolling.Max(3))).Add(bar.Close);
    }

    private sealed class Disposable : IDisposable
    {
        public static int Disposed;

        public void Dispose() => Interlocked.Increment(ref Disposed);
    }

    private sealed class HoldsDisposable : IndicatorBase
    {
        private readonly Disposable _held;

        public HoldsDisposable() => _held = Track(() => new Disposable());

        protected override double Compute(in Bar bar) => _held is null ? 0 : bar.Close;
    }

    private abstract class WarmupBase : IndicatorBase
    {
        [Warmup] public virtual int Length => 3;

        [Warmup] private int Hidden => 7;

        protected override double Compute(in Bar bar) => bar.Close;
    }

    private sealed class WarmupOverride : WarmupBase
    {
        public override int Length => 12;
    }

    private sealed class SelfUser : IndicatorBase
    {
        public SelfUser() => Use(this);

        protected override double Compute(in Bar bar) => bar.Close;
    }

    private static IReadOnlyList<Bar> Walk(int count = 80)
    {
        var bars = new List<Bar>(count);
        var start = new DateTime(2021, 1, 4, 14, 30, 0, DateTimeKind.Utc);
        for (var i = 0; i < count; i++)
        {
            var open = 100 + (5 * Math.Sin(i * 0.37)) + (0.25 * i);
            var close = open + (2 * Math.Cos(i * 0.91)) - (0.5 * Math.Sin(i * 0.13));
            bars.Add(new Bar(start.AddMinutes(i), open, Math.Max(open, close) + 1, Math.Min(open, close) - 1, close, 1000 + i));
        }

        return bars;
    }

    private static IIndicatorRun History(IReadOnlyList<Bar> bars, params IIndicator[] indicators) =>
        new StockIndicatorBuilder().ConfigureSource(Bars.From(bars)).ConfigureIndicators(indicators)
            .BuildAsync().GetAwaiter().GetResult();

    private static double[] Series(IIndicator indicator, IReadOnlyList<Bar> bars)
    {
        using var run = History(bars, indicator);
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
    public void EveryBarGappingExactlyTwoPercentReadsExactlyTwo()
    {
        var start = new DateTime(2021, 1, 4, 14, 30, 0, DateTimeKind.Utc);
        var bars = Enumerable.Range(0, 10).Select(i => new Bar(start.AddMinutes(i), 102, 103, 99, 100, 1000)).ToArray();
        var values = Series(new GapPercent(), bars);
        values[0].Should().Be(0, "there is no previous bar");
        values.Skip(1).Should().OnlyContain(v => v == 2);
    }

    [Fact]
    public void ATrackedWindowComputesTheRollingMaximum()
    {
        var bars = Walk();
        var values = Series(new HighestClose(7), bars);
        var expected = bars.Select((_, i) => bars.Skip(Math.Max(0, i - 6)).Take(Math.Min(7, i + 1)).Max(b => b.Close));
        values.Should().Equal(expected);
    }

    [Fact]
    public void WarmupIsReadFromTheMarkedProperty()
    {
        new HighestClose(13).WarmupBars.Should().Be(13);
        new GapPercent().WarmupBars.Should().Be(0);
    }

    [Fact]
    public void OneConfiguredIndicatorRunsInTwoPlacesWithoutSharingItsWindow()
    {
        var shared = new HighestClose(5);
        var rising = Walk();
        var falling = rising.Select(b => new Bar(b.Time, 300 - b.Open, 300 - b.Low, 300 - b.High, 300 - b.Close, b.Volume)).ToArray();

        var alone = Series(shared, falling);
        using var first = History(rising, shared);
        using var second = History(falling, shared);

        second[shared].ToArray().Should().Equal(alone, "the second run must not see the first run's window");
        Series(shared, falling).Should().Equal(alone, "a rerun starts from scratch");
    }

    [Fact]
    public async Task HistoryAndLiveAgreeBitForBit()
    {
        var bars = Walk();
        (await LiveAsync(new HighestClose(9), bars)).Should().Equal(Series(new HighestClose(9), bars));
        (await LiveAsync(new GapPercent(), bars)).Should().Equal(Series(new GapPercent(), bars));
    }

    [Fact]
    public void InputSubstitutionReadsAnotherIndicatorsSeries()
    {
        var bars = Walk();
        var sma = new Sma(3);
        var highest = new HighestClose(4).Of(sma);
        using var run = History(bars, sma, highest);
        var smoothed = run[sma].ToArray();
        var expected = smoothed.Select((_, i) => smoothed.Skip(Math.Max(0, i - 3)).Take(Math.Min(4, i + 1)).Max());
        run[highest].ToArray().Should().Equal(expected);

        // And the other way round: a built-in reading an authored indicator.
        var gap = new GapPercent();
        var smoothedGap = new Sma(3).Of(gap);
        using var chained = History(bars, gap, smoothedGap);
        var mirror = new Smooth.Sma(3);
        var expectedGap = chained[gap].ToArray().Select(mirror.Add).ToArray();

        // A chained built-in runs through its streaming state, whose running sum can differ from the exactly
        // rounded window mean in the last bit; 1e-9 is the parity budget the component tests already use.
        chained[smoothedGap].ToArray().Should().Equal(expectedGap, (a, e) => Math.Abs(a - e) <= 1e-9);
        chained[smoothedGap].ToArray().Skip(2).Should().Contain(v => Math.Abs(v) > 0.1);
    }

    [Fact]
    public void ComponentSubstitutionTakesACallersOwnAverage()
    {
        var bars = Walk();
        var own = new BollingerBands(20, 2, new MyAverage(20));
        var builtIn = new BollingerBands(20, 2, new Sma(20));
        using var ownRun = History(bars, own);
        using var builtInRun = History(bars, builtIn);
        // The middle line is the caller's average itself, so it agrees bit for bit.
        ownRun[own.Middle].ToArray().Should().Equal(builtInRun[builtIn.Middle].ToArray());

        // The bands are the indicator's own calculation recomputed around that series, held to the 1e-9
        // budget ComponentAverageParityTests uses for every substituted indicator.
        ownRun[own.Upper].ToArray().Should().Equal(builtInRun[builtIn.Upper].ToArray(), (a, e) => Math.Abs(a - e) <= 1e-9);
        ownRun[own.Lower].ToArray().Should().Equal(builtInRun[builtIn.Lower].ToArray(), (a, e) => Math.Abs(a - e) <= 1e-9);
    }

    [Fact]
    public void UseMakesAWholeIndicatorAComponentComputedOncePerBar()
    {
        var bars = Walk(40);
        var close = new CountingClose();
        var bands = new OffsetBands(close, 1.5);
        using var run = History(bars, close, bands, new Sma(4).Of(close));
        run[bands.Upper].ToArray().Should().Equal(bars.Select(b => b.Close + 1.5));
        run[bands.Lower].ToArray().Should().Equal(bars.Select(b => b.Close - 1.5));
        close.Calls.Value.Should().Be(bars.Count, "three consumers, one node: computed once per bar");
    }

    [Fact]
    public void MultiInputTakesCallersOwnIndicators()
    {
        var bars = Walk();
        var correlation = new Correlation(10).Of(new HighestClose(3), new MyAverage(3));
        var values = Series(correlation, bars);
        values.Skip(12).Should().Contain(v => v != 0);
        values.Should().OnlyContain(v => v >= -1 && v <= 1);
    }

    [Fact]
    public void PreviousAtReachesBackAsFarAsTheLookback()
    {
        var bars = Walk(20);
        var values = Series(new Momentum3(), bars);
        values.Take(3).Should().OnlyContain(v => v == 0);
        values.Skip(3).Should().Equal(bars.Skip(3).Select((b, i) => b.Close - bars[i].Close));
    }

    [Fact]
    public void RollingPrimitivesMatchTheirDefinitions()
    {
        var values = Walk(50).Select(b => b.Close).ToArray();
        var max = new Rolling.Max(6);
        var min = new Rolling.Min(6);
        var sum = new Rolling.Sum(6);
        var average = new Rolling.Average(6);
        var deviation = new Rolling.StdDev(6);
        for (var i = 0; i < values.Length; i++)
        {
            var window = values.Skip(Math.Max(0, i - 5)).Take(Math.Min(6, i + 1)).ToArray();
            max.Add(values[i]).Should().Be(window.Max());
            min.Add(values[i]).Should().Be(window.Min());
            sum.Add(values[i]).Should().Be(Exact(window, 1));
            average.Add(values[i]).Should().Be(Exact(window, window.Length));
            var mean = window.Average();
            deviation.Add(values[i]).Should().BeApproximately(
                Math.Sqrt(window.Sum(v => (v - mean) * (v - mean)) / window.Length), 1e-12);
        }

        var flat = new Rolling.StdDev(4);
        for (var i = 0; i < 6; i++) flat.Add(7.25).Should().Be(0);
    }

    // The correctly rounded sum or mean, from exact rational arithmetic.
    private static double Exact(double[] window, int divisor)
    {
        var sum = new OoplesFinance.StockIndicators.Validation.ReferenceFraction(0);
        foreach (var value in window) sum += OoplesFinance.StockIndicators.Validation.ReferenceFraction.FromDouble(value);
        return (sum / new OoplesFinance.StockIndicators.Validation.ReferenceFraction(divisor)).ToDouble();
    }

    private static IEnumerable<Diagnostic> CompileAgainstTheLibrary(string body)
    {
        var source = "using OoplesFinance.StockIndicators.Indicators;\n" +
                     "public sealed class MyOwnAverage : IndicatorBase, IMovingAverage\n" +
                     "{\n    protected override double Compute(in Bar bar) => bar.Close;\n}\n" +
                     "public static class Probe\n{\n    public static object Make() => " + body + ";\n}\n";
        var trusted = ((string?)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") ?? string.Empty)
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries);
        var references = trusted.Select(path => MetadataReference.CreateFromFile(path))
            .Append(MetadataReference.CreateFromFile(typeof(BollingerBands).Assembly.Location));
        var compilation = CSharpCompilation.Create("Probe", [CSharpSyntaxTree.ParseText(source)], references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        return compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error);
    }

    [Fact]
    public void ACallersOwnAverageCompilesAsABollingerComponent()
    {
        CompileAgainstTheLibrary("new BollingerBands(20, 2, new MyOwnAverage())").Should().BeEmpty();
        CompileAgainstTheLibrary("new BollingerBands(20, 2, new Hma(20))").Should().BeEmpty();
    }

    [Fact]
    public void AnRsiWhereAnAverageIsRequiredDoesNotCompile()
    {
        CompileAgainstTheLibrary("new BollingerBands(20, 2, new Rsi(14))")
            .Should().ContainSingle(d => d.Id == "CS1503", "Rsi is not an IMovingAverage");
    }

    [Fact]
    public async Task TwoInterleavedLiveRunsOfOneIndicatorKeepTheirOwnWindows()
    {
        var shared = new HighestClose(5);
        var rising = Walk(40);
        var falling = rising.Select(b => new Bar(b.Time, 300 - b.Open, 300 - b.Low, 300 - b.High, 300 - b.Close, b.Volume)).ToArray();
        var risingAlone = Series(new HighestClose(5), rising);
        var fallingAlone = Series(new HighestClose(5), falling);

        var risingFeed = Bars.Live();
        var fallingFeed = Bars.Live();
        using var risingRun = await new StockIndicatorBuilder().ConfigureSource(risingFeed).PublishBeforeWarmup()
            .ConfigureIndicators(shared).BuildAsync();
        using var fallingRun = await new StockIndicatorBuilder().ConfigureSource(fallingFeed).PublishBeforeWarmup()
            .ConfigureIndicators(shared).BuildAsync();
        for (var i = 0; i < rising.Count; i++)
        {
            fallingFeed.Publish(falling[i]);
            risingFeed.Publish(rising[i]);
        }

        risingFeed.Complete();
        fallingFeed.Complete();
        var risingValues = new List<double>();
        await foreach (var snapshot in risingRun) risingValues.Add(snapshot[shared]);
        var fallingValues = new List<double>();
        await foreach (var snapshot in fallingRun) fallingValues.Add(snapshot[shared]);

        risingValues.Should().Equal(risingAlone);
        fallingValues.Should().Equal(fallingAlone);
    }

    [Fact]
    public void FieldsSharingATrackedPrimitiveStillShareItAndArraysOfThemAreCopiedPerRun()
    {
        var bars = Walk(30);
        var indicator = new SharedAndArrayed();
        var alone = Series(indicator, bars);
        using var other = History(bars.Reverse().ToArray(), indicator);
        Series(indicator, bars).Should().Equal(alone, "a run must not inherit another run's maxima");

        var closes = bars.Select(b => b.Close).ToArray();
        for (var i = 0; i < closes.Length; i++)
        {
            var expected = Math.Min(4, i + 1) * 1000 + closes.Skip(Math.Max(0, i - 2)).Take(Math.Min(3, i + 1)).Max()
                           + closes.Skip(Math.Max(0, i - 4)).Take(Math.Min(5, i + 1)).Max();
            alone[i].Should().Be(expected);
        }
    }

    [Fact]
    public void TrackInsideComputeIsRefused()
    {
        var act = () => Series(new LazyTracker(), Walk(5));
        act.Should().Throw<InvalidOperationException>().WithMessage("*not inside Compute*");
    }

    [Fact]
    public void ARunDisposesTheDisposablesItWasGiven()
    {
        var indicator = new HoldsDisposable();
        var before = Volatile.Read(ref Disposable.Disposed);
        using (History(Walk(5), indicator))
        {
        }

        Volatile.Read(ref Disposable.Disposed).Should().BeGreaterThan(before);
    }

    [Fact]
    public void WarmupIsInheritedByAnOverrideAndFromAPrivateBaseProperty()
    {
        new WarmupOverride().WarmupBars.Should().Be(12);
        new SelfCheckedWarmup().WarmupBars.Should().Be(7);
    }

    private sealed class SelfCheckedWarmup : WarmupBase
    {
        public override int Length => 2;
    }

    [Fact]
    public void AnIndicatorCannotUseItselfOrReadWhatUsesIt()
    {
        ((Action)(() => _ = new SelfUser())).Should().Throw<InvalidOperationException>().WithMessage("*computed from itself*");

        var inner = new MyAverage(3);
        var bands = new OffsetBands(inner, 1);
        ((Action)(() => inner.Of(bands))).Should().Throw<InvalidOperationException>().WithMessage("*computed from itself*");
    }

    [Fact]
    public void PrimitivesRefuseNonFiniteValuesAndInvalidLengthsAndDeviationIsExact()
    {
        ((Action)(() => new Rolling.Max(3).Add(double.NaN))).Should().Throw<ArgumentOutOfRangeException>();
        ((Action)(() => new Rolling.Min(3).Add(double.PositiveInfinity))).Should().Throw<ArgumentOutOfRangeException>();
        ((Action)(() => new Rolling.StdDev(3).Add(double.NaN))).Should().Throw<ArgumentOutOfRangeException>();
        ((Action)(() => _ = new Smooth.Ema(0))).Should().Throw<ArgumentOutOfRangeException>();
        ((Action)(() => _ = new Smooth.Wilder(-1))).Should().Throw<ArgumentOutOfRangeException>();

        var flat = new Rolling.StdDev(3);
        for (var i = 0; i < 3; i++) flat.Add(100.1).Should().Be(0);

        var wide = new Rolling.StdDev(2);
        wide.Add(1e16);
        wide.Add(1e16 + 2).Should().Be(1);

        var huge = new Rolling.StdDev(2);
        huge.Add(1e200);
        huge.Add(-1e200).Should().Be(1e200);
    }

    [Fact]
    public void SmoothEmaSeedsWithTheRunningMeanThenWeightsTwoOverLengthPlusOne()
    {
        // EMA(3): the first 3 values average (1, 1.5, 2), then (2x + 2 prev) / 4: (8 + 4) / 4 = 3, (16 + 6) / 4 = 5.5.
        var ema = new Smooth.Ema(3);
        new[] { 1d, 2, 3, 4, 8 }.Select(ema.Add).Should().Equal(1, 1.5, 2, 3, 5.5);
        ema.Reset();
        ema.Add(10).Should().Be(10, "Reset returns it to its start");
    }

    [Fact]
    public void SmoothWilderStartsFromZeroAndMovesOneLengthOfTheGap()
    {
        // prev + (x - prev) / 2 from 0: 2, 5, 3.5.
        var wilder = new Smooth.Wilder(2);
        new[] { 4d, 8, 2 }.Select(wilder.Add).Should().Equal(2, 5, 3.5);
        wilder.Reset();
        wilder.Add(4).Should().Be(2);
    }

    [Fact]
    public void RollingAndSmoothPrimitivesStartAgainAfterReset()
    {
        var sma = new Smooth.Sma(2);
        sma.Add(1); sma.Add(3);
        sma.Reset();
        sma.Add(5).Should().Be(0, "the window is not full after one value");
        sma.Add(7).Should().Be(6);

        var max = new Rolling.Max(3);
        max.Add(9);
        max.Reset();
        max.Add(1).Should().Be(1);
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    public void EverySmootherRefusesANonFiniteValueTheSameWay(double bad)
    {
        var adds = new Func<double>[]
        {
            () => new Smooth.Sma(3).Add(bad),
            () => new Smooth.Ema(3).Add(bad),
            () => new Smooth.Wilder(3).Add(bad),
            () => new Rolling.Sum(3).Add(bad),
            () => new Rolling.Average(3).Add(bad),
        };
        foreach (var add in adds) add.Should().Throw<ArgumentOutOfRangeException>();
    }

    private sealed class TracksIntoAList : IndicatorBase
    {
        private readonly List<Rolling.Max> _maxima = new();

        public TracksIntoAList() => _maxima.Add(Track(() => new Rolling.Max(3)));

        protected override double Compute(in Bar bar) => _maxima[0].Add(bar.Close);
    }

    [Fact]
    public void APrimitiveKeptWhereARunCannotGetItsOwnIsRefusedRatherThanShared()
    {
        var run = () => Series(new TracksIntoAList(), Walk(5));
        run.Should().Throw<InvalidOperationException>().WithMessage("*TracksIntoAList*keep each Track result in a field*");
    }

    private sealed class WriteOnlyWarmup : IndicatorBase
    {
        private int _length = 3;

        [Warmup] public int Length { set => _length = value; }

        protected override double Compute(in Bar bar) => bar.Close + (_length * 0);
    }

    [Fact]
    public void AWarmupWithNoGetterIsReportedByName()
    {
        var read = () => new WriteOnlyWarmup().WarmupBars;
        read.Should().Throw<InvalidOperationException>().WithMessage("*WriteOnlyWarmup.Length*no getter*");
    }
}
