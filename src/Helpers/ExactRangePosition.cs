namespace OoplesFinance.StockIndicators.Helpers;

internal static class ExactRangePosition
{
    // The position of a value in its range, or the midpoint of a flat one. A range or offset beyond binary64 is
    // halved before it is subtracted; every other input keeps the plain quotient bit for bit.
    internal static double OrMidpoint(double value, double lower, double upper)
    {
        var range = upper - lower;
#pragma warning disable S1244 // Only an exactly zero range is flat; nonzero subnormal ranges remain meaningful.
        if (range == 0) return 0.5;
#pragma warning restore S1244
        var offset = value - lower;
        if (double.IsInfinity(range) || double.IsInfinity(offset))
        {
            offset = (value / 2) - (lower / 2);
            range = (upper / 2) - (lower / 2);
        }
        return offset / range;
    }

    // Preserve the unconstrained ratio, including selected prices outside the range.
    internal static double Fraction(double value, double lower, double upper)
    {
#pragma warning disable S1244 // Only an exactly zero range uses the degenerate result; nonzero subnormal ranges remain meaningful.
        if (upper == lower) return 0;
#pragma warning restore S1244
        var numerator = new ExactMeanAccumulator();
        numerator.Add(value);
        numerator.Add(lower, -1);
        var denominator = new ExactMeanAccumulator();
        denominator.Add(upper);
        denominator.Add(lower, -1);
        return numerator.Ratio(denominator);
    }
}
