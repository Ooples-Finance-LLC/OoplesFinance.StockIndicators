using System.Numerics;
using OoplesFinance.StockIndicators.Indicators;
using OoplesFinance.StockIndicators.Builder.Specs;

namespace OoplesFinance.StockIndicators.Validation;

internal static partial class BuiltInFormulaReferences
{
    private static FormulaDefinition? MobilityFormula(IBuiltInIndicator indicator)
    {
        if (indicator.CreateOptions() is not MobilityOscillatorSpecOptions options) return null;
        if (AverageKind(options, 2) == 0) return null;
        return new("Mo", new[] { "Mo", "Signal" }, bars => MobilityValues(bars, options.Length, options.MaType, options.Length1, options.SignalLength));
    }

    internal static Dictionary<string, double[]> MobilityValues(IReadOnlyList<Bar> bars, int length, MovingAvgType kind, int bins = 10, int signalLength = 7)
    {
        length = Math.Max(1, length);
        ReferenceFraction R(double value) => ReferenceFraction.FromDouble(value);
        var zero = R(0); var one = R(1); var raw = new ReferenceFraction[bars.Count];
        for (var i = 0; i < bars.Count; i++)
        {
            raw[i] = zero;
            if (i < length) continue;
            var sample = bars.Skip(i - length + 1).Take(length).ToArray();
            var lower = R(sample.Min(b => b.Low)); var upper = R(sample.Max(b => b.High));
            if (lower.CompareTo(upper) == 0) continue;
            var width = (upper - lower) / R(bins);
            var price = R(bars[i - length].Close);
            // The bin holding a value, under the half-open rule with the last bin closed on the right.
            int BinOf(ReferenceFraction value)
            {
                var (numerator, denominator) = ((value - lower) / width).Components;
                var index = numerator.Sign <= 0 ? BigInteger.Zero : BigInteger.Divide(numerator, denominator);
                return index >= bins ? bins - 1 : (int)index;
            }
            ReferenceFraction MassOf(int bin)
            {
                var left = lower + width * R(bin); var right = left + width; var mass = zero;
                foreach (var bar in sample)
                {
                    var low = R(bar.Low); var high = R(bar.High);
                    if (low.CompareTo(high) == 0)
                    {
                        if (low.CompareTo(left) >= 0 && (low.CompareTo(right) < 0 || bin == bins - 1)) mass += one;
                    }
                    else
                    {
                        // Independently integrate each uniform candle distribution.
                        ReferenceFraction Cdf(ReferenceFraction edge) => edge.CompareTo(low) <= 0 ? zero
                            : edge.CompareTo(high) >= 0 ? one : (edge - low) / (high - low);
                        mass += Cdf(right) - Cdf(left);
                    }
                }
                return mass;
            }
            // A bin with no candle endpoint in it is either covered whole or missed by each candle, so a run of such bins
            // has one mass. The first maximum is therefore at the first bin, a bin with an endpoint, the bin either side of
            // one, or the last bin; declared bins are never all visited.
            var candidates = new SortedSet<int> { 0, bins - 1 };
            foreach (var bar in sample)
                foreach (var edge in new[] { R(bar.Low), R(bar.High) })
                {
                    var at = BinOf(edge);
                    candidates.Add(at);
                    if (at > 0) candidates.Add(at - 1);
                    if (at < bins - 1) candidates.Add(at + 1);
                }
            var mode = -1; var modeMass = zero;
            foreach (var bin in candidates)
            {
                var mass = MassOf(bin);
                if (mode < 0 || mass.CompareTo(modeMass) > 0) { mode = bin; modeMass = mass; }
            }
            var inRange = price.CompareTo(lower) >= 0 && price.CompareTo(upper) <= 0;
            var priceMass = inRange ? MassOf(BinOf(price)) : zero;
            if (modeMass.Sign == 0) continue;
            var center = lower + (R(mode) + one / R(2)) * width;
            raw[i] = R(price.CompareTo(center) < 0 ? 100 : -100) * (one - priceMass / modeMass); // NOSONAR: S4143 - Replace the initialized zero only for a nondegenerate, fully observed window.
        }
        var line = RationalAverage(raw, signalLength, kind); var signal = RationalAverage(line, signalLength, kind);
        return new() { ["Mo"] = line.Select(v => v.ToDouble()).ToArray(), ["Signal"] = signal.Select(v => v.ToDouble()).ToArray() };
    }
}
