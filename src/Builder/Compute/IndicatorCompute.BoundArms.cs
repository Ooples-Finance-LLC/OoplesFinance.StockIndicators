using OoplesFinance.StockIndicators.Enums;
using OoplesFinance.StockIndicators.Helpers;
using OoplesFinance.StockIndicators.Streaming;
using OoplesFinance.StockIndicators.Core;

namespace OoplesFinance.StockIndicators.Builder.Compute;

/// <summary>
/// Fast arms for typed specs that used to have none, so every one was computed by reflecting into its batch
/// indicator. Each runs the arithmetic its batch indicator runs, in the same order, straight into a pooled
/// buffer, and publishes only the key it was asked for; BuilderArmTests holds every key to the batch call.
/// </summary>
internal static partial class IndicatorCompute
{
    /// <summary>The upper, middle and lower lines a band indicator publishes, by key.</summary>
    private enum BandLine
    {
        Upper,
        Middle,
        Lower,
    }

    /// <summary>The band line a published key names, or null for a key the indicator does not publish.</summary>
    private static BandLine? BandLineFor(string? key, BandLine primary) => key switch
    {
        null => primary,
        "UpperBand" => BandLine.Upper,
        "MiddleBand" => BandLine.Middle,
        "LowerBand" => BandLine.Lower,
        _ => null,
    };

    private static ComputeBuffer Publish(ComputeContext context, IReadOnlyList<double> values)
    {
        var buffer = context.Rent(values.Count);
        var span = buffer.WritableSpan;
        for (var i = 0; i < values.Count; i++)
        {
            span[i] = values[i];
        }

        return buffer;
    }

    internal static ComputeBuffer? ComputeHerrickPayoffIndexFast(StockData data, ComputeContext context, double pointValue, string? key)
    {
        if (key is not (null or "Hpi"))
        {
            return null;
        }

        var window = new HerrickPayoffWindow(pointValue);
        var (prices, _, _, opens, closes, volumes) = CalculationsHelper.GetInputValuesList(InputName.MedianPrice, data);
        var buffer = context.Rent(prices.Count);
        var span = buffer.WritableSpan;
        for (var i = 0; i < prices.Count; i++)
        {
            span[i] = window.Next(prices[i], opens[i], closes[i], volumes[i], true).Value;
        }

        return buffer;
    }

    internal static ComputeBuffer? ComputeInterquartileRangeBandsFast(StockData data, ComputeContext context, int length, double mult, string? key)
    {
        if (BandLineFor(key, BandLine.Middle) is not { } line)
        {
            return null;
        }

        // The quartiles CalculateTrimean publishes: nearest-rank, over the trailing window.
        var (input, _, _, _, _) = CalculationsHelper.GetInputValuesList(data);
        var buffer = context.Rent(input.Count);
        var span = buffer.WritableSpan;
        using var order = new RollingOrderStatistic(Math.Max(length, 1));
        for (var i = 0; i < input.Count; i++)
        {
            order.Add(input[i]);
            var q1 = order.PercentileNearestRank(25);
            var q3 = order.PercentileNearestRank(75);
            span[i] = line switch
            {
                BandLine.Upper => RangeBandArithmetic.Band(q3, q3, q1, mult),
                BandLine.Lower => RangeBandArithmetic.Band(q1, q3, q1, -mult),
                _ => RangeBandArithmetic.Midpoint(q1, q3),
            };
        }

        return buffer;
    }

    internal static ComputeBuffer? ComputeKaufmanAdaptiveBandsFast(StockData data, ComputeContext context, int length, double stdDevFactor, string? key)
    {
        if (BandLineFor(key, BandLine.Middle) is not { } line)
        {
            return null;
        }

        var prices = data.ChainedValues.Count > 0 ? data.ChainedValues : data.InputValues;
        foreach (var price in prices)
        {
            StreamingInputValidation.Finite(price, nameof(data));
        }

        var window = new KaufmanAdaptiveBandWindow(length, stdDevFactor);
        var buffer = context.Rent(prices.Count);
        var span = buffer.WritableSpan;
        for (var i = 0; i < prices.Count; i++)
        {
            var point = window.Next(prices[i], true);
            span[i] = line switch
            {
                BandLine.Upper => point.Upper,
                BandLine.Lower => point.Lower,
                _ => point.Middle,
            };
        }

        return buffer;
    }

    internal static ComputeBuffer? ComputeKaufmanBinaryWaveFast(StockData data, ComputeContext context, int length, double fastSc, double slowSc, double filterPct, string? key)
    {
        if (key is not (null or "Kbw"))
        {
            return null;
        }

        var window = new CertifiedKaufmanBinaryWindow(length, fastSc, slowSc, filterPct);
        var (input, _, _, _, _) = CalculationsHelper.GetInputValuesList(data);
        var buffer = context.Rent(input.Count);
        var span = buffer.WritableSpan;
        for (var i = 0; i < input.Count; i++)
        {
            span[i] = window.Next(input[i], true);
        }

        return buffer;
    }

    /// <summary>
    /// The stepped line LinearChannels and LinearTrailingStop share, with the channel either side of it.
    /// </summary>
    private static void SteppedChannel(List<double> input, int length, double mult, Span<double> line, Span<double> upper, Span<double> lower)
    {
        // The options never pass less than 1; the step stays finite if a caller inside the library does.
        var s = (double)1 / Math.Max(1, length);
        for (var i = 0; i < input.Count; i++)
        {
            var currentValue = input[i];
            var prevA = i >= 1 ? line[i - 1] : currentValue;
            var prevA2 = i >= 2 ? line[i - 2] : currentValue;
            var x = currentValue + ((prevA - prevA2) * mult);
            var a = x > prevA + s ? prevA + s : x < prevA - s ? prevA - s : prevA;
            line[i] = a;
            var up = a + (Math.Abs(a - prevA) * mult);
            var dn = a - (Math.Abs(a - prevA) * mult);
            var prevUpper = i >= 1 ? upper[i - 1] : 0;
            upper[i] = up == a ? prevUpper : up; // NOSONAR: S1244 - The reference holds the band exactly when its offset is zero.
            var prevLower = i >= 1 ? lower[i - 1] : 0;
            lower[i] = dn == a ? prevLower : dn; // NOSONAR: S1244 - The reference holds the band exactly when its offset is zero.
        }
    }

    internal static ComputeBuffer? ComputeLinearChannelsFast(StockData data, ComputeContext context, int length, double mult, string? key)
    {
        if (key is not (null or "UpperBand" or "LowerBand"))
        {
            return null;
        }

        var (input, _, _, _, _) = CalculationsHelper.GetInputValuesList(data);
        using var line = context.Rent(input.Count);
        using var upper = context.Rent(input.Count);
        using var lower = context.Rent(input.Count);
        SteppedChannel(input, length, mult, line.WritableSpan, upper.WritableSpan, lower.WritableSpan);
        // The band asked for is copied out, so every rented buffer goes back to the pool on every path.
        var band = key == "LowerBand" ? lower : upper;
        var result = context.Rent(input.Count);
        band.Span.CopyTo(result.WritableSpan);
        return result;
    }

    internal static ComputeBuffer? ComputeLinearTrailingStopFast(StockData data, ComputeContext context, int length, double mult, string? key)
    {
        if (key is not (null or "Ts"))
        {
            return null;
        }

        var (input, _, _, _, _) = CalculationsHelper.GetInputValuesList(data);
        using var line = context.Rent(input.Count);
        using var upper = context.Rent(input.Count);
        using var lower = context.Rent(input.Count);
        SteppedChannel(input, length, mult, line.WritableSpan, upper.WritableSpan, lower.WritableSpan);
        var buffer = context.Rent(input.Count);
        var span = buffer.WritableSpan;
        double os = 0;
        for (var i = 0; i < input.Count; i++)
        {
            var currentValue = input[i];
            var up = upper.Span[i];
            var dn = lower.Span[i];
            os = currentValue > up ? 1 : currentValue < dn ? 0 : os;
            span[i] = (os * dn) + ((1 - os) * up);
        }

        return buffer;
    }

    /// <summary>
    /// A moving average of <paramref name="input"/> over the same bars, computed on a scratch copy. An average with
    /// no span path runs its indicator on the StockData it is given and puts the caller's state back afterwards;
    /// on a copy the caller's object is never written, so arms sharing one StockData across threads cannot see
    /// each other's average mid-flight.
    /// </summary>
    private static List<double> IsolatedAverage(StockData data, MovingAvgType maType, int length, List<double> input)
        => CalculationsHelper.GetMovingAverageList(data.CloneBarsForScratch(), maType, length, input);

    /// <summary>The middle band the error-band family centres on: the exact SMA, or the caller's average.</summary>
    private static List<double> BandMiddle(StockData data, MovingAvgType maType, int length, List<double> input)
        => maType == MovingAvgType.SimpleMovingAverage
            ? BollingerArithmetic.Mean(input, length)
            : IsolatedAverage(data, maType, length, input);

    internal static ComputeBuffer? ComputeMeanAbsoluteDeviationBandsFast(StockData data, ComputeContext context, int length, double stdDevFactor, MovingAvgType maType, string? key)
    {
        if (BandLineFor(key, BandLine.Middle) is not { } line)
        {
            return null;
        }

        var (input, _, _, _, _) = CalculationsHelper.GetInputValuesList(data);
        var middle = BandMiddle(data, maType, length, input);
        if (line == BandLine.Middle)
        {
            return Publish(context, middle);
        }

        var factor = line == BandLine.Upper ? stdDevFactor : -stdDevFactor;
        using var deviation = new ExactMeanAbsoluteDeviationWindow(length);
        var buffer = context.Rent(input.Count);
        var span = buffer.WritableSpan;
        for (var i = 0; i < input.Count; i++)
        {
            span[i] = BollingerArithmetic.Band(middle[i], deviation.Next(input[i], true), factor);
        }

        return buffer;
    }

    internal static ComputeBuffer? ComputeMeanAbsoluteErrorBandsFast(StockData data, ComputeContext context, int length, double stdDevFactor, MovingAvgType maType, string? key)
    {
        if (BandLineFor(key, BandLine.Middle) is not { } line)
        {
            return null;
        }

        var errors = new ExactCumulativeErrorBands(stdDevFactor);
        var (input, _, _, _, _) = CalculationsHelper.GetInputValuesList(data);
        var middle = BandMiddle(data, maType, length, input);
        if (line == BandLine.Middle)
        {
            return Publish(context, middle);
        }

        var buffer = context.Rent(input.Count);
        var span = buffer.WritableSpan;
        for (var i = 0; i < input.Count; i++)
        {
            var bands = errors.Next(input[i], middle[i], true);
            span[i] = line == BandLine.Upper ? bands.Upper : bands.Lower;
        }

        return buffer;
    }

    internal static ComputeBuffer? ComputeMovingAverageAdaptiveFilterFast(StockData data, ComputeContext context, int length, double filter, double fastAlpha, double slowAlpha, string? key)
    {
        if (key is not (null or "Maaf"))
        {
            return null;
        }

        var (input, _, _, _, _) = CalculationsHelper.GetInputValuesList(data);
        var window = new MovingAverageAdaptiveFilterWindow(length, filter, fastAlpha, slowAlpha);
        var buffer = context.Rent(input.Count);
        var span = buffer.WritableSpan;
        for (var i = 0; i < input.Count; i++)
        {
            span[i] = window.Next(input[i], true).Value;
        }

        return buffer;
    }

    internal static ComputeBuffer? ComputeMovingAverageDisplacedEnvelopeFast(StockData data, ComputeContext context, int length1, int length2, double pct, MovingAvgType maType, string? key)
    {
        if (BandLineFor(key, BandLine.Middle) is not { } line)
        {
            return null;
        }

        length1 = Math.Max(1, length1);
        length2 = Math.Max(1, length2);
        var (input, _, _, _, _) = CalculationsHelper.GetInputValuesList(data);
        var average = IsolatedAverage(data, maType, length1, input);
        var buffer = context.Rent(input.Count);
        var span = buffer.WritableSpan;
        for (var i = 0; i < input.Count; i++)
        {
            var displaced = i >= length2 ? average[i - length2] : 0;
            span[i] = line switch
            {
                BandLine.Upper => RoundedPercentageBand.Percent(displaced, pct, 1),
                BandLine.Lower => RoundedPercentageBand.Percent(displaced, pct, -1),
                _ => displaced,
            };
        }

        return buffer;
    }

    internal static ComputeBuffer? ComputeNaturalMarketSlopeFast(StockData data, ComputeContext context, int length, string? key)
    {
        if (key is not (null or "Nms"))
        {
            return null;
        }

        // The options clamp to 1, as the batch does; an arm reached another way must not divide by or log 0.
        length = Math.Max(1, length);

        var (input, _, _, _, _) = CalculationsHelper.GetInputValuesList(data);
        using var logs = context.Rent(input.Count);
        var logSpan = logs.WritableSpan;
        for (var i = 0; i < input.Count; i++)
        {
            logSpan[i] = input[i] > 0 ? Math.Log(input[i]) * 1000 : 0;
        }

        // The fit CalculateLinearRegression publishes as its own series, over the scaled logs.
        using var fit = context.Rent(input.Count);
        MovingAverageCore.LinearRegression(logs.Span, fit.WritableSpan, length);
        var buffer = context.Rent(input.Count);
        var span = buffer.WritableSpan;
        var scale = Math.Log(length);
        for (var i = 0; i < input.Count; i++)
        {
            var previous = i >= 1 ? fit.Span[i - 1] : 0;
            span[i] = (fit.Span[i] - previous) * scale;
        }

        return buffer;
    }

    internal static ComputeBuffer? ComputeNickRypockTrailingReverseFast(StockData data, ComputeContext context, int length, string? key)
    {
        if (key is not (null or "Nrtr"))
        {
            return null;
        }

        length = Math.Max(1, length);
        var (input, _, _, _, _) = CalculationsHelper.GetInputValuesList(data);
        var buffer = context.Rent(input.Count);
        var span = buffer.WritableSpan;
        var pct = (double)length;
        double trend = 0, hp = 0, lp = 0;
        for (var i = 0; i < input.Count; i++)
        {
            var currentValue = input[i];
            var prevHp = hp;
            var prevLp = lp;
            double nrtr;
            hp = 0;
            lp = 0;
            if (trend >= 0)
            {
                hp = currentValue > prevHp ? currentValue : prevHp;
                nrtr = RoundedPercentageBand.Percent(hp, pct, -1);
                if (currentValue <= nrtr)
                {
                    trend = -1;
                    lp = currentValue;
                    nrtr = RoundedPercentageBand.Percent(lp, pct, 1);
                }
            }
            else
            {
                lp = currentValue < prevLp ? currentValue : prevLp;
                nrtr = RoundedPercentageBand.Percent(lp, pct, 1);
                if (currentValue > nrtr)
                {
                    trend = 1;
                    hp = currentValue;
                    nrtr = RoundedPercentageBand.Percent(hp, pct, -1);
                }
            }

            span[i] = nrtr;
        }

        return buffer;
    }

    internal static ComputeBuffer? ComputePercentageTrailingStopsFast(StockData data, ComputeContext context, int length, double pct, string? key)
    {
        if (key is not (null or "LongStop" or "ShortStop"))
        {
            return null;
        }

        var (input, high, low, _, _) = CalculationsHelper.GetInputValuesList(data);
        var (highest, lowest) = CalculationsHelper.GetMaxAndMinValuesList(high, low, length);
        var buffer = context.Rent(input.Count);
        var span = buffer.WritableSpan;
        var shortSide = key == "ShortStop";
        for (var i = 0; i < input.Count; i++)
        {
            var currentClose = input[i];
            var previous = i >= 1 ? span[i - 1] : currentClose;
            if (shortSide)
            {
                var prevLowest = i >= 1 ? lowest[i - 1] : currentClose;
                span[i] = low[i] < prevLowest ? RoundedPercentageBand.Percent(low[i], pct, 1) : previous;
            }
            else
            {
                var prevHighest = i >= 1 ? highest[i - 1] : currentClose;
                span[i] = high[i] > prevHighest ? RoundedPercentageBand.Percent(high[i], pct, -1) : previous;
            }
        }

        return buffer;
    }

    internal static ComputeBuffer? ComputePeriodicChannelFast(StockData data, ComputeContext context, int length1, int length2, string? key)
    {
        var slot = Array.IndexOf(PeriodicChannelWindow.Keys, key ?? PeriodicChannelWindow.Keys[0]);
        if (slot < 0)
        {
            return null;
        }

        var (input, _, _, _, _) = CalculationsHelper.GetInputValuesList(data);
        using var window = new PeriodicChannelWindow(length1, length2);
        var buffer = context.Rent(input.Count);
        var span = buffer.WritableSpan;
        for (var i = 0; i < input.Count; i++)
        {
            span[i] = window.Next(input[i], true).Values[slot];
        }

        return buffer;
    }

    internal static ComputeBuffer? ComputePrimeNumberBandsFast(StockData data, ComputeContext context, int length, string? key)
    {
        if (key is not (null or "UpperBand" or "LowerBand"))
        {
            return null;
        }

        var (input, high, low, _, _) = CalculationsHelper.GetInputValuesList(data);
        PrimeOffsetWindow.Validate(data);
        var window = new PrimeBandWindow(length);
        var buffer = context.Rent(input.Count);
        var span = buffer.WritableSpan;
        var lowerSide = key == "LowerBand";
        for (var i = 0; i < input.Count; i++)
        {
            var pair = window.Next(high[i], low[i], true);
            span[i] = lowerSide ? pair.Lower : pair.Upper;
        }

        return buffer;
    }

    internal static ComputeBuffer? ComputeQmaSmaDifferenceFast(StockData data, ComputeContext context, int length, string? key)
    {
        if (key is not (null or "QmaSmaDiff"))
        {
            return null;
        }

        var (input, _, _, _, _) = CalculationsHelper.GetInputValuesList(data);
        using var quadratic = new RollingRootMeanSquare(length);
        using var mean = new RoundedSimpleMovingAverageSmoother(length);
        var buffer = context.Rent(input.Count);
        var span = buffer.WritableSpan;
        for (var i = 0; i < input.Count; i++)
        {
            span[i] = quadratic.Next(input[i], true) - mean.Next(input[i], true);
        }

        return buffer;
    }

    internal static ComputeBuffer? ComputeRangeBandsFast(StockData data, ComputeContext context, int length, double stdDevFactor, MovingAvgType maType, string? key)
    {
        if (BandLineFor(key, BandLine.Middle) is not { } line)
        {
            return null;
        }

        var (input, _, _, _, _) = CalculationsHelper.GetInputValuesList(data);
        var middle = BandMiddle(data, maType, length, input);
        if (line == BandLine.Middle)
        {
            return Publish(context, middle);
        }

        var (highest, lowest) = length <= 1 ? (middle, middle) : CalculationsHelper.GetMaxAndMinValuesList(middle, length);
        var factor = line == BandLine.Upper ? stdDevFactor : -stdDevFactor;
        var buffer = context.Rent(input.Count);
        var span = buffer.WritableSpan;
        for (var i = 0; i < input.Count; i++)
        {
            span[i] = RangeBandArithmetic.Band(middle[i], highest[i], lowest[i], factor);
        }

        return buffer;
    }

    internal static ComputeBuffer? ComputeRangeIdentifierFast(StockData data, ComputeContext context, string? key)
    {
        if (BandLineFor(key, BandLine.Middle) is not { } line)
        {
            return null;
        }

        var (input, high, low, _, _) = CalculationsHelper.GetInputValuesList(data);
        var buffer = context.Rent(input.Count);
        var span = buffer.WritableSpan;
        double up = 0, down = 0;
        for (var i = 0; i < input.Count; i++)
        {
            var currentValue = input[i];
            var inside = currentValue < up && currentValue > down;
            up = inside ? up : high[i];
            down = inside ? down : low[i];
            span[i] = line switch
            {
                BandLine.Upper => up,
                BandLine.Lower => down,
                _ => PriceMean.Of(up, down),
            };
        }

        return buffer;
    }

    internal static ComputeBuffer? ComputeTimePriceIndicatorFast(StockData data, ComputeContext context, int length, string? key)
    {
        if (key is not (null or "UpperBand" or "LowerBand"))
        {
            return null;
        }

        // The options clamp to 1, as the batch does; an arm reached another way must not divide by or log 0.
        length = Math.Max(1, length);

        var (_, high, low, _, _) = CalculationsHelper.GetInputValuesList(data);
        var (highest, lowest) = CalculationsHelper.GetMaxAndMinValuesList(high, low, length);
        var buffer = context.Rent(high.Count);
        var span = buffer.WritableSpan;
        var lowerSide = key == "LowerBand";

        // The bar each of the two last fired on; LastIndexOf over the flags is -1 before the first.
        int lastRising = -1, lastFalling = -1;
        for (var i = 0; i < high.Count; i++)
        {
            var prevHighest = i >= 1 ? highest[i - 1] : 0;
            var prevLowest = i >= 1 ? lowest[i - 1] : 0;
            if (high[i] > prevHighest)
            {
                lastRising = i;
            }

            if (low[i] < prevLowest)
            {
                lastFalling = i;
            }

            double since = i - (lowerSide ? lastFalling : lastRising);
            span[i] = length != 0 ? ((since > length ? length : since) / length) - 0.5 : 0;
        }

        return buffer;
    }

    internal static ComputeBuffer? ComputeTrendForceHistogramFast(StockData data, ComputeContext context, int length, string? key)
    {
        if (key is not (null or "Tfh"))
        {
            return null;
        }

        var (input, _, _, _, _) = CalculationsHelper.GetInputValuesList(data);
        var (highest, lowest) = CalculationsHelper.GetMaxAndMinValuesList(input, length);
        var buffer = context.Rent(input.Count);
        var span = buffer.WritableSpan;
        var sum = new ExactMeanAccumulator();
        // The reference's a and b are 0/1 breakout flags, and "a - prevA == 1" is a rising edge; as booleans
        // the same tests need no floating-point equality.
        bool prevA = false, prevB = false;
        double c = 0, d = 0;
        for (var i = 0; i < input.Count; i++)
        {
            var currentValue = input[i];
            var prevHighest = i >= 1 ? highest[i - 1] : 0;
            var prevLowest = i >= 1 ? lowest[i - 1] : 0;
            var a = currentValue > prevHighest;
            var b = currentValue < prevLowest;
            c = a ? c + 1 : b && !prevB ? 0 : c;
            d = b ? d + 1 : a && !prevA ? 0 : d;
            var avg = (c + d) / 2;
            sum.Add(avg);
            span[i] = avg - sum.Mean(i + 1);
            prevA = a;
            prevB = b;
        }

        return buffer;
    }

    internal static ComputeBuffer? ComputeVanillaAbcdPatternFast(StockData data, ComputeContext context, string? key)
    {
        if (key is not (null or "Vabcd"))
        {
            return null;
        }

        var (input, _, _, _, _) = CalculationsHelper.GetInputValuesList(data);
        var buffer = context.Rent(input.Count);
        var span = buffer.WritableSpan;
        double os = 0;
        for (var i = 0; i < input.Count; i++)
        {
            var currentValue = input[i];
            var prevValue1 = i >= 1 ? input[i - 1] : 0;
            var prevValue2 = i >= 2 ? input[i - 2] : 0;
            var prevValue3 = i >= 3 ? input[i - 3] : 0;
            var up = prevValue3 > prevValue2 && prevValue1 > prevValue2 && currentValue < prevValue2;
            var dn = prevValue3 < prevValue2 && prevValue1 < prevValue2 && currentValue > prevValue2;
            var prevOs = os;
            os = up ? 1 : dn ? 0 : prevOs;
            span[i] = os - prevOs;
        }

        return buffer;
    }

    internal static ComputeBuffer? ComputeZweigMarketBreadthFast(StockData data, ComputeContext context, int length, MovingAvgType maType, string? key)
    {
        if (key is not (null or "Zmbti"))
        {
            return null;
        }

        var (input, _, _, _, _) = CalculationsHelper.GetInputValuesList(data);
        var advances = new RollingSum();
        var declines = new RollingSum();
        var ratio = new List<double>(input.Count);
        for (var i = 0; i < input.Count; i++)
        {
            var currentValue = input[i];
            var prevValue = i >= 1 ? input[i - 1] : 0;
            advances.Add(currentValue > prevValue ? 1 : 0);
            declines.Add(currentValue < prevValue ? 1 : 0);
            var advSum = advances.Sum(length);
            var decSum = declines.Sum(length);
            ratio.Add(advSum + decSum != 0 ? advSum / (advSum + decSum) : 0);
        }

        return Publish(context, IsolatedAverage(data, maType, length, ratio));
    }

    internal static ComputeBuffer? ComputeVolumePositiveNegativeFast(StockData data, ComputeContext context, MovingAvgType maType, int length, int smoothLength, string? key)
    {
        // Only the averages the exact window carries; any other runs the batch's list arithmetic, which
        // TryComputeFast reaches through the bound call when this returns null.
        if (key is not (null or "Vpni" or "Signal") || !StrengthWindow.Supports(maType))
        {
            return null;
        }

        var result = VolumePositiveNegativeWindow.Calculate(data, maType, length, smoothLength);
        return Publish(context, result.Outputs[key ?? "Vpni"]);
    }
}
