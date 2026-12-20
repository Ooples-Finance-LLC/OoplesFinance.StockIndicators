using OoplesFinance.StockIndicators.Enums;
using OoplesFinance.StockIndicators.Helpers;
using Number = OoplesFinance.StockIndicators.Helpers.MacZWindow.Number;

namespace OoplesFinance.StockIndicators.Tests.Unit.HelpersTests;

// A recursive state that converges on a constant input keeps a residual of 2^-n or 3^-n. Its exact form outgrows
// Number.StateBits after a few thousand bars; past that point the state is bounded around its input, so the residual,
// and every sign, ordering and ratio read from it, must survive. Rounding the absolute state would round it onto the
// input instead. Each case runs well past the bar where the bound first applies.
public sealed class BoundedRecursiveStateTests
{
    private const int Tail = 6000;

    [Fact]
    public void AnEmaConvergingOnItsInputNeverReachesIt()
    {
        // EMA length 2 seeds on the mean of its first two inputs (0 and 1, so 1/2), then ema_n = (ema_{n-1} + 2 * 1) / 3:
        // 1 - ema_n = 3^-(n-1) / 2 exactly, so successive residuals keep the ratio 1/3 from tail bar 2 on.
        var average = new UnroundedMovingAverage(MovingAvgType.ExponentialMovingAverage, 2);
        average.Next(Number.Of(0), true);
        var one = Number.Of(1); var previous = Number.Of(0);
        for (var n = 1; n <= Tail; n++)
        {
            var ema = average.Next(one, true);
            (ema - one).Sign.Should().BeNegative("bar {0} of the constant tail is still below its input", n);
            // The ratio a consumer such as TurboScaler normalizes by: (1 - ema_n) / (1 - ema_{n-1}) = 1/3.
            if (n > 1) (one - ema).Divide(one - previous).Publish().Should().BeApproximately(1d / 3, 1e-15, "bar {0}", n);
            previous = ema;
        }
    }

    [Fact]
    public void TheZDistanceScoreOfAConvergingMeanStaysPut()
    {
        // EMA length 3 over 0, 0, 0 then 1s: the residual on tail bar n is 2^-n and the score is 1/sqrt(7).
        var window = new ZDistanceWindow(MovingAvgType.ExponentialMovingAverage, 3);
        for (var i = 0; i < 3; i++) window.Next(0, 1, true);
        for (var n = 1; n <= Tail; n++)
        {
            var score = window.Next(1, 1, true);
            if (n > 3) score.Should().BeApproximately(1 / Math.Sqrt(7), 1e-15, "tail bar {0}", n);
        }
    }

    [Fact]
    public void TheTrueRangeAdjustedLineKeepsRisingTowardsAConstantInput()
    {
        // Length 1 bypasses certification. With mult .5 the line after n tail bars is 1 - 2^-n: its slope stays
        // positive and shrinking, so every tail bar is a Buy.
        var window = new TrueRangeAdjustedWindow(1, .5);
        window.Next(0, 1, 0, true);
        for (var n = 1; n <= Tail; n++)
        {
            var (_, trade) = window.Next(1, 1, 0, true);
            if (n > 1) trade.Should().Be(Signal.Buy, "tail bar {0} still rises by 2^-{0}", n);
        }
    }

    [Fact]
    public void AHampelLineConvergingOnAConstantInputNeverReachesIt()
    {
        // Constant input 1 is never an outlier, so the line is an EMA of 1s from 0: 1 - 2^-n with length 3.
        var window = new HampelWindow(3, 3);
        for (var n = 1; n <= Tail; n++)
            (window.NextExact(1, true) - PeriodicChannelWindow.Number.Of(1)).Sign.Should().BeNegative("bar {0}", n);
    }
}
