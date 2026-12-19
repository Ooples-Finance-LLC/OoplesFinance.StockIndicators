using OoplesFinance.StockIndicators.Helpers;

namespace OoplesFinance.StockIndicators.Tests.Unit.ValidationTests;

public sealed class RecurrenceWarmupTests
{
    [Fact]
    public void DefaultsKeepTheirMeasuredWarmups()
    {
        // Measured on the recurrences: double smoothing's error stays within e^-17.7 of the input from bar 1761,
        // the leading filter's within e^-19 from bar 71. The slowest pole alone said 1762 and 67, and the leading
        // filter is still 1.75e-8 off at bar 67 (the tolerance is 5.6e-9): two poles of 0.75 and 0.67 in series.
        Assert.Equal(1761, RecurrenceWarmup.DoubleSmoothing(17.7, .01, .9));
        Assert.Equal(71, RecurrenceWarmup.Leading(19, .25, .33));
        Assert.True(Math.Abs(new LeadingWindowRun(.25, .33).After(67) - 50) > 50 * Math.Exp(-19));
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

    [Theory]
    [InlineData(1.9, .5)]
    [InlineData(.5, .5)]
    [InlineData(.1, .1)]
    [InlineData(.1, .1001)]
    [InlineData(.99995, .99995)]
    public void TwoStagesInSeriesStaySettledFromTheirWarmup(double gain1, double gain2)
    {
        // The output is settled from the warm-up on, and not on the bar before it: the slower pole alone does not
        // say when, since equal or nearly equal gains add a transient and a damping second stage can remove one.
        var bars = RecurrenceWarmup.Bars(19, gain1, gain2);
        double first = 0, second = 0;
        for (var i = 1; i <= 4 * bars + 10; i++)
        {
            first = (gain1 * 50) + ((1 - gain1) * first);
            second = (gain2 * first) + ((1 - gain2) * second);
            if (i == bars - 1) Assert.True(Math.Abs(second - 50) > 50 * Math.Exp(-19), "the warm-up is longer than needed");
            if (i >= bars) Assert.InRange(Math.Abs(second - 50), 0, 50 * Math.Exp(-19) * (1 + 1e-9));
        }
    }

    [Theory]
    [InlineData(.25, .33)]
    [InlineData(.99995, .99995)]
    [InlineData(.5, .5)]
    [InlineData(.1, .1)]
    [InlineData(.1, .1001)]
    public void TheLeadingFilterStaysSettledFromItsWarmup(double alpha1, double alpha2)
    {
        // Equal or nearly equal poles add a transient the slowest pole alone does not show: at gains of 0.99995 the
        // pole rule said two bars, where the output is still 50.005 on a constant 50.
        var bars = RecurrenceWarmup.Leading(19, alpha1, alpha2);
        var window = new LeadingWindow(alpha1, alpha2);
        for (var i = 1; i <= 4 * bars + 10; i++)
        {
            var value = window.Next(50, true);
            if (i >= bars) Assert.InRange(Math.Abs(value - 50), 0, 50 * Math.Exp(-19) * (1 + 1e-6));
        }
        Assert.True(Math.Abs(new LeadingWindowRun(alpha1, alpha2).After(bars - 1) - 50) > 50 * Math.Exp(-19)
            || bars == 2, "the warm-up is not longer than the filter needs");
    }

    private sealed class LeadingWindowRun(double alpha1, double alpha2)
    {
        public double After(int bars)
        {
            var window = new LeadingWindow(alpha1, alpha2);
            var value = 0d;
            for (var i = 0; i < bars; i++) value = window.Next(50, true);
            return value;
        }
    }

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
        // 17.7 time constants leave e^-17.7 (about 2e-8) of the seed's error of 50, on that bar and every later one.
        for (var i = 1; i <= 2 * bars + 10; i++)
        {
            var value = window.Next(50, true);
            if (i >= bars) Assert.InRange(Math.Abs(value - 50), 0, 50 * Math.Exp(-17.7) * (1 + 1e-6));
        }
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
