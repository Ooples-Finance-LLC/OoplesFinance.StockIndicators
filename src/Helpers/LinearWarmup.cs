using System.Collections.Concurrent;

namespace OoplesFinance.StockIndicators.Helpers;

/// <summary>
/// Warm-ups derived, not sampled, for the linear recursions with fixed coefficients.
/// </summary>
/// <remarks>
/// A run and the same run started later see the same inputs from the cut on. Their difference is the
/// recursion's free response from the difference of their states at the cut. The later run starts from zero,
/// so that difference is the earlier run's state. Each state is at most the l1 norm of its impulse response
/// times the largest input. The warm-up is the 1-based bar after which the free response from any such state
/// stays within <see cref="Tolerance"/> of the output. It assumes the largest input over the filter's memory is
/// at most <see cref="InputOverOutput"/> times the output, which holds for prices that have not halved or
/// doubled over that memory. A recursion that does not forget, whose slowest pole is not inside the unit
/// circle, never stops depending on earlier history, and its warm-up is <see cref="int.MaxValue"/>.
/// </remarks>
internal static class LinearWarmup
{
    internal const double Tolerance = 1e-6;
    internal const double InputOverOutput = 2;

    // Bars past the slowest e-fold covered: exp(-50) leaves room for the polynomial factor of repeated poles.
    private const double EFolds = 50;
    // Past this many bars the bound is no use to a caller, and it costs too much to derive.
    private const int LongestHorizon = 4_000_000;

    /// <summary>One update in place: <paramref name="state"/> and the input in, the next state and the output out.</summary>
    internal delegate double Step(double[] state, double input);

    private static readonly ConcurrentDictionary<(double, double), int> Leadings = new();
    private static readonly ConcurrentDictionary<(double, double), int> DoubleSmoothings = new();
    private static readonly Lazy<int> ChebyshevBound = new(() =>
    {
        var bound = 1;
        for (var wave = 0; wave < ChebyshevWaveWindow.Waves; wave++)
        {
            var w = wave;
            bound = Math.Max(bound, Bound(6, (x, u) => ChebyshevWaveWindow.Step(w, x, u), ChebyshevWaveWindow.Radius(w)));
            bound = Math.Max(bound, Settling(6, (x, u) => ChebyshevWaveWindow.Step(w, x, u), ChebyshevWaveWindow.Radius(w)));
        }

        return bound;
    });
    // The plain filter starts from zero, so it also has to settle from that seed; the modified one is seeded with
    // its first prices, which a constant series already settles.
    private static readonly Lazy<int> EllipticBound = new(() => Math.Max(
        Bound(5, (x, u) => EllipticStep(false, x, u), EllipticRadius), Settling(5, (x, u) => EllipticStep(false, x, u), EllipticRadius)));
    private static readonly Lazy<int> ModifiedEllipticBound = new(() => Bound(5, (x, u) => EllipticStep(true, x, u), EllipticRadius));

    /// <summary>The Chebyshev low-pass filter, which publishes every wave and so waits for the slowest.</summary>
    internal static int Chebyshev() => ChebyshevBound.Value;

    /// <summary>The optimum elliptic filter, or its modified form, which leads each input tap.</summary>
    internal static int Elliptic(bool modified) => modified ? ModifiedEllipticBound.Value : EllipticBound.Value;

    /// <summary>
    /// Ehlers' leading indicator: a lead stage at <paramref name="alpha1"/> smoothed at <paramref name="alpha2"/>. It
    /// also has to settle from its zero seed within 19 time constants (RecurrenceWarmup), the convention it kept
    /// before, so it takes the later of the two.
    /// </summary>
    internal static int Leading(double alpha1, double alpha2) => Leadings.GetOrAdd((alpha1, alpha2), key =>
        Math.Max(RecurrenceWarmup.Leading(19, key.Item1, key.Item2),
            Bound(3, (x, u) => LeadingStep(key.Item1, key.Item2, x, u), Math.Max(Math.Abs(1 - key.Item1), Math.Abs(1 - key.Item2)))));

    /// <summary>
    /// Double exponential smoothing at level weight <paramref name="alpha"/> and trend weight <paramref name="gamma"/>.
    /// It also has to settle from its zero seed within 17.7 time constants (RecurrenceWarmup), so it takes the later.
    /// </summary>
    internal static int DoubleSmoothing(double alpha, double gamma) => DoubleSmoothings.GetOrAdd((alpha, gamma), key =>
    {
        var retain = 1 - key.Item1;
        var k = key.Item2 * (2 - key.Item2);
        return Math.Max(RecurrenceWarmup.DoubleSmoothing(17.7, key.Item1, key.Item2),
            Bound(2, (x, u) => DoubleSmoothingStep(key.Item1, key.Item2, x, u), QuadraticRadius(retain * (1 + k), retain * k)));
    });

    // The recursion LeadingWindow computes, in plain arithmetic: state is the previous price, lead and output.
    internal static double LeadingStep(double alpha1, double alpha2, double[] x, double u)
    {
        var lead = 2 * u + (alpha1 - 2) * x[0] + (1 - alpha1) * x[1];
        var output = alpha2 * lead + (1 - alpha2) * x[2];
        x[0] = u; x[1] = lead; x[2] = output;
        return output;
    }

    // The recursion DoubleSmoothingWindow computes: value = alpha * price + (1 - alpha) * (previous
    // + k * (previous - prior)), k = gamma * (2 - gamma). State is the previous value and the one before.
    internal static double DoubleSmoothingStep(double alpha, double gamma, double[] x, double u)
    {
        var value = alpha * u + (1 - alpha) * (x[0] + gamma * (2 - gamma) * (x[0] - x[1]));
        x[1] = x[0]; x[0] = value;
        return value;
    }

    /// <summary>
    /// The input magnitude an oscillator's warm-up assumes. An oscillator crosses zero, so its output is compared to an
    /// absolute 1e-6, and how long the memory of earlier history takes to fall under that depends on how large the
    /// input is. Up to this magnitude the warm-up guarantees it; above it, about ln(P / 1e4) / -ln(r) more bars are
    /// needed, where r is the slowest smoother's retention.
    /// </summary>
    internal const double OscillatorInputMagnitude = 1e4;
    internal const double OscillatorTolerance = 1e-6;

    private static readonly ConcurrentDictionary<(int, int, int), int> McClellans = new();

    /// <summary>
    /// The McClellan oscillator at its exponential averages: a fast and slow average of net advances, their
    /// difference, and an average of that as the signal, all published.
    /// </summary>
    /// <remarks>
    /// Each average is the running mean of its first length values and exponential after, at retention
    /// 1 - 2 / (length + 1). From the bar every stage is exponential on, the run and the one started later follow
    /// the same recursion, so they differ by its free response. There each average lies within the range of what
    /// it averaged, so the two runs' fast and slow averages differ by at most twice the input magnitude, and their
    /// signals by at most four times it. The warm-up is the 1-based bar from which every output stays within
    /// <see cref="OscillatorTolerance"/>, for net advances up to <see cref="OscillatorInputMagnitude"/>.
    /// </remarks>
    internal static int McClellan(int fastLength, int slowLength, int signalLength) =>
        McClellans.GetOrAdd((fastLength, slowLength, signalLength), key =>
        {
            int fast = Math.Max(1, key.Item1), slow = Math.Max(1, key.Item2), signal = Math.Max(1, key.Item3);
            double Retention(int length) => length == 1 ? 0 : 1 - 2d / (length + 1d);
            double rf = Retention(fast), rs = Retention(slow), rg = Retention(signal);
            var seeded = Math.Max(fast, Math.Max(slow, signal));
            var free = Free(3, (x, outputs) =>
            {
                x[0] *= rf; x[1] *= rs;
                var macd = x[0] - x[1];
                x[2] = rg * x[2] + (1 - rg) * macd;
                outputs[0] = macd; outputs[1] = x[2]; outputs[2] = macd - x[2];
            }, 3, new[] { 2 * OscillatorInputMagnitude, 2 * OscillatorInputMagnitude, 4 * OscillatorInputMagnitude },
                OscillatorTolerance, Math.Max(rf, Math.Max(rs, rg)));
            return free == int.MaxValue ? int.MaxValue : (int)Math.Min(int.MaxValue, (long)seeded + free);
        });

    /// <summary>One free step in place, writing each output.</summary>
    internal delegate void FreeStep(double[] state, double[] outputs);

    /// <summary>
    /// The number of free steps after which every output of <paramref name="step"/> stays within
    /// <paramref name="tolerance"/>, starting from any state whose components are at most
    /// <paramref name="difference"/> in magnitude: one more than the last step that can still exceed it.
    /// </summary>
    internal static int Free(int states, FreeStep step, int outputs, double[] difference, double tolerance, double radius)
    {
        var bars = Horizon(radius);
        if (bars == int.MaxValue)
        {
            return int.MaxValue;
        }

        var unit = new double[states][];
        for (var i = 0; i < states; i++) { unit[i] = new double[states]; unit[i][i] = 1; }
        var read = new double[outputs];
        var worst = new double[outputs];
        var last = -1;
        for (var n = 0; n < bars; n++)
        {
            Array.Clear(worst, 0, outputs);
            for (var i = 0; i < states; i++)
            {
                step(unit[i], read);
                for (var k = 0; k < outputs; k++) worst[k] += Math.Abs(read[k]) * difference[i];
            }

            for (var k = 0; k < outputs; k++) if (worst[k] > tolerance) last = n;
        }

        // Step n is the bar n + 1 past the seeded one; the first bar within tolerance follows the last one outside.
        return last + 2;
    }

    /// <summary>The largest root magnitude of z^2 - b z + c.</summary>
    internal static double QuadraticRadius(double b, double c)
    {
        var discriminant = b * b - 4 * c;
        return discriminant >= 0
            ? Math.Max(Math.Abs((b + Math.Sqrt(discriminant)) / 2), Math.Abs((b - Math.Sqrt(discriminant)) / 2))
            : Math.Sqrt(Math.Abs(c));
    }

    private static readonly double EllipticRadius = QuadraticRadius(EllipticWindow.Feedback1, EllipticWindow.Feedback2);

    internal static double EllipticStep(bool modified, double[] x, double u)
    {
        double Tap(double current, double previous) => modified ? 2 * current - previous : current;
        var output = EllipticWindow.Tap0 * Tap(u, x[0]) + EllipticWindow.Tap1 * Tap(x[0], x[1])
            + EllipticWindow.Tap2 * Tap(x[1], x[2]) + EllipticWindow.Feedback1 * x[3] - EllipticWindow.Feedback2 * x[4];
        x[2] = x[1]; x[1] = x[0]; x[0] = u; x[4] = x[3]; x[3] = output;
        return output;
    }

    /// <summary>
    /// The 1-based bar from which <paramref name="step"/>, started from zero on a constant price of
    /// <see cref="SettlingPrice"/>, stays within <see cref="SettlingTolerance"/> of where it settles: the convention
    /// the recursions' WarmupRule multiples and the warm-up sweep use.
    /// </summary>
    internal static int Settling(int states, Step step, double radius)
    {
        var bars = Horizon(radius);
        if (bars == int.MaxValue)
        {
            return int.MaxValue;
        }

        var x = new double[states];
        var outputs = new double[bars];
        for (var n = 0; n < bars; n++) outputs[n] = step(x, SettlingPrice);
        var settled = outputs[bars - 1];
        var last = -1;
        for (var n = 0; n < bars; n++) if (Math.Abs(outputs[n] - settled) > SettlingTolerance) last = n;
        // A caller discards this many bars: every one before the last unsettled output, and that one.
        return Math.Max(1, last + 1);
    }

    internal const double SettlingPrice = 50;
    internal const double SettlingTolerance = 1e-6;

    // Enough bars for the slowest pole to decay by EFolds, or int.MaxValue for one that does not decay or that
    // would take longer than LongestHorizon.
    private static int Horizon(double radius)
    {
        if (double.IsNaN(radius) || radius >= 1)
        {
            return int.MaxValue;
        }

        var horizon = radius <= 0 ? 64d : Math.Ceiling(EFolds / -Math.Log(radius)) + 64;
        return horizon > LongestHorizon ? int.MaxValue : (int)horizon;
    }

    /// <summary>
    /// The 1-based bar from which the free response of <paramref name="step"/> stays within tolerance, for a
    /// recursion of <paramref name="states"/> states whose slowest pole has magnitude <paramref name="radius"/>.
    /// </summary>
    internal static int Bound(int states, Step step, double radius)
    {
        var bars = Horizon(radius);
        if (bars == int.MaxValue)
        {
            return int.MaxValue;
        }

        // The l1 norm of each state's impulse response bounds that state for inputs bounded by one.
        var norm = new double[states];
        var x = new double[states];
        step(x, 1);
        for (var n = 0; n < bars; n++)
        {
            for (var i = 0; i < states; i++) norm[i] += Math.Abs(x[i]);
            step(x, 0);
        }

        // The output a constant input settles at, against which the tolerance is relative.
        x = new double[states];
        var settled = 0d;
        for (var n = 0; n < bars; n++) settled = step(x, 1);
        var limit = Tolerance * Math.Abs(settled) / InputOverOutput;

        // The free response from each unit state, weighted by how large that state can be.
        var free = new double[states][];
        for (var i = 0; i < states; i++) { free[i] = new double[states]; free[i][i] = 1; }
        var last = -1;
        for (var n = 0; n < bars; n++)
        {
            var worst = 0d;
            for (var i = 0; i < states; i++) worst += Math.Abs(step(free[i], 0)) * norm[i];
            if (worst > limit) last = n;
        }

        // Output n is published after n + 1 updates; 1-based, the first bar within tolerance is two past it.
        return last < 0 ? 1 : last + 2;
    }
}
