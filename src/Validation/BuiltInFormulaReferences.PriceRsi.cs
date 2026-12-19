using OoplesFinance.StockIndicators.Indicators;

namespace OoplesFinance.StockIndicators.Validation;

internal static partial class BuiltInFormulaReferences
{
    private static double[] RoundedPriceRsi(IReadOnlyList<Bar> bars, int length, int kind)
    {
        var zero = new ReferenceFraction(0);
        var changes = bars.Select((b, i) => i == 0 ? zero : RoundStrengthStage(ReferenceFraction.FromDouble(b.Close) - ReferenceFraction.FromDouble(bars[i - 1].Close))).ToArray();
        var up = kind == 6 ? WilderRsiAverage(changes.Select(v => v.Sign > 0 ? v : zero).ToArray(), length)
            : SmoothStrengthStage(changes.Select(v => v.Sign > 0 ? v : zero).ToArray(), length, kind);
        var down = kind == 6 ? WilderRsiAverage(changes.Select(v => v.Sign < 0 ? zero - v : zero).ToArray(), length)
            : SmoothStrengthStage(changes.Select(v => v.Sign < 0 ? zero - v : zero).ToArray(), length, kind);
        var result = new double[bars.Count];
        for (var i = 0; i < result.Length; i++)
#pragma warning disable S1244 // The flat-price carry rule applies only to exactly unchanged prices.
            result[i] = i > 0 && length > 1 && kind is 3 or 6 && bars[i].Close == bars[i - 1].Close ? result[i - 1]
#pragma warning restore S1244
                : (up[i] + down[i]).Sign == 0 ? 100 : (new ReferenceFraction(100) * up[i] / (up[i] + down[i])).ToDouble();
        return result;
    }
    /// <summary>
    /// Wilder's average gain or loss (New Concepts in Technical Trading Systems, 1978): the mean of the first
    /// length changes, then each new one weighted 1 / length against the last average. Index 0 has no change and
    /// stays out of it; until length changes exist the mean is of those there are.
    /// </summary>
    private static ReferenceFraction[] WilderRsiAverage(ReferenceFraction[] changes, int length)
    {
        var result = new ReferenceFraction[changes.Length];
        var sum = new ReferenceFraction(0);
        for (var i = 0; i < changes.Length; i++)
        {
            if (i == 0) { result[i] = sum; continue; }
            if (i <= length) { sum += changes[i]; result[i] = RoundStrengthStage(sum / new ReferenceFraction(i)); continue; }
            result[i] = RoundStrengthStage((result[i - 1] * new ReferenceFraction(length - 1L) + changes[i]) / new ReferenceFraction(length));
        }
        return result;
    }

    internal static IReadOnlyDictionary<string, double[]> PriceRsiOutputs(IReadOnlyList<Bar> bars, IBuiltInIndicator indicator)
    {
        var options = indicator.CreateOptions(); var kind = AverageKind(options, 6);
        var line = RoundedPriceRsi(bars, Integer(options, "Length", 14), kind);
        var signal = SmoothStrengthStage(line.Select(ReferenceFraction.FromDouble).ToArray(), Integer(options, "SignalLength", 3), kind).Select(v => v.ToDouble()).ToArray();
        var histogram = line.Select((v, i) => (ReferenceFraction.FromDouble(v) - ReferenceFraction.FromDouble(signal[i])).ToDouble()).ToArray();
        return Outputs(("Rsi", line), ("Signal", signal), ("Histogram", histogram));
    }
}
