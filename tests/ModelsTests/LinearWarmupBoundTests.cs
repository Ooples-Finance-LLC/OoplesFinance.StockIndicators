using AiDotNet.Tensors.Helpers;
using FluentAssertions;
using OoplesFinance.StockIndicators.Helpers;
using OoplesFinance.StockIndicators.Indicators;

namespace OoplesFinance.StockIndicators.Tests.Unit.ModelsTests;

/// <summary>
/// Warm-ups derived rather than sampled, for the recursions whose memory decays at a fixed rate (Helpers/LinearWarmup).
/// </summary>
/// <remarks>
/// The expected figures were computed independently, in numpy, from the same impulse-response bound: the l1 norm of
/// each state's impulse response times the free response from that state, against 1e-6 of the settled output over an
/// input-to-output ratio of two. Each also keeps its zero-seed settling count where that is later: the plain elliptic
/// filter its 50 (numpy again), and the leading filter and double smoothing RecurrenceWarmup's 71 and 1761.
/// </remarks>
public sealed class LinearWarmupBoundTests
{
    public static TheoryData<string, int> Derived() => new()
    {
        { nameof(EhlersChebyshevLowPassFilter), 730 },
        // Its history bound is 45, but from its zero seed it settles on a constant 50 only by 50.
        { nameof(EhlersOptimumEllipticFilter), 50 },
        { nameof(EhlersModifiedOptimumEllipticFilter), 45 },
        { nameof(EhlersLeadingIndicator), 71 },
        { nameof(DoubleExponentialSmoothing), 1906 },
        // Absolute 1e-6 for net advances up to 1e4: from bar 39, when all three averages are exponential, the
        // averages differ by at most 2e4, 2e4 and 4e4, and the slow one keeps 0.95 of that a bar.
        { nameof(McClellanOscillator), 507 },
        { "McClellanOscillatorDoubled", 1013 },
    };

    private static IIndicator Create(string name) => name switch
    {
        nameof(EhlersChebyshevLowPassFilter) => new EhlersChebyshevLowPassFilter(),
        nameof(EhlersOptimumEllipticFilter) => new EhlersOptimumEllipticFilter(),
        nameof(EhlersModifiedOptimumEllipticFilter) => new EhlersModifiedOptimumEllipticFilter(),
        nameof(EhlersLeadingIndicator) => new EhlersLeadingIndicator(),
        nameof(DoubleExponentialSmoothing) => new DoubleExponentialSmoothing(),
        // It reads net advances and refuses an instrument's own prices; the close stands in, as in the fixtures.
        nameof(McClellanOscillator) => new McClellanOscillator().Of(new Sma(1)),
        "McClellanOscillatorDoubled" => new McClellanOscillator(fastLength: 38, slowLength: 78, signalLength: 18).Of(new Sma(1)),
        _ => throw new ArgumentOutOfRangeException(nameof(name), name, "not a derived warm-up"),
    };

    [Theory]
    [MemberData(nameof(Derived))]
    public void TheWarmupIsTheDerivedBound(string name, int expected)
    {
        Create(name).WarmupBars.Should().Be(expected);
    }

    /// <summary>The bound is only as good as its premise, so the series have to agree with it.</summary>
    [Theory]
    [MemberData(nameof(Derived))]
    public async Task TheBoundCoversWhatTheSeriesShow(string name, int expected)
    {
        foreach (var seed in WarmupHistoryIndependenceTests.Seeds)
        {
            var bar = await WarmupHistoryIndependenceTests.FirstIndependentBar(() => Create(name), WarmupHistoryIndependenceTests.Series(seed));
            bar.Should().BeLessThanOrEqualTo(expected, "{0} on series {1} must be independent of earlier history from its bound", name, seed);
        }
    }

    /// <summary>A caller's coefficients move the warm-up: a slower smoother remembers for longer.</summary>
    [Fact]
    public void TheWarmupFollowsTheCoefficients()
    {
        // Another average type is not covered by the derivation and keeps the measured figure.
        new McClellanOscillator(new Sma(19)).WarmupBars.Should().Be(319);
        // The history bounds, from numpy as above: 317 and 297 for the leading filter, 3588 for smoothing at a tenth
        // of the default alpha (its trend term keeps a pole near 0.99 whatever alpha is, so it is not ten times).
        new EhlersLeadingIndicator(.05, .33).WarmupBars.Should().BeGreaterThanOrEqualTo(317);
        new EhlersLeadingIndicator(.25, .05).WarmupBars.Should().BeGreaterThanOrEqualTo(297);
        new DoubleExponentialSmoothing(.001, .9).WarmupBars.Should().Be(3588);
        // Alpha zero keeps every past value: no number of bars makes the output independent of them.
        new DoubleExponentialSmoothing(alpha: 0, gamma: .9).WarmupBars.Should().Be(int.MaxValue);
        new EhlersLeadingIndicator(alpha1: 0, alpha2: .33).WarmupBars.Should().Be(int.MaxValue);
    }

    // The plain-arithmetic recursions the bound is derived from must be the ones the windows compute.
    private static void SameRecursion(Func<double, double> window, Func<double[], double, double> step, int states)
    {
        var random = RandomHelper.CreateSeededRandom(4127);
        var x = new double[states];
        var price = 100d;
        for (var i = 0; i < 400; i++)
        {
            price *= 1 + (random.NextDouble() - .5) * .04;
            var expected = window(price);
            step(x, price).Should().BeApproximately(expected, 1e-9 * Math.Max(1, Math.Abs(expected)), "bar {0}", i);
        }
    }

    [Fact]
    public void TheDerivedRecursionsAreTheOnesTheWindowsCompute()
    {
        for (var wave = 0; wave < ChebyshevWaveWindow.Waves; wave++)
        {
            var w = wave;
            var chebyshev = new ChebyshevWaveWindow(w);
            SameRecursion(p => chebyshev.Next(p, true), (x, u) => ChebyshevWaveWindow.Step(w, x, u), 6);
        }

        var elliptic = new EllipticWindow(false);
        SameRecursion(p => elliptic.Next(p, true), (x, u) => LinearWarmup.EllipticStep(false, x, u), 5);
        var leading = new LeadingWindow(.25, .33);
        SameRecursion(p => leading.Next(p, true), (x, u) => LinearWarmup.LeadingStep(.25, .33, x, u), 3);
        var smoothing = new DoubleSmoothingWindow(.01, .9);
        SameRecursion(p => smoothing.Next(p, true), (x, u) => LinearWarmup.DoubleSmoothingStep(.01, .9, x, u), 2);
    }

    /// <summary>
    /// Alpha falls as 2 / (count + 1), so every bar since the start keeps a weight: the average never forgets where it
    /// began. Like ZigZag and the cumulative indicators, its warm-up is the bars its first value reads, and no cut
    /// point makes a later start agree.
    /// </summary>
    [Fact]
    public async Task TheAlphaDecreasingAverageNeverStopsDependingOnEarlierHistory()
    {
        new AlphaDecreasingEma().WarmupBars.Should().Be(2);
        var bars = WarmupHistoryIndependenceTests.Series(3);
        var bar = await WarmupHistoryIndependenceTests.FirstIndependentBar(() => new AlphaDecreasingEma(), bars);
        bar.Should().BeGreaterThan(bars.Length / 2, "the last bar still differs from a run started at the cut");
    }
}
