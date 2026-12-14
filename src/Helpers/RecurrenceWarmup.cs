namespace OoplesFinance.StockIndicators.Helpers;

/// <summary>
/// Warm-up of a recurrence that keeps (1 - gain) of its previous value each bar: the bars it takes to
/// decay by the given number of time constants.
/// </summary>
internal static class RecurrenceWarmup
{
    internal static int Bars(double timeConstants, double gain)
    {
        // A gain at or above one keeps nothing, so the value is settled at once; a gain at or below zero,
        // or one that is not a number, never forgets its seed.
        if (double.IsNaN(gain) || gain <= 0) return int.MaxValue;
        if (gain >= 1) return 1;
        var bars = Math.Ceiling(timeConstants / -Math.Log(1 - gain));
        return bars >= int.MaxValue ? int.MaxValue : Math.Max(1, (int)bars);
    }
}
