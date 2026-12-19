namespace OoplesFinance.StockIndicators.Helpers;

/// <summary>
/// Warm-up of a linear recurrence: the bars its slowest mode takes to decay by the given number of time constants.
/// </summary>
/// <remarks>
/// <para>
/// A mode that does not shrink in magnitude (a decay of one or more, or not a number) never forgets its seed, so the
/// warm-up is unbounded. A decay of exactly zero keeps nothing, so one bar settles it.
/// </para>
/// <para>
/// A second-order recurrence is not settled when its slowest pole has decayed: two equal or nearly equal poles add a
/// transient that grows like m times the pole's power before it shrinks, and the seed's error can start far larger
/// than one. Its warm-up is the first bar from which a bound on the remaining error - over every later bar, not only
/// that one - is within e^-timeConstants of the input, the error the single-pole rule allows.
/// </para>
/// </remarks>
internal static class RecurrenceWarmup
{
    /// <summary>A recurrence that keeps (1 - gain) of its previous value each bar. Gains above one alternate in sign.</summary>
    internal static int Bars(double timeConstants, double gain) => Decaying(timeConstants, Math.Abs(1 - gain));

    /// <summary>
    /// Two such recurrences in series, both seeded at zero: v1 = gain1*price + (1 - gain1)*v1', then
    /// v2 = gain2*v1 + (1 - gain2)*v2'. With equal gains the cascade is a repeated pole.
    /// </summary>
    internal static int Bars(double timeConstants, double gain1, double gain2)
    {
        double keep1 = 1 - gain1, keep2 = 1 - gain2;
        // Errors from a constant input of one: each stage starts a whole input short.
        return Settling(timeConstants, keep1, 0, gain2 * keep1, keep2, -1, -1, 0, 1);
    }

    /// <summary>
    /// Ehlers' leading filter: lead = 2*price + (alpha1 - 2)*price' + (1 - alpha1)*lead', then
    /// output = alpha2*lead + (1 - alpha2)*output', all seeded at zero. The lead reads the previous price, so the first
    /// bar is off by a whole input whatever the poles are, and only from the second bar is the error a cascade of the
    /// two poles: the lead's is one input and the output's 2*alpha2 - 1.
    /// </summary>
    internal static int Leading(double timeConstants, double alpha1, double alpha2)
    {
        double keep1 = 1 - alpha1, keep2 = 1 - alpha2;
        var after = Settling(timeConstants, keep1, 0, alpha2 * keep1, keep2, 1, (2 * alpha2) - 1, 0, 1);
        return after == int.MaxValue ? int.MaxValue : Math.Max(2, after + 1);
    }

    /// <summary>
    /// Double exponential smoothing: v = alpha*price + (1 - alpha)*(v1 + gamma*(2 - gamma)*(v1 - v2)), seeded at zero,
    /// a second-order recurrence whose companion matrix decides, so gamma matters as much as alpha.
    /// </summary>
    internal static int DoubleSmoothing(double timeConstants, double alpha, double gamma)
    {
        var trend = gamma * (2 - gamma);
        var keep = 1 - alpha;
        // The state is this bar's error and the last one's; both start a whole input short.
        return Settling(timeConstants, keep * (1 + trend), -keep * trend, 1, 0, -1, -1, 1, 0);
    }

    /// <summary>
    /// The first bar count n of at least one after which |c . A^m . e| stays within e^-timeConstants for every m of
    /// at least n, for the 2x2 matrix A = [a11 a12; a21 a22], the starting error e and the read-out c.
    /// </summary>
    /// <remarks>
    /// With the roots l1 and l2 of A (|l1| = rho the larger), A^m = l2^m I + D_m (A - l2 I), where
    /// D_m = (l1^m - l2^m)/(l1 - l2), or m l^(m-1) for a repeated root. So the error is alpha l2^m + beta D_m, and
    /// |D_m| is at most rho^(m-1) times the smaller of m and 2 rho/|l1 - l2|. Each bound only falls from where it is
    /// taken over every later bar, so the total does too, and a doubling search then a bisection find the bar.
    /// </remarks>
    private static int Settling(double timeConstants, double a11, double a12, double a21, double a22,
        double e1, double e2, double c1, double c2)
    {
        if (!IsFinite(a11) || !IsFinite(a12) || !IsFinite(a21) || !IsFinite(a22)) return int.MaxValue;
        var tolerance = Math.Exp(-timeConstants);
        var trace = new System.Numerics.Complex(a11 + a22, 0);
        var determinant = new System.Numerics.Complex((a11 * a22) - (a12 * a21), 0);
        var root = System.Numerics.Complex.Sqrt((trace * trace) - (4 * determinant));
        var first = (trace + root) / 2;
        var second = (trace - root) / 2;
        var larger = first.Magnitude >= second.Magnitude ? first : second;
        var smaller = first.Magnitude >= second.Magnitude ? second : first;
        var rho = larger.Magnitude;
        if (double.IsNaN(rho) || rho >= 1) return int.MaxValue;

        var start = (c1 * e1) + (c2 * e2);
        var moved = (c1 * ((a11 * e1) + (a12 * e2))) + (c2 * ((a21 * e1) + (a22 * e2)));
        var alpha = new System.Numerics.Complex(start, 0).Magnitude;
        var beta = (moved - (smaller * start)).Magnitude;
        var lesser = smaller.Magnitude;
        var gap = (larger - smaller).Magnitude;
        // Where m rho^(m-1) peaks; it falls from there on.
        var peak = rho > 0 ? 1 / -Math.Log(rho) : 0;

        double Linear(double m) => m * Math.Pow(rho, m - 1);
        double Bound(double n)
        {
            var linear = n >= Math.Ceiling(peak)
                ? Linear(n)
                : Math.Max(Linear(Math.Max(n, Math.Floor(peak))), Linear(Math.Max(n, Math.Ceiling(peak))));
            var split = gap > 0 ? 2 * Math.Pow(rho, n) / gap : double.PositiveInfinity;
            return (alpha * Math.Pow(lesser, n)) + (beta == 0 ? 0 : beta * Math.Min(linear, split));
        }

        double low = 0, high = 1;
        while (!(Bound(high) <= tolerance))
        {
            low = high;
            high *= 2;
            if (high >= int.MaxValue) return int.MaxValue;
        }

        while (high - low > 1)
        {
            var middle = Math.Floor((low + high) / 2);
            if (Bound(middle) <= tolerance) high = middle;
            else low = middle;
        }

        // From the bound on, every bar is within tolerance. Before it, the recurrence itself says which bars are
        // not, so the warm-up is the bar after the last of those rather than the bound's more cautious count -
        // when that is few enough bars to step through.
        if (high > MeasuredBars) return (int)high;
        double x = e1, y = e2;
        var last = 0;
        for (var n = 1; n < high; n++)
        {
            var next1 = (a11 * x) + (a12 * y);
            var next2 = (a21 * x) + (a22 * y);
            x = next1;
            y = next2;
            if (!(Math.Abs((c1 * x) + (c2 * y)) <= tolerance)) last = n;
        }

        return last + 1;
    }

    // The most bars Settling steps through to find the exact last unsettled bar; past it the bound is the answer.
    private const double MeasuredBars = 1 << 22;

    private static bool IsFinite(double value) => !double.IsNaN(value) && !double.IsInfinity(value);

    private static int Decaying(double timeConstants, double decay)
    {
        if (double.IsNaN(decay) || decay >= 1) return int.MaxValue;
        if (decay == 0) return 1; // NOSONAR: S1244 - Only an exactly zero decay forgets the seed in one bar.
        var bars = Math.Ceiling(timeConstants / -Math.Log(decay));
        return bars >= int.MaxValue ? int.MaxValue : Math.Max(1, (int)bars);
    }
}
