using OoplesFinance.StockIndicators.Enums;
using OoplesFinance.StockIndicators.Indicators;
using OoplesFinance.StockIndicators.Models;

namespace OoplesFinance.StockIndicators.Tests.Unit.ModelsTests;

/// <summary>
/// The hidden removed signatures an old binary still calls: each must still exist, accept the extreme values it
/// used to, and build an indicator that keeps every output bit of the current one. The constructor drops the
/// value, so this checks the forwarding, not the option's inertness; that the option itself has no effect where
/// it can still be set, on the options types, is <see cref="InertSpecOptionsTests"/>.
/// </summary>
public sealed class RemovedInertArgumentTests
{
    private static readonly int[] Extremes = [int.MinValue, 0, 1, 7, 65, int.MaxValue];
    private static readonly MovingAvgType[] Averages = [MovingAvgType.SimpleMovingAverage, MovingAvgType.ExponentialMovingAverage,
        MovingAvgType.WeightedMovingAverage, MovingAvgType.WildersSmoothingMethod, (MovingAvgType)0, (MovingAvgType)1,
        (MovingAvgType)int.MaxValue];

    private static Bar[] Wave(int count) => Enumerable.Range(0, count).Select(i => 10 + Math.Sin(i * .7))
        .Select((v, i) => new Bar(default, i % 5 == 0 ? v - .25 : v, v + Math.Abs(Math.Cos(i)), v - .5, v, 1 + i % 3))
        .ToArray();

    private static object?[][] Ints(int arity, int fixedValue, int position) => Extremes
        .Select(e => Enumerable.Range(0, arity).Select(i => (object?)(i == position ? e : fixedValue)).ToArray()).ToArray();

    [Fact]
    public Task AdaptiveRsiIgnoresBothRemovedLengths() => InertOptionCheck.LegacyArgumentsMatchCurrent(new AdaptiveRsi(), Wave(65),
        [int.MinValue, int.MaxValue], [100, 1], [5, 20]);

    [Fact]
    public Task ChandeCompositeIgnoresBothRemovedPeriods() => InertOptionCheck.LegacyArgumentsMatchCurrent(
        new ChandeCompositeMomentumIndex(), Wave(65), [int.MinValue, int.MaxValue], [3, 10], [1, 1]);

    [Fact]
    public Task DeviationScaledSuperSmootherIgnoresPoles() => InertOptionCheck.LegacyArgumentsMatchCurrent(
        new EhlersDeviationScaledSuperSmoother(3), Wave(65), Ints(2, 3, 1));

    [Fact]
    public Task DiNapoliPercentagePriceOscillatorIgnoresItsLength() => InertOptionCheck.LegacyArgumentsMatchCurrent(
        new DiNapoliPercentagePriceOscillator(), Wave(65), Ints(1, 0, 0));

    [Fact]
    public Task DoubleSmoothedStrengthIgnoresItsPeriod() => InertOptionCheck.LegacyArgumentsMatchCurrent(
        new DoubleSmoothedRelativeStrengthIndex(), Wave(65), Ints(1, 0, 0));

    [Fact]
    public Task DynamicMomentumIndexIgnoresItsLength() => InertOptionCheck.LegacyArgumentsMatchCurrent(
        new DynamicMomentumIndex(), Wave(65), Ints(1, 0, 0));

    [Fact]
    public Task KurtosisIgnoresItsLength() => InertOptionCheck.LegacyArgumentsMatchCurrent(new KurtosisIndicator(), Wave(257), Ints(1, 0, 0));

    [Fact]
    public Task RecursiveMedianFilterIgnoresAlpha() => InertOptionCheck.LegacyArgumentsMatchCurrent(
        new EhlersRecursiveMedianFilter(3), Wave(65),
        new[] { double.NegativeInfinity, -1, 0, .25, .5, 1, double.MaxValue, double.NaN }.Select(a => new object?[] { 3, a }).ToArray());

    [Fact]
    public Task ModifiedGannHiloIgnoresItsLookback() => InertOptionCheck.LegacyArgumentsMatchCurrent(
        new ModifiedGannHiloActivator(length: 3), Wave(65), Ints(2, 3, 0));

    [Fact]
    public Task MoveTrackerIgnoresItsLength() => InertOptionCheck.LegacyArgumentsMatchCurrent(new MoveTracker(), Wave(65), Ints(1, 0, 0));

    [Fact]
    public Task BelkhayateTimingIgnoresItsLength() => InertOptionCheck.LegacyArgumentsMatchCurrent(new BelkhayateTiming(), Wave(65), Ints(1, 0, 0));

    [Fact]
    public Task PivotDetectorIgnoresItsLength() => InertOptionCheck.LegacyArgumentsMatchCurrent(
        new PivotDetectorOscillator(), Wave(65), Ints(1, 0, 0));

    [Fact]
    public Task KeltnerChannelWidthIgnoresItsAverageType() => InertOptionCheck.LegacyArgumentsMatchCurrent(
        new KeltnerChannelWidth(3), Wave(65), Averages.Select(a => new object?[] { 3, a }).ToArray());

    [Fact]
    public Task SignalToNoiseV2IgnoresItsAverageType() => InertOptionCheck.LegacyArgumentsMatchCurrent(
        new EhlersSignalToNoiseRatioV2(6), Wave(65), Averages.Select(a => new object?[] { 6, a }).ToArray());

    [Fact]
    public Task TfsMboOscillatorIgnoresItsLength() => InertOptionCheck.LegacyArgumentsMatchCurrent(
        new TFSMboPercentagePriceOscillator(), Wave(65), Ints(1, 0, 0));

    [Fact]
    public Task StandardDeviationVolatilityIgnoresItsAnnualizationFactor() => InertOptionCheck.LegacyArgumentsMatchCurrent(
        new StandardDeviationVolatility(2), Wave(65), Ints(2, 2, 1));
}
