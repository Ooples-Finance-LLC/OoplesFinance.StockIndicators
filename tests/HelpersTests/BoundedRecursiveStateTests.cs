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

    // The transitions below change the input after a long converging run, so the 2^-n correction the run left behind
    // must survive the change of anchor. Dyadic states stay exact, so it does.

    [Fact]
    public void TheTrueRangeAdjustedTradeSeesTheCorrectionAfterTheInputChanges()
    {
        // Exact trades, from the published definition in rational arithmetic, for 0, 5000 ones, 0, then .5s
        // (length 1, mult .5, high 1, low 0): the 0.5 bar after the 0 still rises by 2^-5002 and accelerates.
        var window = new TrueRangeAdjustedWindow(1, .5);
        window.Next(0, 1, 0, true);
        var trades = new List<Signal>();
        for (var n = 0; n < 5000; n++) trades.Add(window.Next(1, 1, 0, true).Trade);
        trades.Add(window.Next(0, 1, 0, true).Trade);
        for (var n = 0; n < 4; n++) trades.Add(window.Next(.5, 1, 0, true).Trade);
        trades.Skip(trades.Count - 6).Should().Equal(Signal.Buy, Signal.StrongSell, Signal.StrongBuy, Signal.Buy, Signal.Buy, Signal.Buy);
    }

    [Fact]
    public void AWildersAverageKeepsItsCorrectionAcrossAChangeOfInput()
    {
        // Wilder length 2 halves the distance to each input. After 5000 ones and a 0 the mean sits 2^-5001 below .5;
        // each later .5 halves that residual, which stays negative and in ratio 1/2 (a consumer normalizing successive
        // means, as TurboScaler does, reads exactly this ratio).
        var average = new UnroundedMovingAverage(MovingAvgType.WildersSmoothingMethod, 2);
        average.Next(Number.Of(0), true);
        for (var n = 0; n < 5000; n++) average.Next(Number.Of(1), true);
        average.Next(Number.Of(0), true);
        var half = Number.Of(.5); Number? previous = null;
        for (var n = 1; n <= 20; n++)
        {
            var residual = average.Next(half, true) - half;
            residual.Sign.Should().BeNegative("tail bar {0} keeps the correction", n);
            if (previous is { } last) residual.Divide(last).Publish().Should().Be(.5, "tail bar {0}", n);
            previous = residual;
        }
    }

    [Fact]
    public void TheZDistanceScoreSurvivesAChangeOfInput()
    {
        // EMA length 3 over 0, 0, 0, 6000 ones, 0, then .5s: once the 0 has left the score's window the residuals
        // are r, r/2, r/4 again, so the score is 1/sqrt(7) as on a constant tail.
        var window = new ZDistanceWindow(MovingAvgType.ExponentialMovingAverage, 3);
        for (var i = 0; i < 3; i++) window.Next(0, 1, true);
        for (var n = 0; n < Tail; n++) window.Next(1, 1, true);
        window.Next(0, 1, true);
        for (var n = 1; n <= 20; n++)
        {
            var score = window.Next(.5, 1, true);
            if (n > 3) score.Should().BeApproximately(1 / Math.Sqrt(7), 1e-15, ".5 bar {0}", n);
        }
    }
}
