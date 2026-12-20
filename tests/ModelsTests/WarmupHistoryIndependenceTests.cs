using FluentAssertions;
using OoplesFinance.StockIndicators.Builder;
using OoplesFinance.StockIndicators.Indicators;

namespace OoplesFinance.StockIndicators.Tests.Unit.ModelsTests;

/// <summary>
/// For indicators whose only length had no effect and was removed, WarmupBars is fixed. From that bar on the output
/// no longer depends on history before the start: run over a series and over its second half, the two agree. On at
/// least one of the series they still differ on the bar before, so the warm-up is not overstated either.
/// </summary>
public sealed class WarmupHistoryIndependenceTests
{
    // The coverage every sampled warm-up is the maximum over: eight series, each cut at sixteen points from bar 1000 to
    // bar 4750, a run from each cut compared with the full run. A recursion or an adaptive filter depends on earlier
    // history for a stretch that moves with the data around the cut, so one cut per series understates it (ARSI
    // claimed 351 at doubled lengths from one cut and needed 459 at another).
    private const int Total = 8000;
    internal static readonly int[] Seeds = { 3, 101, 977, 5003, 7919, 12007, 31337, 65521 };
    internal static readonly int[] Cuts = Enumerable.Range(0, 16).Select(k => 1000 + 250 * k).ToArray();

    // The four series the warm-ups were first measured on, cut once at their midpoint, stay in the coverage so that no
    // figure falls below what they showed. Their linear drift takes half of them below zero past 3000 bars, which is
    // why the eight above use a bounded one.
    private const int LegacyTotal = 3000;
    private const int LegacyCut = 1500;
    private static readonly int[] LegacySeeds = { 3, 101, 977, 5003 };

    private static Bar[] LegacySeries(int seed) => Enumerable.Range(0, LegacyTotal).Select(i =>
    {
        var c = 100 + 10 * Math.Sin((i + seed) * 0.21 * (1 + seed % 7 / 10.0)) + 4 * Math.Sin((i + seed) * 1.7)
            + 0.05 * i * (seed % 2 == 0 ? 1 : -1) + 3 * Math.Sin(i * i * 0.0001 * (seed % 5 + 1));
        var h = c + 1 + Math.Abs(Math.Sin((i + seed) * 0.9));
        var l = c - 1 - Math.Abs(Math.Cos((i + seed) * 0.6));
        var o = (h + l) / 2 + 0.3 * Math.Sin((i + seed) * 2.3);
        return new Bar(new DateTime(2021, 1, 4).AddDays(i), o, h, l, c, 1000 + 300 * Math.Sin((i + seed) * 0.37));
    }).ToArray();

    public static TheoryData<string> Fixed() => new()
    {
        "TrueRange", "ParabolicSar", "SpecialK", "TypicalPrice", "MedianPrice", "WeightedClose", "AveragePrice",
        "FractalChaosOscillator", "DynamicMomentumIndex", "NetVolume", "TrendDetection", "PivotPoint",
        "Range", "DemandIndex", "ChandeCompositeMomentumIndex", "AdaptiveRsi", "MarketFacilitationIndex",
        "ChandeMomentumOscillatorAbsoluteAverage", "ChandeMomentumOscillatorAverage", "DemandOscillator",
        "DoubleSmoothedRelativeStrengthIndex", "CCTStochRelativeStrengthIndex",
        "ChandeMomentumOscillatorAverageDisparityIndex", "DiNapoliPercentagePriceOscillator", "FastSlowRsiOscillator",
        "FastSlowStochasticOscillator", "PivotDetectorOscillator", "SupportAndResistanceOscillator",
        "TFSMboPercentagePriceOscillator", "IchimokuChikouSpan", "BelkhayateTiming",
        "MoveTracker", "FullTypicalPrice", "KurtosisIndicator",
        "EhlersVariableIndexDynamicAverage", "InverseFisherTransformCore", "FollowingAdaptiveMovingAverage",
        "EhlersMesaAdaptiveMovingAverage",
        // Twins that share the same measured entry and take their stage lengths as parameters.
        "AdaptiveRelativeStrengthIndex", "EhlersInverseFisherTransform", "PringSpecialK", "TrendDetectionIndex",
    };

    internal static Bar[] Series(int seed) => Enumerable.Range(0, Total).Select(i =>
    {
        var c = 100 + 10 * Math.Sin((i + seed) * 0.21 * (1 + seed % 7 / 10.0)) + 4 * Math.Sin((i + seed) * 1.7)
            + 40 * Math.Sin(i * 0.0013 * (1 + seed % 3)) * (seed % 2 == 0 ? 1 : -1)
            + 3 * Math.Sin(i * (i % 3000) * 0.0001 * (seed % 5 + 1));
        var h = c + 1 + Math.Abs(Math.Sin((i + seed) * 0.9));
        var l = c - 1 - Math.Abs(Math.Cos((i + seed) * 0.6));
        var o = (h + l) / 2 + 0.3 * Math.Sin((i + seed) * 2.3);
        return new Bar(new DateTime(2021, 1, 4).AddDays(i), o, h, l, c, 1000 + 300 * Math.Sin((i + seed) * 0.37));
    }).ToArray();

    internal static IIndicator Create(string name)
    {
        var type = typeof(IndicatorBase).Assembly.GetType("OoplesFinance.StockIndicators.Indicators." + name)
            ?? throw new InvalidOperationException(name + " is not an indicator type");
        var ctor = type.GetConstructors()
            .Where(c => c.GetCustomAttributes(typeof(ObsoleteAttribute), false).Length == 0)
            .OrderBy(c => c.GetParameters().Length).First();
        var arguments = ctor.GetParameters().Select(p => p.HasDefaultValue ? p.DefaultValue : null).ToArray();
        var indicator = (IIndicator)ctor.Invoke(arguments);

        // The McClellan Oscillator reads net advances, never the bars, and refuses an instrument's own prices;
        // the close stands in for that series, as in the validation and benchmark fixtures.
        return indicator is McClellanOscillator oscillator ? oscillator.Of(new Sma(1)) : indicator;
    }

    // The latest 1-based bar, over every series and cut, at which a run started at the cut still differs from the full
    // run on some output: the warm-up a caller needs to discard to be independent of earlier history on all of them.
    private static Task<int> LatestDependence(string name) => LatestDependence(() => Create(name));

    internal static async Task<int> LatestDependence(Func<IIndicator> create)
    {
        var latest = 0;
        foreach (var seed in Seeds)
        {
            latest = Math.Max(latest, await FirstIndependentBar(create, Series(seed), Cuts));
        }

        foreach (var seed in LegacySeeds)
        {
            latest = Math.Max(latest, await FirstIndependentBar(create, LegacySeries(seed), new[] { LegacyCut }));
        }

        return latest;
    }

    // The latest 1-based bar, over the cuts, from which a run over the bars after the cut matches the full run on every
    // output. A cut never matched within its run reports one past that run's length.
    internal static async Task<int> FirstIndependentBar(Func<IIndicator> create, Bar[] bars, IReadOnlyList<int> cuts)
    {
        var full = create();
        using var fullRun = await new StockIndicatorBuilder().ConfigureSource(Bars.From(bars))
            .ConfigureIndicators(full).BuildAsync();
        var fullOutputs = full.Outputs.Select(o => fullRun[o].ToArray()).ToArray();
        var latest = 0;
        foreach (var cut in cuts)
        {
            var tail = create();
            using var tailRun = await new StockIndicatorBuilder().ConfigureSource(Bars.From(bars.Skip(cut).ToArray()))
                .ConfigureIndicators(tail).BuildAsync();
            var first = 0;
            for (var o = 0; o < fullOutputs.Length; o++)
            {
                var f = fullOutputs[o];
                var t = tailRun[tail.Outputs[o]].ToArray();
                for (var j = 0; j < t.Length; j++)
                {
                    var x = f[cut + j];
                    var y = t[j];
                    var same = (double.IsNaN(x) && double.IsNaN(y)) || Math.Abs(x - y) <= 1e-6 * Math.Max(1, Math.Abs(x));
                    if (!same)
                    {
                        first = Math.Max(first, j + 1);
                    }
                }
            }

            latest = Math.Max(latest, first + 1);
        }

        return latest;
    }

    [Theory]
    [MemberData(nameof(Fixed))]
    public async Task TheOutputStopsDependingOnEarlierHistoryAtItsWarmupBar(string name)
    {
        var warmup = Create(name).WarmupBars;
        warmup.Should().BeGreaterThan(0, "{0} needs at least the bar it reads", name);

        var latest = await LatestDependence(name);
        latest.Should().Be(warmup,
            "{0}'s warm-up is the latest bar, over every series and cut, it still depended on earlier history: no less, and no more", name);
    }

    /// <summary>
    /// The same indicators with every stage length doubled. A measured warm-up was taken at the defaults; what it
    /// needed past the longest stage has to ride on a longer stage too, or a caller who lengthens one discards too
    /// little history (Kurtosis measured 472 at its defaults needs 966 at twice its stages, not 472 or 944).
    /// </summary>
    [Theory]
    [MemberData(nameof(Fixed))]
    public async Task ALongerStageStillCoversItsHistoryDependence(string name)
    {
        var lengthened = Lengthened(name);
        if (lengthened is null)
        {
            return;
        }

        var warmup = lengthened().WarmupBars;
        var latest = await LatestDependence(lengthened);
        latest.Should().BeLessThanOrEqualTo(warmup,
            "{0} with its stages doubled must be independent of earlier history from its warm-up bar on every series and cut", name);
    }

    // The indicator with every stage length doubled from its defaults, or null when it has no stage length.
    internal static Func<IIndicator>? Lengthened(string name)
    {
        var defaults = Create(name);
        if (defaults is not IBuiltInIndicator builtIn) { return null; }
        var options = builtIn.CreateOptions();
        var type = defaults.GetType();
        var ctor = type.GetConstructors()
            .Where(c => c.GetCustomAttributes(typeof(ObsoleteAttribute), false).Length == 0)
            .OrderByDescending(c => c.GetParameters().Length).First();
        var lengths = ctor.GetParameters()
            .Where(p => (p.ParameterType == typeof(int) || p.ParameterType == typeof(int?))
                && p.Name is { } n && n.Contains("ength", StringComparison.Ordinal))
            .ToList();
        if (lengths.Count == 0) { return null; }

        var arguments = ctor.GetParameters().Select(p => p.HasDefaultValue ? p.DefaultValue : null).ToArray();
        foreach (var parameter in lengths)
        {
            var property = options.GetType().GetProperty(parameter.Name ?? string.Empty,
                System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.IgnoreCase);
            if (property?.GetValue(options) is not int value) { return null; }
            arguments[parameter.Position] = 2 * value;
        }

        return () =>
        {
            var indicator = (IIndicator)ctor.Invoke(arguments);
            return indicator is McClellanOscillator oscillator ? oscillator.Of(new Sma(1)) : indicator;
        };
    }

    /// <summary>
    /// ZigZag has no fixed warm-up: with no reversal of its deviation, its line still runs from the last pivot
    /// before the series was cut, so a run over the second half differs from the full run long after the cut.
    /// Like a cumulative indicator, its warm-up is the one bar its first value reads, not a measured figure.
    /// </summary>
    [Fact]
    public async Task ZigZagNeverStopsDependingOnEarlierHistory()
    {
        new ZigZag().WarmupBars.Should().Be(1);

        // Swings of 20% then a slow rise of 0.01% a bar: the rise never reverses by 5%, so no new pivot appears.
        var start = new DateTime(2021, 1, 4);
        var closes = Enumerable.Range(0, 200).Select(i => 100 + 20 * Math.Sin(i * .2))
            .Concat(Enumerable.Range(1, 2000).Select(i => 100 * Math.Pow(1.0001, i))).ToArray();
        var bars = closes.Select((c, i) => new Bar(start.AddDays(i), c, c, c, c, 1000)).ToArray();
        var full = new ZigZag(); var tail = new ZigZag();
        using var fullRun = await new StockIndicatorBuilder().ConfigureSource(Bars.From(bars)).ConfigureIndicators(full).BuildAsync();
        using var tailRun = await new StockIndicatorBuilder().ConfigureSource(Bars.From(bars.Skip(1000).ToArray()))
            .ConfigureIndicators(tail).BuildAsync();

        var f = fullRun[full].ToArray(); var t = tailRun[tail].ToArray();
        var lastDifferent = -1;
        for (var j = 0; j < t.Length; j++)
        {
            if (!(Math.Abs(f[1000 + j] - t[j]) <= 1e-6 * Math.Max(1, Math.Abs(t[j])))) lastDifferent = j;
        }
        lastDifferent.Should().BeGreaterThanOrEqualTo(1000, "bars far past the cut still depend on what came before it");
    }
}
