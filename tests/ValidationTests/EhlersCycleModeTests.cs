using OoplesFinance.StockIndicators.Helpers;
using OoplesFinance.StockIndicators.Streaming;

namespace OoplesFinance.StockIndicators.Tests.Unit.ValidationTests;

/// <summary>
/// Behavioural checks of the Ehlers cycle-mode indicators against their published definitions, on planted
/// cycles where the right answer is known: the sinewave must turn at the cycle's turning points, the even
/// better sinewave must follow the cycle, and the market state must report cycle mode on a steady cycle and
/// trend mode on a trend.
/// </summary>
public sealed class EhlersCycleModeTests
{
    private const int WarmUp = 200;
    private const int Bars = 600;

    private static OhlcvBar Bar(int i, double close)
    {
        var start = new DateTime(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddMinutes(i);
        return new OhlcvBar("T", BarTimeframe.Minutes(1), start, start.AddMinutes(1), close, close, close, close, 1, true);
    }

    private static double Planted(int i, int period, double drift) => 100 + drift * i + Math.Sin(2 * Math.PI * i / period);

    private static (double[] Sine, double[] Lead) Sinewave(IStreamingIndicatorState state, int period, double drift)
    {
        var sine = new double[Bars]; var lead = new double[Bars];
        for (var i = 0; i < Bars; i++)
        {
            var outputs = state.Update(Bar(i, Planted(i, period, drift)), true, true).Outputs;
            sine[i] = outputs is not null && outputs.TryGetValue("Sine", out var s) ? s : double.NaN;
            lead[i] = outputs is not null && outputs.TryGetValue("LeadSine", out var l) ? l : double.NaN;
        }

        return (sine, lead);
    }

    /// <summary>
    /// The lead sine crossing below the sine is Ehlers' sell signal at a cycle peak, and crossing above is the
    /// buy signal at a trough. The lead runs 45 degrees ahead of the sine, so a crossing within 45 degrees
    /// (P/8 bars) of a turning point is the indicator's designed resolution; the Cybernetic Analysis version
    /// also has no lag compensation. There must be two crossings per period.
    /// </summary>
    [Theory]
    [InlineData(1, 20, 0.0)]
    [InlineData(1, 20, 0.05)]
    [InlineData(1, 30, 0.0)]
    [InlineData(2, 20, 0.0)]
    [InlineData(2, 30, 0.0)]
    public void Sinewave_crosses_at_the_turning_points_of_a_planted_cycle(int version, int period, double drift)
    {
        IStreamingIndicatorState state = version == 1 ? new EhlersSineWaveIndicatorV1State() : new EhlersSineWaveIndicatorV2State();
        var (sine, lead) = Sinewave(state, period, drift);

        var crossings = 0;
        for (var i = WarmUp + 1; i < Bars; i++)
        {
            var before = sine[i - 1] - lead[i - 1]; var after = sine[i] - lead[i];
            if (Math.Sign(before) == Math.Sign(after)) continue;
            crossings++;
            // Turning points of sin(2 pi i / P) are at i = P/4 (peak) and 3P/4 (trough) modulo P.
            var phase = ((i % period) + period) % period; var quarter = period / 4.0;
            var distance = Math.Min(Math.Abs(phase - quarter), Math.Abs(phase - 3 * quarter));
            distance.Should().BeLessThanOrEqualTo(period / 8.0, $"crossing at bar {i} must be at a turning point");
        }

        var perPeriod = crossings * (double)period / (Bars - WarmUp);
        perPeriod.Should().BeInRange(1.8, 2.2);
    }

    [Fact]
    public void Even_better_sinewave_follows_a_planted_cycle()
    {
        var state = new EhlersEvenBetterSineWaveIndicatorState(); var agree = 0;
        for (var i = 0; i < Bars; i++)
        {
            var wave = state.Update(Bar(i, Planted(i, 20, 0)), true, false).Value;
            if (i >= WarmUp && Math.Sign(wave) == Math.Sign(Math.Sin(2 * Math.PI * i / 20))) agree++;
        }

        (agree / (double)(Bars - WarmUp)).Should().BeGreaterThan(0.8);
    }

    /// <summary>
    /// Ehlers' market state: the correlation angle advances about 360/P degrees a bar in a cycle and stalls in
    /// a trend; a rate under nine degrees a bar is trend mode. A steady 20-bar cycle advances 18 degrees a bar.
    /// </summary>
    [Fact]
    public void Market_state_reports_cycle_mode_on_a_steady_cycle()
    {
        var state = new EhlersMarketStateIndicatorState(); var cycleMode = 0;
        for (var i = 0; i < Bars; i++)
        {
            var value = state.Update(Bar(i, Planted(i, 20, 0)), true, false).Value;
            if (i >= WarmUp && value == 0) cycleMode++;
        }

        (cycleMode / (double)(Bars - WarmUp)).Should().BeGreaterThan(0.95);
    }

    /// <remarks>
    /// Only the mode is asserted, not the direction. Ehlers' code never lets the angle step backwards
    /// (<c>If Angle[1] - Angle &lt; 270 and Angle &lt; Angle[1] Then Angle = Angle[1]</c>), so on a trend the angle
    /// freezes wherever it was and the sign of the state depends on history, not on the slope.
    /// </remarks>
    [Theory]
    [InlineData(0.05)]
    [InlineData(-0.05)]
    public void Market_state_reports_trend_mode_on_a_trend(double slope)
    {
        var state = new EhlersMarketStateIndicatorState(); var trendMode = 0;
        for (var i = 0; i < Bars; i++)
        {
            var value = state.Update(Bar(i, 100 + slope * i), true, false).Value;
            if (i >= WarmUp && (value == 1 || value == -1)) trendMode++;
        }

        (trendMode / (double)(Bars - WarmUp)).Should().BeGreaterThan(0.95);
    }

    /// <summary>
    /// The published loop lengths: Rocket Science uses IntPortion(SmoothPeriod + .5) bars and Cybernetic
    /// Analysis uses IntPortion(Period) bars; neither rounds up.
    /// </summary>
    [Theory]
    [InlineData(15.0, 15)]
    [InlineData(15.0 - 1e-12, 15)]
    [InlineData(15.7, 15)]
    [InlineData(15.2, 15)]
    public void Cybernetic_sinewave_spans_the_integer_part_of_the_period(double period, int expected) =>
        CyberSineWindow.DominantCycleBars(period).Should().Be(expected);

    [Theory]
    [InlineData(15.0, 15)]
    [InlineData(15.4, 15)]
    [InlineData(15.5, 16)]
    [InlineData(15.7, 16)]
    public void Rocket_science_sinewave_spans_the_rounded_smooth_period(double smoothPeriod, int expected) =>
        MamaDerivedWindow.SinewaveCycleBars(smoothPeriod).Should().Be(expected);
}
