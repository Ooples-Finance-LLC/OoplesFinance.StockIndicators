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
        "FractalChaosOscillator", "DynamicMomentumIndex", "NetVolume", "TrendDetection", "ZigZag", "PivotPoint",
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
        return (IIndicator)ctor.Invoke(arguments);
    }

    // The 1-based bar from which the run over the second half matches the full run on every output.
    private static async Task<int> FirstIndependentBar(string name, Bar[] bars)
    {
        var full = Create(name);
        var tail = Create(name);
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
}
