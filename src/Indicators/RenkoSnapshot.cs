using BigInteger = OoplesFinance.StockIndicators.Helpers.ExactInteger;
using System.Globalization;
using System.Numerics;
using System.Runtime.CompilerServices;
using OoplesFinance.StockIndicators.Builder;
using OoplesFinance.StockIndicators.Indicators.Fast;
using OoplesFinance.StockIndicators.Helpers;

namespace OoplesFinance.StockIndicators.Indicators;

/// <summary>A completed Renko brick. Multiple bricks can share one source timestamp.</summary>
public sealed record RenkoBrick(
    DateTime Date,
    double Open,
    double High,
    double Low,
    double Close,
    double Volume,
    bool IsUp
);

/// <summary>Lazy fixed-size and retrospective ATR-sized Renko charts.</summary>
public static class RenkoSnapshot
{
    /// <summary>
    /// The most bricks a materialized chart can hold: the smallest array length limit of the supported
    /// runtimes (.NET Framework's 0x7FEFFFFF; later runtimes allow 0x7FFFFFC7). .NET Framework also refuses
    /// any object of 2 GiB or more unless the application sets gcAllowVeryLargeObjects, so there the list of
    /// brick references stops short of 2 GiB, header included. The fast route builds its bricks into one
    /// list, so a chart with more bricks fails that call with an <see cref="OverflowException"/>. The exact
    /// route stays lazy and has no such limit.
    /// </summary>
#if NETFRAMEWORK
    internal static readonly long MaxBricks = Math.Min(0x7FEFFFFF, (int.MaxValue - 64L) / IntPtr.Size);
#else
    internal const long MaxBricks = 0x7FEFFFFF;
#endif

    /// <summary>The key of <see cref="Exception.Data"/> holding the index of the bar whose bricks did not fit.</summary>
    internal const string BrickBarKey = "RenkoBar";

    // A materialized chart cannot hold the bricks a bar asks for. The exact chart is lazy and has no such limit.
    internal static OverflowException TooManyBricks(DateTime time, int bar)
    {
        var exception = new OverflowException("Renko brick count is not representable in a materialized chart at "
            + time.ToString("O", CultureInfo.InvariantCulture) + ".");
        exception.Data[BrickBarKey] = bar;
        return exception;
    }

    /// <summary>Creates bricks from close thresholds or the larger high/low excursion (upward wins ties).</summary>
    /// <remarks>Brick size is an exact binary64 value. Initial close is rounded to one fewer decimal place than its round-trip decimal spelling, with a minimum of zero places.
    /// Accumulated volume is shared equally by a candle's bricks; each shares the accumulated high/low range.
    /// Exact arithmetic prevents overflowing counts and intermediates. Lazy enumeration does not allocate an array proportional to brick count.</remarks>
    public static IEnumerable<RenkoBrick> Calculate(
        IReadOnlyList<Bar> bars,
        double brickSize = 1,
        bool highLow = false,
        IndicatorNumerics numerics = IndicatorNumerics.Exact
    )
    {
        Validate(bars);
        if (!FrameworkCompatibility.IsFinite(brickSize) || brickSize <= 0)
            throw new ArgumentOutOfRangeException(nameof(brickSize));
        return numerics == IndicatorNumerics.Fast
            ? FastSnapshots.Renko(bars, brickSize, highLow)
            : Exact(bars, brickSize, highLow, BigInteger.Zero, null);
    }

    /// <summary>The exact route's total brick count, found without creating any brick.</summary>
    internal static BigInteger ExactBrickCount(IReadOnlyList<Bar> bars, double brickSize, bool highLow)
    {
        Validate(bars);
        if (!FrameworkCompatibility.IsFinite(brickSize) || brickSize <= 0)
            throw new ArgumentOutOfRangeException(nameof(brickSize));
        var total = new StrongBox<BigInteger>(BigInteger.Zero);
        foreach (var _ in Exact(bars, brickSize, highLow, BigInteger.Zero, total)) { }
        return total.Value;
    }

    /// <summary>
    /// The exact route's bricks from index <paramref name="skip"/> on. Skipped bricks are stepped over in
    /// one move along the lattice, so the tail of an astronomically long chart is reachable lazily.
    /// </summary>
    internal static IEnumerable<RenkoBrick> ExactFrom(IReadOnlyList<Bar> bars, double brickSize, bool highLow, BigInteger skip)
    {
        Validate(bars);
        if (!FrameworkCompatibility.IsFinite(brickSize) || brickSize <= 0)
            throw new ArgumentOutOfRangeException(nameof(brickSize));
        if (skip < BigInteger.Zero) throw new ArgumentOutOfRangeException(nameof(skip));
        return Exact(bars, brickSize, highLow, skip, null);
    }

    // With a counter, no brick is produced: each bar's count is added to it and the lattice position moves on.
    private static IEnumerable<RenkoBrick> Exact(IReadOnlyList<Bar> bars, double brickSize, bool highLow, BigInteger skip,
        StrongBox<BigInteger>? counter)
    {
        if (bars.Count == 0)
            yield break;
        var text = brickSize.ToString("R", CultureInfo.InvariantCulture).Split('E', 'e');
        var dot = text[0].IndexOf('.');
        var digits = Math.Max(
            0,
            (dot < 0 ? 0 : text[0].Length - dot - 1)
                - (text.Length == 1 ? 0 : int.Parse(text[1], CultureInfo.InvariantCulture))
                - 1
        );
        var scale = BigInteger.Pow(10, digits);
        var grid = BigInteger.One << 1074;
        BigInteger U(double v) => ExactVarianceWindow.Units(v);
        var n = U(bars[0].Close) * scale;
        var rounded = BigInteger.DivRem(BigInteger.Abs(n), grid, out var remainder);
        if (2 * remainder > grid || 2 * remainder == grid && !rounded.IsEven)
            rounded++;
        // Remove only a proven common binary factor. The initial rounded
        // coordinate is integral; every later price can lower this shift
        // before it is consumed, preserving deferred input reads.
        int priceShift = PriceShift(brickSize);
        var close = rounded * n.Sign * (grid >> priceShift);
        // Cancel only after decimal seed rounding. Every later price and
        // step contains scale, so this factor divides all coordinates.
        var commonScale = BigInteger.GreatestCommonDivisor(close, scale);
        if (commonScale > BigInteger.One)
        {
            close /= commonScale;
            scale /= commonScale;
        }
        var open = close;
        var step = PriceUnits(brickSize, priceShift) * scale;
        double high = 0,
            low = 0;
        var volume = new ExactMeanAccumulator();
        var reset = true;
        double Price(BigInteger value)
        {
            var published = ExactMeanAccumulator.ScaledRatio(value, scale, priceShift - 1074);
            if (!FrameworkCompatibility.IsFinite(published))
                throw new OverflowException("Renko price is not representable.");
            return published;
        }
        for (var i = 1; i < bars.Count; i++)
        {
            var bar = bars[i];
            int shift = highLow
                ? Math.Min(PriceShift(bar.High), PriceShift(bar.Low))
                : PriceShift(bar.Close);
            if (shift < priceShift)
            {
                int expansion = priceShift - shift;
                open <<= expansion;
                close <<= expansion;
                step <<= expansion;
                priceShift = shift;
            }
            high = reset ? bar.High : Math.Max(high, bar.High);
            low = reset ? bar.Low : Math.Min(low, bar.Low);
            var barVolume = bar.Volume;
            // Preserve the original deferred exception before compact addition.
            if (!FrameworkCompatibility.IsFinite(barVolume)) _ = U(barVolume);
            if (reset) volume = default;
            volume.Add(barVolume);
            var upper = BigInteger.Max(open, close);
            var lower = BigInteger.Min(open, close);
            BigInteger count;
            if (highLow)
            {
                var up = PriceUnits(bar.High, priceShift) * scale - upper;
                var down = lower - PriceUnits(bar.Low, priceShift) * scale;
                count = (up >= down ? up : -down) / step;
            }
            else
            {
                var price = PriceUnits(bar.Close, priceShift) * scale;
                count =
                    price > upper ? (price - upper) / step
                    : price < lower ? (price - lower) / step
                    : 0;
            }
            var quantity = BigInteger.Abs(count);
            reset = quantity > 0;
            if (quantity.IsZero)
                continue;
            // After k bricks of one bar, the last opens k - 1 steps and closes k steps past the edge the
            // first one opens from; each later brick opens where the one before closed.
            var counted = counter is not null ? quantity : BigInteger.Min(skip, quantity);
            if (!counted.IsZero)
            {
                var first = count.Sign > 0 ? BigInteger.Max(open, close) : BigInteger.Min(open, close);
                open = first + (counted - 1) * count.Sign * step;
                close = first + counted * count.Sign * step;
            }
            if (counter is not null)
            {
                counter.Value += quantity;
                continue;
            }
            // A bar's volume share is checked even when all its bricks are skipped, as the materialized
            // chart that the skip stands for would have failed on it.
            var divisor = new ExactMeanAccumulator();
            divisor.Add(1, quantity);
            var share = volume.Ratio(divisor);
            if (!FrameworkCompatibility.IsFinite(share))
                throw new OverflowException("Renko volume is not representable.");
            if (counter is null && !counted.IsZero)
            {
                // The skipped bricks' first open and last close bound every edge between, so the chart the
                // skip stands for would have failed exactly when one of them is not representable.
                Price(close - counted * count.Sign * step);
                Price(close);
            }
            skip -= counted;
            if (counted == quantity)
                continue;
            for (var j = counted; j < quantity; j++)
            {
                open =
                    count.Sign > 0 ? BigInteger.Max(open, close) : BigInteger.Min(open, close);
                close = open + count.Sign * step;
                yield return new(
                    bar.Time,
                    Price(open),
                    high,
                    low,
                    Price(close),
                    share,
                    count.Sign > 0
                );
            }
        }
    }

    private static BigInteger PriceUnits(double value, int priceShift)
    {
        // Enumeration can observe mutations after Validate. Keep the original
        // deferred exception, including its parameter name and message.
        if (!FrameworkCompatibility.IsFinite(value)) return ExactVarianceWindow.Units(value);
        if (value == 0) return BigInteger.Zero;
        var factor = new ExactMeanAccumulator.ProductFactor(value);
        // PriceShift never exceeds a finite nonzero factor's exact scale.
        return new BigInteger(factor.Mantissa) << (factor.Scale - priceShift);
    }

    // Include the significand's exact trailing zeros, keeping ordinary dyadic
    // prices in BigInteger's small representation. The integral decimal seed
    // permits at most 1074 bits of cancellation. Later finer prices still
    // expand every retained coordinate before they are consumed.
    private static int PriceShift(double value)
    {
        if (value == 0) return 1074;
        int exponent = (int)((BitConverter.DoubleToInt64Bits(value) >> 52) & 0x7ff);
        // Keep non-finite mutations deferred to the original Units call;
        // ProductFactor would otherwise throw a different exception early.
        if (exponent == 2047) return 1074;
        return Math.Min(1074, new ExactMeanAccumulator.ProductFactor(value).Scale);
    }

    /// <summary>Uses the last seeded Wilder ATR as the fixed brick size for the entire chart. Later input repaints earlier bricks.</summary>
    public static IEnumerable<RenkoBrick> CalculateAtr(
        IReadOnlyList<Bar> bars,
        int period = 14,
        bool highLow = false,
        IndicatorNumerics numerics = IndicatorNumerics.Exact
    )
    {
        Validate(bars);
        if (period < 1)
            throw new ArgumentOutOfRangeException(nameof(period));
        if (numerics == IndicatorNumerics.Fast)
        {
            // An absent or zero average makes no bricks, as below.
            if (FastSnapshots.RenkoAtrSize(bars, period) is not double fastSize || fastSize == 0) // NOSONAR exact zero
                return [];
            if (!FrameworkCompatibility.IsFinite(fastSize))
                throw new ArgumentOutOfRangeException(nameof(bars));
            return FastSnapshots.Renko(bars, fastSize, highLow);
        }
        return ExactAtrBrickSize(bars, period) is double size ? Calculate(bars, size, highLow) : [];
    }

    /// <summary>The exact route's ATR brick size, or null when the chart has no bricks (no average, or zero).</summary>
    internal static double? ExactAtrBrickSize(IReadOnlyList<Bar> bars, int period)
    {
        var window = new SeededAtrWindow(period);
        foreach (var bar in BarRun.Of(bars))
            window.Add(bar);
        if (!window.HasAverage)
            return null;
        var size = window.Average.Publish();
        return size == 0 ? null : size;
    }

    /// <summary>
    /// The lattice every brick edge lies on: the first close rounded to the brick's decimals, in whole
    /// scaled units and in exact units, and the brick size in exact units.
    /// </summary>
    internal readonly record struct BrickGrid(BigInteger Scale, BigInteger Origin, BigInteger Base, BigInteger Step);

    // The same scale, rounded first close and step the exact calculation above derives.
    internal static BrickGrid Grid(double firstClose, double brickSize)
    {
        var text = brickSize.ToString("R", CultureInfo.InvariantCulture).Split('E', 'e');
        var dot = text[0].IndexOf('.');
        var digits = Math.Max(
            0,
            (dot < 0 ? 0 : text[0].Length - dot - 1)
                - (text.Length == 1 ? 0 : int.Parse(text[1], CultureInfo.InvariantCulture))
                - 1
        );
        var scale = BigInteger.Pow(10, digits);
        var grid = BigInteger.One << 1074;
        var n = ExactVarianceWindow.Units(firstClose) * scale;
        var rounded = BigInteger.DivRem(BigInteger.Abs(n), grid, out var remainder);
        if (2 * remainder > grid || 2 * remainder == grid && !rounded.IsEven)
            rounded++;
        var origin = rounded * n.Sign;
        return new(scale, origin, origin * grid, ExactVarianceWindow.Units(brickSize) * scale);
    }

    // Whole bricks from the close to the nearer edge of the last brick, without rounding.
    internal static long CloseBricksExact(double close, long upper, long lower, BrickGrid grid)
    {
        var price = ExactVarianceWindow.Units(close) * grid.Scale;
        BigInteger top = grid.Base + upper * grid.Step, bottom = grid.Base + lower * grid.Step;
        return checked((long)(price > top ? (price - top) / grid.Step : price < bottom ? (price - bottom) / grid.Step : 0));
    }

    // Whole bricks from the larger of the high's rise and the low's fall, without rounding.
    internal static long RangeBricksExact(double high, double low, long upper, long lower, BrickGrid grid)
    {
        var up = ExactVarianceWindow.Units(high) * grid.Scale - (grid.Base + upper * grid.Step);
        var down = grid.Base + lower * grid.Step - ExactVarianceWindow.Units(low) * grid.Scale;
        return checked((long)((up >= down ? up : -down) / grid.Step));
    }

    private static void Validate(IReadOnlyList<Bar> bars)
    {
        if (bars is null) throw new ArgumentNullException(nameof(bars));
        foreach (var b in BarRun.Of(bars))
            if (
                !FrameworkCompatibility.IsFinite(b.High)
                || !FrameworkCompatibility.IsFinite(b.Low)
                || !FrameworkCompatibility.IsFinite(b.Close)
                || !FrameworkCompatibility.IsFinite(b.Volume)
            )
                throw new ArgumentOutOfRangeException(nameof(bars));
    }
}
