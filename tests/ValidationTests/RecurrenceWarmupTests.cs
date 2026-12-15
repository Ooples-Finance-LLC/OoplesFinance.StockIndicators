using OoplesFinance.StockIndicators.Helpers;

namespace OoplesFinance.StockIndicators.Tests.Unit.ValidationTests;

public sealed class RecurrenceWarmupTests
{
    [Fact]
    public void DefaultsKeepTheirMeasuredWarmups()
    {
        Assert.Equal(1762, RecurrenceWarmup.DoubleSmoothing(17.7, .01, .9));
        Assert.Equal(67, RecurrenceWarmup.Leading(19, .25, .33));
    }

    [Theory]
    [InlineData(1.0, 1)]
    [InlineData(0.0, int.MaxValue)]
    [InlineData(-0.5, int.MaxValue)]
    [InlineData(2.0, int.MaxValue)]
    [InlineData(double.NaN, int.MaxValue)]
    public void GainsThatSettleAtOnceOrNeverAreExact(double gain, int expected) =>
        Assert.Equal(expected, RecurrenceWarmup.Bars(17.7, gain));

    [Fact]
    public void AGainAboveOneStillHasToDecay()
    {
        // 1.5 keeps -0.5 of the previous value: it alternates and halves, it does not forget at once.
        Assert.Equal(26, RecurrenceWarmup.Bars(17.7, 1.5));
        Assert.Equal(RecurrenceWarmup.Bars(17.7, .5), RecurrenceWarmup.Bars(17.7, 1.5));
    }

    [Fact]
    public void TheSlowerOfTwoGainsDecides() =>
        Assert.Equal(RecurrenceWarmup.Bars(19, 1.9), RecurrenceWarmup.Bars(19, 1.9, .5));

    [Theory]
    [InlineData(.01, .9)]
    [InlineData(.01, 1)]
    [InlineData(.5, .5)]
    [InlineData(1.5, 0)]
    [InlineData(.3, .1)]
    public void DoubleSmoothingHasSettledOnConstantInputAfterItsWarmup(double alpha, double gamma)
    {
        var bars = RecurrenceWarmup.DoubleSmoothing(17.7, alpha, gamma);
        var window = new DoubleSmoothingWindow(alpha, gamma);
        var value = 0d;
        for (var i = 0; i < bars; i++) value = window.Next(50, true);
        // 17.7 time constants leave e^-17.7 (about 2e-8) of the seed's error of 50.
        Assert.InRange(Math.Abs(value - 50), 0, 50 * 1e-6);
    }

    [Fact]
    public void TheLeadingFilterNeedsThePreviousPriceEvenWhenItsPolesForgetAtOnce()
    {
        Assert.Equal(2, RecurrenceWarmup.Leading(19, 1, 1));
        var window = new LeadingWindow(1, 1);
        Assert.NotEqual(50, window.Next(50, true));
        Assert.Equal(50, window.Next(50, true));
    }

    [Fact]
    public void GammaSlowsDoubleSmoothing() =>
        Assert.True(RecurrenceWarmup.DoubleSmoothing(17.7, .01, 1) > RecurrenceWarmup.DoubleSmoothing(17.7, .01, .9));

    [Fact]
    public void ANonDecayingDoubleSmoothingNeverSettles() =>
        Assert.Equal(int.MaxValue, RecurrenceWarmup.DoubleSmoothing(17.7, 0, .5));
}
