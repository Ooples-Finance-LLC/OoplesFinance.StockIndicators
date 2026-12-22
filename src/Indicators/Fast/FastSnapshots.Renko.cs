using System.Numerics;

namespace OoplesFinance.StockIndicators.Indicators.Fast;

internal static partial class FastSnapshots
{
    /// <summary>
    /// Renko bricks. Every brick edge is the rounded first close plus a whole number of brick sizes, so the
    /// position is kept as that whole number and never accumulates rounding. A price within rounding of a
    /// brick edge is counted exactly, since on prices quoted to a few decimals that is an everyday event.
    /// The bricks are built at once, so an unrepresentable one fails the call rather than its enumeration.
    /// The bricks are counted before any is built: a chart with more than
    /// <see cref="RenkoSnapshot.MaxBricks"/> bricks cannot be held in one list and fails with an
    /// <see cref="OverflowException"/> instead of exhausting memory.
    /// </summary>
    internal static List<RenkoBrick> Renko(IReadOnlyList<Bar> bars, double brickSize, bool highLow) =>
        Renko(bars, brickSize, highLow, RenkoSnapshot.MaxBricks);

    [System.Runtime.CompilerServices.MethodImpl(FastMath.Hot)]
    internal static List<RenkoBrick> Renko(IReadOnlyList<Bar> bars, double brickSize, bool highLow, long maxBricks)
    {
        // The bricks are held in one list, so the budget can never exceed the largest list the runtime allocates. Bounding it
        // here also keeps maxBricks - total below overflow for every total the loop can reach.
        if (maxBricks < 0 || maxBricks > RenkoSnapshot.MaxBricks) throw new ArgumentOutOfRangeException(nameof(maxBricks));
        if (bars.Count == 0) return new List<RenkoBrick>();
        var rows = Rows(bars);
        var grid = RenkoSnapshot.Grid(rows[0].Close, brickSize);

        // Counted first, built second: a chart that only overflows on a later bar is refused at that bar before
        // a single brick is allocated, rather than after growing the list by the billion bricks before it.
        var total = RenkoPass(rows, grid, brickSize, highLow, maxBricks, null);
        var bricks = new List<RenkoBrick>((int)total);
        RenkoPass(rows, grid, brickSize, highLow, maxBricks, bricks);
        return bricks;
    }

    /// <summary>
    /// Walks the bars once, adding each brick to <paramref name="bricks"/> when it is given, and returns how many
    /// bricks the whole chart has. Throws at the first bar that takes the chart past
    /// <paramref name="maxBricks"/>.
    /// </summary>
    [System.Runtime.CompilerServices.MethodImpl(FastMath.Hot)]
    private static long RenkoPass(ReadOnlySpan<Bar> rows, RenkoSnapshot.BrickGrid grid, double brickSize, bool highLow,
        long maxBricks, List<RenkoBrick>? bricks)
    {
        double scale = (double)grid.Scale, origin = (double)grid.Origin, step = brickSize * scale;
        long total = 0;
        long open = 0, close = 0;
        double high = 0, low = 0, volume = 0;
        var reset = true;
        for (var i = 1; i < rows.Length; i++)
        {
            ref readonly var bar = ref rows[i];
            high = reset ? bar.High : Math.Max(high, bar.High);
            low = reset ? bar.Low : Math.Min(low, bar.Low);
            volume = reset ? bar.Volume : volume + bar.Volume;
            long upper = Math.Max(open, close), lower = Math.Min(open, close);
            // The fast chart is one list, which cannot hold more than maxBricks bricks. A brick size far
            // below the price moves (an ATR that has decayed toward zero, say) asks for trillions, or for more than a
            // long counts; growing the list toward that only runs out of memory, so it is refused at the bar that asks,
            // before any of its bricks.
            long count;
            try
            {
                count = highLow
                    ? RangeBricks(bar.High, bar.Low, upper, lower, origin, step, scale, grid)
                    : CloseBricks(bar.Close, upper, lower, origin, step, scale, grid);
            }
            catch (OverflowException)
            {
                throw RenkoSnapshot.TooManyBricks(bar.Time, i);
            }
            reset = count != 0;
            if (count == 0) continue;
            var room = maxBricks - total;
            if (count > room || count < -room) throw RenkoSnapshot.TooManyBricks(bar.Time, i);
            var quantity = Math.Abs(count);
            total += quantity;
            var share = volume / quantity;
            if (double.IsNaN(share) || double.IsInfinity(share)) throw new OverflowException("Renko volume is not representable.");
            var direction = Math.Sign(count);
            var up = direction > 0;
            open = up ? Math.Max(open, close) : Math.Min(open, close);
            if (bricks is null)
            {
                // Counting only: where the bar's last brick closes is all the next bar needs. Its first and last
                // edges are priced too: prices move one way within a bar, so if both are representable every
                // brick between is, and a chart that would overflow fails here, before the list is allocated.
                RenkoPrice(origin, open, step, scale);
                close = open + (direction * quantity);
                RenkoPrice(origin, close, step, scale);
                open = close - direction;
                continue;
            }

            // Each brick opens where the one before closed, so that price is worked out once.
            var from = RenkoPrice(origin, open, step, scale);
            for (long j = 0; j < quantity; j++)
            {
                close = open + direction;
                var to = RenkoPrice(origin, close, step, scale);
                bricks.Add(new(bar.Time, from, high, low, to, share, up));
                open = close;
                from = to;
            }
            // The last brick's own open, as the next bar measures from both of its edges.
            open = close - direction;
        }
        return total;
    }

    [System.Runtime.CompilerServices.MethodImpl(FastMath.Hot)]
    private static double RenkoPrice(double origin, long bricks, double step, double scale)
    {
        var published = (origin + bricks * step) / scale;
        return !double.IsNaN(published) && !double.IsInfinity(published)
            ? published
            : throw new OverflowException("Renko price is not representable.");
    }

    // How far a brick count may be from a whole number before the double arithmetic is trusted with it.
    [System.Runtime.CompilerServices.MethodImpl(FastMath.Hot)]
    private static double RenkoSlack(double price, double origin, double step) =>
        1e-12 * (Math.Abs(price) + Math.Abs(origin)) / step + 1e-12;

    [System.Runtime.CompilerServices.MethodImpl(FastMath.Hot)]
    private static long CloseBricks(double close, long upper, long lower, double origin, double step, double scale,
        RenkoSnapshot.BrickGrid grid)
    {
        var price = close * scale;
        double above = (price - (origin + upper * step)) / step, below = (price - (origin + lower * step)) / step;
        var slack = RenkoSlack(price, origin, step);
        if (above > slack && TryWhole(above, slack, out var up)) return up;
        if (below < -slack && TryWhole(-below, slack, out var down)) return -down;
        if (above < -slack && below > slack) return 0;
        return RenkoSnapshot.CloseBricksExact(close, upper, lower, grid);
    }

    [System.Runtime.CompilerServices.MethodImpl(FastMath.Hot)]
    private static long RangeBricks(double high, double low, long upper, long lower, double origin, double step, double scale,
        RenkoSnapshot.BrickGrid grid)
    {
        double top = high * scale, bottom = low * scale;
        double up = (top - (origin + upper * step)) / step, down = ((origin + lower * step) - bottom) / step;
        var slack = RenkoSlack(Math.Max(Math.Abs(top), Math.Abs(bottom)), origin, step);
        if (Math.Abs(up - down) > 2 * slack)
        {
            var move = up > down ? up : -down;
            if (Math.Abs(move) < slack) return 0;
            if (TryWhole(Math.Abs(move), slack, out var bricks)) return move > 0 ? bricks : -bricks;
        }
        return RenkoSnapshot.RangeBricksExact(high, low, upper, lower, grid);
    }

    // The whole bricks in a positive count, when it is clear of every whole number by the slack.
    [System.Runtime.CompilerServices.MethodImpl(FastMath.Hot)]
    private static bool TryWhole(double count, double slack, out long whole)
    {
        whole = 0;
        if (!(count < 1e15) || !(slack < 0.25)) return false;
        var floor = Math.Floor(count);
        if (count - floor <= slack || floor + 1 - count <= slack) return false;
        whole = (long)floor;
        return true;
    }

    /// <summary>The brick size the average-true-range convention uses: the Wilder average at the last bar.</summary>
    [System.Runtime.CompilerServices.MethodImpl(FastMath.Hot)]
    internal static double? RenkoAtrSize(IReadOnlyList<Bar> bars, int period)
    {
        var rows = Rows(bars);
        if (rows.Length <= period) return null;
        // The bricks' lattice is read off this number's decimal digits, so it is no place for an average
        // that is right to rounding: forty and the number next to forty lay different lattices. Each step is
        // rounded once from its exact sum, as the exact calculation rounds it.
        var seed = new ExactMeanAccumulator();
        for (var i = 1; i <= period; i++) seed.Add(FastKernels.TrueRange(rows[i].High, rows[i].Low, rows[i - 1].Close));
        var average = seed.Mean(period);
        for (var i = period + 1; i < rows.Length; i++)
        {
            var range = FastKernels.TrueRange(rows[i].High, rows[i].Low, rows[i - 1].Close);
            var step = new ExactMeanAccumulator();
            step.Add(average, period - 1);
            step.Add(range);
            average = step.Mean(period);
        }
        return average;
    }
}
