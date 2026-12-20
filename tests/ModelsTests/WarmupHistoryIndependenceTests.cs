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
    private const int Prefix = 1500;
    private const int Total = 3000;
    private static readonly int[] Seeds = { 3, 101, 977, 5003 };

    public static TheoryData<string> Fixed() => new()
    {
        "TrueRange", "ParabolicSar", "SpecialK", "TypicalPrice", "MedianPrice", "WeightedClose", "AveragePrice",
        "FractalChaosOscillator", "DynamicMomentumIndex", "NetVolume", "TrendDetection", "PivotPoint",
        "Range", "DemandIndex", "ChandeCompositeMomentumIndex", "AdaptiveRsi", "MarketFacilitationIndex",
        "ChandeMomentumOscillatorAbsoluteAverage", "ChandeMomentumOscillatorAverage", "DemandOscillator",
        "DoubleSmoothedRelativeStrengthIndex", "CCTStochRelativeStrengthIndex",
        "ChandeMomentumOscillatorAverageDisparityIndex", "DiNapoliPercentagePriceOscillator", "FastSlowRsiOscillator",
        "FastSlowStochasticOscillator", "PivotDetectorOscillator", "SupportAndResistanceOscillator",
        "McClellanOscillator", "TFSMboPercentagePriceOscillator", "IchimokuChikouSpan", "BelkhayateTiming",
        "MoveTracker", "FullTypicalPrice", "KurtosisIndicator", "EhlersModifiedOptimumEllipticFilter",
        "EhlersVariableIndexDynamicAverage", "InverseFisherTransformCore", "FollowingAdaptiveMovingAverage",
        "EhlersMesaAdaptiveMovingAverage",
    };

    private static Bar[] Series(int seed) => Enumerable.Range(0, Total).Select(i =>
    {
        var c = 100 + 10 * Math.Sin((i + seed) * 0.21 * (1 + seed % 7 / 10.0)) + 4 * Math.Sin((i + seed) * 1.7)
            + 0.05 * i * (seed % 2 == 0 ? 1 : -1) + 3 * Math.Sin(i * i * 0.0001 * (seed % 5 + 1));
        var h = c + 1 + Math.Abs(Math.Sin((i + seed) * 0.9));
        var l = c - 1 - Math.Abs(Math.Cos((i + seed) * 0.6));
        var o = (h + l) / 2 + 0.3 * Math.Sin((i + seed) * 2.3);
        return new Bar(new DateTime(2021, 1, 4).AddDays(i), o, h, l, c, 1000 + 300 * Math.Sin((i + seed) * 0.37));
    }).ToArray();

    private static IIndicator Create(string name)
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

    // The 1-based bar from which the run over the second half matches the full run on every output.
    private static Task<int> FirstIndependentBar(string name, Bar[] bars) => FirstIndependentBar(() => Create(name), bars);

    private static async Task<int> FirstIndependentBar(Func<IIndicator> create, Bar[] bars)
    {
        var full = create();
        var tail = create();
        using var fullRun = await new StockIndicatorBuilder().ConfigureSource(Bars.From(bars))
            .ConfigureIndicators(full).BuildAsync();
        using var tailRun = await new StockIndicatorBuilder().ConfigureSource(Bars.From(bars.Skip(Prefix).ToArray()))
            .ConfigureIndicators(tail).BuildAsync();
        var first = 0;
        for (var o = 0; o < full.Outputs.Count; o++)
        {
            var f = fullRun[full.Outputs[o]].ToArray();
            var t = tailRun[tail.Outputs[o]].ToArray();
            for (var j = 0; j < t.Length; j++)
            {
                var x = f[Prefix + j];
                var y = t[j];
                var same = (double.IsNaN(x) && double.IsNaN(y)) || Math.Abs(x - y) <= 1e-6 * Math.Max(1, Math.Abs(x));
                if (!same)
                {
                    first = Math.Max(first, j + 1);
                }
            }
        }

        return first + 1;
    }

    [Theory]
    [MemberData(nameof(Fixed))]
    public async Task TheOutputStopsDependingOnEarlierHistoryAtItsWarmupBar(string name)
    {
        var warmup = Create(name).WarmupBars;
        warmup.Should().BeGreaterThan(0, "{0} needs at least the bar it reads", name);

        var latest = 0;
        foreach (var seed in Seeds)
        {
            var bar = await FirstIndependentBar(name, Series(seed));
            bar.Should().BeLessThanOrEqualTo(warmup, "{0} on series {1} must be independent of earlier history from its warm-up bar", name, seed);
            latest = Math.Max(latest, bar);
        }

        latest.Should().Be(warmup, "{0}'s warm-up is the latest bar it still depended on earlier history, not more", name);
    }

    /// <summary>
    /// The same indicators with every stage length doubled. A measured warm-up was taken at the defaults; what it
    /// needed past the longest stage has to ride on a longer stage too, or a caller who lengthens one discards too
    /// little history (DMI measured 48 over a longest stage of 30 needs about 78 at 60, not 60).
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
        foreach (var seed in Seeds)
        {
            var bar = await FirstIndependentBar(lengthened, Series(seed));
            bar.Should().BeLessThanOrEqualTo(warmup,
                "{0} with its stages doubled on series {1} must be independent of earlier history from its warm-up bar", name, seed);
        }
    }

    // The indicator with every stage length doubled from its defaults, or null when it has no stage length.
    private static Func<IIndicator>? Lengthened(string name)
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
