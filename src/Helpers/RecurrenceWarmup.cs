namespace OoplesFinance.StockIndicators.Helpers;

/// <summary>
/// Warm-up of a linear recurrence: the bars its slowest mode takes to decay by the given number of time constants.
/// </summary>
/// <remarks>
/// A mode that does not shrink in magnitude (a decay of one or more, or not a number) never forgets its seed, so the
/// warm-up is unbounded. A decay of exactly zero keeps nothing, so one bar settles it.
/// </remarks>
internal static class RecurrenceWarmup
{
    /// <summary>A recurrence that keeps (1 - gain) of its previous value each bar. Gains above one alternate in sign.</summary>
    internal static int Bars(double timeConstants, double gain) => Decaying(timeConstants, Math.Abs(1 - gain));

    /// <summary>Two such recurrences in series; the slower one decides.</summary>
    internal static int Bars(double timeConstants, double gain1, double gain2) =>
        Decaying(timeConstants, Math.Max(Math.Abs(1 - gain1), Math.Abs(1 - gain2)));

    /// <summary>
    /// Ehlers' leading filter: its lead reads the previous price as well as the previous lead, so even when both poles
    /// forget at once (gains of one) the first value still holds the zero seed price; two bars is the least it needs.
    /// </summary>
    internal static int Leading(double timeConstants, double alpha1, double alpha2) =>
        Math.Max(2, Bars(timeConstants, alpha1, alpha2));

    /// <summary>
    /// Double exponential smoothing: v = alpha*price + (1 - alpha)*(v1 + gamma*(2 - gamma)*(v1 - v2)), a second-order
    /// recurrence whose decay is the spectral radius of its companion matrix, so gamma matters as much as alpha.
    /// </summary>
    internal static int DoubleSmoothing(double timeConstants, double alpha, double gamma)
    {
        var trend = gamma * (2 - gamma);
        return Decaying(timeConstants, SpectralRadius((1 - alpha) * (1 + trend), (1 - alpha) * trend));
    }

    // The larger root magnitude of x^2 - trace*x + determinant.
    private static double SpectralRadius(double trace, double determinant)
    {
        var discriminant = trace * trace - 4 * determinant;
        if (discriminant < 0) return Math.Sqrt(determinant);
        var root = Math.Sqrt(discriminant);
        return Math.Max(Math.Abs(trace + root), Math.Abs(trace - root)) / 2;
    }

    private static int Decaying(double timeConstants, double decay)
    {
        if (double.IsNaN(decay) || decay >= 1) return int.MaxValue;
        if (decay == 0) return 1; // NOSONAR: S1244 - Only an exactly zero decay forgets the seed in one bar.
        var bars = Math.Ceiling(timeConstants / -Math.Log(decay));
        return bars >= int.MaxValue ? int.MaxValue : Math.Max(1, (int)bars);
    }
}
