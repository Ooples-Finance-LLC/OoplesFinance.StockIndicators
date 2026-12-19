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
    /// Sine - Lead = sin(phi) - sin(phi + 45) = -2 sin(22.5) cos(phi + 22.5), which turns positive at
    /// phi = 67.5 degrees, just before the peak: a rising crossing must be at a peak and a falling one at a trough.
    /// A bar where Sine equals Lead exactly is not a crossing by itself; the sign is compared with the last
    /// nonzero one, so it is counted once.
    /// </summary>
    [Theory]
    [InlineData(1, 20, 0.0, .07)]
    [InlineData(1, 20, 0.05, .07)]
    [InlineData(1, 30, 0.0, .07)]
    [InlineData(2, 20, 0.0, .07)]
    [InlineData(2, 20, 0.05, .07)]
    [InlineData(2, 30, 0.0, .07)]
    public void Sinewave_crosses_at_the_turning_points_of_a_planted_cycle(int version, int period, double drift, double alpha)
    {
        IStreamingIndicatorState state = version == 1 ? new EhlersSineWaveIndicatorV1State() : new EhlersSineWaveIndicatorV2State(alpha: alpha);
        var (sine, lead) = Sinewave(state, period, drift);

        var crossings = 0; var last = Math.Sign(sine[WarmUp] - lead[WarmUp]);
        for (var i = WarmUp + 1; i < Bars; i++)
        {
            var sign = Math.Sign(sine[i] - lead[i]);
            if (sign == 0) continue;
            if (last == 0 || sign == last) { last = sign; continue; }
            last = sign; crossings++;
            // Turning points of sin(2 pi i / P) are at i = P/4 (peak) and 3P/4 (trough) modulo P.
            var phase = ((i % period) + period) % period; var turn = sign > 0 ? period / 4.0 : 3 * period / 4.0;
            var distance = Math.Abs(phase - turn); distance = Math.Min(distance, period - distance);
            distance.Should().BeLessThanOrEqualTo(period / 8.0,
                $"a {(sign > 0 ? "rising" : "falling")} crossing at bar {i} must be at a {(sign > 0 ? "peak" : "trough")}");
        }

        var perPeriod = crossings * (double)period / (Bars - WarmUp);
        perPeriod.Should().BeInRange(1.8, 2.2);
    }

    /// <summary>
    /// Cybernetic Analysis filters with the caller's alpha, so a different alpha must change the cycle and with it
    /// the sinewave; before the fix the filter was pinned at .07 whatever was passed.
    /// </summary>
    [Fact]
    public void Cybernetic_sinewave_uses_the_callers_alpha()
    {
        var (standard, _) = Sinewave(new EhlersSineWaveIndicatorV2State(alpha: .07), 20, 0);
        var (custom, _) = Sinewave(new EhlersSineWaveIndicatorV2State(alpha: .2), 20, 0);
        var (explicitDefault, _) = Sinewave(new EhlersSineWaveIndicatorV2State(), 20, 0);
        explicitDefault.Should().Equal(standard);
        custom.Skip(WarmUp).Should().NotEqual(standard.Skip(WarmUp));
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
    [InlineData(15.0 - 1e-7, 14)]
    [InlineData(1.0, 1)]
    [InlineData(0.5, 0)]
    [InlineData(-0.5, 0)]
    [InlineData(-1.5, -1)]
    public void Cybernetic_sinewave_spans_the_integer_part_of_the_period(double period, int expected) =>
        CyberSineWindow.DominantCycleBars(period).Should().Be(expected);

    [Theory]
    [InlineData(15.0, 15)]
    [InlineData(15.4, 15)]
    [InlineData(15.5, 16)]
    [InlineData(15.7, 16)]
    [InlineData(0.4, 1)]
    [InlineData(0.0, 1)]
    [InlineData(-3.0, 1)]
    public void Rocket_science_sinewave_spans_the_rounded_smooth_period(double smoothPeriod, int expected) =>
        MamaDerivedWindow.SinewaveCycleBars(smoothPeriod).Should().Be(expected);
}
