using System.Reflection;
using OoplesFinance.StockIndicators.Builder;
using OoplesFinance.StockIndicators.Helpers;

namespace OoplesFinance.StockIndicators.Tests.Unit.ValidationTests;

/// <summary>
/// An indicator's value at a bar may depend only on that bar and the ones before it. Run on the first 400
/// bars and again on the first 300, every series must agree on those 300 bars, bit for bit. A value that
/// changes when later bars are appended has read the future, which in a backtest is look-ahead bias.
/// </summary>
/// <remarks>
/// Every <see cref="MovingAvgType"/> is checked on its own, and every indicator <see cref="IndicatorInvoker"/> reaches
/// is checked with its defaults and, where its batch method takes an average, with a few ordinary averages, so a
/// future read in the indicator's own code shows up whatever average it is given. A filter whose published
/// definition is centred is exempt only through <see cref="IndicatorCausality"/>, never by a list kept here.
/// </remarks>
public sealed class IndicatorPrefixStabilityTests
{
    private const int LongRun = 400;
    private const int ShortRun = 300;

    /// <summary>
    /// Indicators that need a series one symbol's bars cannot give: a second symbol, or (McClellan) net advances.
    /// </summary>
    private static readonly HashSet<IndicatorName> NeedsMarketData = new()
    {
        IndicatorName.ComparePriceMomentumOscillator,
        IndicatorName.McClellanOscillator,
        IndicatorName.KaufmanStressIndicator,
        IndicatorName.RSMKIndicator,
        IndicatorName.RelativeNormalizedVolatility,
        IndicatorName.RelativeStrength3DIndicator,
        IndicatorName.SectorRotationModel
    };

    public static TheoryData<IndicatorName> AllIndicators
    {
        get
        {
            var data = new TheoryData<IndicatorName>();
            foreach (var name in IndicatorInvoker.GetSupportedIndicators())
            {
                if (!NeedsMarketData.Contains(name))
                {
                    data.Add(name);
                }
            }

            return data;
        }
    }

    /// <summary>
    /// Averages an indicator is checked with when it takes one: the ordinary price-scale ones. Each average type's
    /// own causality is checked once, directly, by <see cref="EveryMovingAverageReadsOnlyThePast"/>.
    /// </summary>
    private static readonly MovingAvgType[] IndicatorAverages =
    {
        MovingAvgType.SimpleMovingAverage, MovingAvgType.ExponentialMovingAverage,
        MovingAvgType.WeightedMovingAverage, MovingAvgType.WildersSmoothingMethod
    };

    public static TheoryData<MovingAvgType> AllAverages
    {
        get
        {
            var data = new TheoryData<MovingAvgType>();
            foreach (var kind in Enum.GetValues(typeof(MovingAvgType)).Cast<MovingAvgType>())
            {
                data.Add(kind);
            }

            return data;
        }
    }

    /// <summary>
    /// Each average over the close and over an oscillator-scale series, at a short, a middle and a long length.
    /// An indicator hands an average its own series - an RSI, a band - while an average that also reads the bars'
    /// high, low, open or volume reads them from the bars, so it is checked on a series that is not the close too.
    /// </summary>
    [Theory]
    [MemberData(nameof(AllAverages))]
    public void EveryMovingAverageReadsOnlyThePast(MovingAvgType kind)
    {
        if (IndicatorCausality.IsNonCausal(kind))
        {
            return;
        }

        List<double> Run(int bars, int length, bool oscillator)
        {
            var data = Market(bars);
            var input = oscillator
                ? data.ClosePrices.Select((close, i) => 50 + (20 * Math.Sin(i / 5.0)) + ((close - 100) / 3)).ToList()
                : data.ClosePrices.ToList();
            return CalculationsHelper.GetMovingAverageList(data, kind, length, input);
        }

        var failures = new List<string>();
        foreach (var length in new[] { 14, 50, 200 })
        {
            foreach (var oscillator in new[] { false, true })
            {
                Compare($"{kind}({length}) over {(oscillator ? "an oscillator" : "the close")}", "<average>",
                    Run(ShortRun, length, oscillator), Run(LongRun, length, oscillator), failures);
            }
        }

        Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
    }

    /// <summary>
    /// Averages that read the bars' high, low, open or volume besides the series they are given.
    /// </summary>
    /// <remarks>
    /// The truncation screen of v1.1 found these reading later bars through the indicators below. The current
    /// averages are causal on their own (above) and each pairing must stay so or refuse the average outright.
    /// The true range adjusted average is checked on its own above; through these indicators its exact fallback
    /// does not yet finish on an oscillator's series, so it is left out here until that fallback is bounded.
    /// </remarks>
    private static readonly MovingAvgType[] BarReadingAverages =
    {
        MovingAvgType.AtrFilteredExponentialMovingAverage, MovingAvgType.MiddleHighLowMovingAverage,
        MovingAvgType.VolumeWeightedAveragePrice, MovingAvgType.RatioOCHLAverager
    };

    public static TheoryData<IndicatorName> ScreenedIndicators => new()
    {
        IndicatorName.CCTStochRelativeStrengthIndex, IndicatorName.RainbowOscillator, IndicatorName.TrendTraderBands,
        IndicatorName.UltimateMovingAverageBands, IndicatorName.BollingerBandsAverageTrueRange,
        IndicatorName.VervoortModifiedBollingerBandIndicator, IndicatorName.HurstCycleChannel, IndicatorName.AutoFilter,
        IndicatorName.TStepLeastSquaresMovingAverage, IndicatorName.FisherTransformStochasticOscillator
    };

    [Theory]
    [MemberData(nameof(ScreenedIndicators))]
    public void ScreenedIndicatorsReadOnlyThePastThroughBarReadingAverages(IndicatorName name)
    {
        var failures = new List<string>();
        CheckIndicator(name, BarReadingAverages, failures);
        Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
    }

    [Theory]
    [MemberData(nameof(AllIndicators))]
    public void EarlierValuesDoNotChangeWhenLaterBarsArrive(IndicatorName name)
    {
        if (IndicatorCausality.IsNonCausal(name))
        {
            return;
        }

        var failures = new List<string>();
        CheckIndicator(name, IndicatorAverages, failures);
        Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
    }

    /// <summary>
    /// Checks the indicator with its defaults and, where its batch method takes an average, with each of
    /// <paramref name="averages"/>; an average it refuses is refused for every length of history alike.
    /// </summary>
    private static void CheckIndicator(IndicatorName name, IEnumerable<MovingAvgType> averages, List<string> failures)
    {
        var parameters = IndicatorInvoker.GetParameters(name) ?? Array.Empty<ParameterInfo>();
        var averageSlot = Array.FindIndex(parameters, p => p.ParameterType == typeof(MovingAvgType));
        var kinds = averageSlot < 0
            ? new MovingAvgType?[] { null }
            : new MovingAvgType?[] { null }.Concat(averages.Select(k => (MovingAvgType?)k)).ToArray();

        foreach (var kind in kinds)
        {
            if (kind is { } average && IndicatorCausality.IsNonCausal(average))
            {
                continue;
            }

            var arguments = kind is { } chosen ? Arguments(parameters, averageSlot, chosen) : Array.Empty<object>();
            var label = kind is { } named ? $"{name} with {named}" : name.ToString();
            var full = Run(LongRun, kind, arguments, out var fullRefused);
            var prefix = Run(ShortRun, kind, arguments, out var prefixRefused);
            if (fullRefused || prefixRefused)
            {
                // An average this indicator does not support is refused for every length of history alike.
                if (fullRefused != prefixRefused)
                {
                    failures.Add($"{label}: refused on {(fullRefused ? LongRun : ShortRun)} bars but not on {(fullRefused ? ShortRun : LongRun)}");
                }

                continue;
            }

            foreach (var key in prefix.Keys.Except(full.Keys))
            {
                failures.Add($"{label}: '{key}' is published on {ShortRun} bars but not on {LongRun}");
            }

            foreach (var key in full.Keys.Except(prefix.Keys))
            {
                failures.Add($"{label}: '{key}' is published on {LongRun} bars but not on {ShortRun}");
            }

            foreach (var series in prefix)
            {
                if (!full.TryGetValue(series.Key, out var longer))
                {
                    continue;
                }

                if (series.Value.Count == 0 && longer.Count == 0)
                {
                    continue;
                }

                Compare(label, series.Key, series.Value, longer, failures);
            }
        }

        Dictionary<string, List<double>> Run(int bars, MovingAvgType? kind, object[] arguments, out bool refused)
        {
            refused = false;
            try
            {
                return AllSeries(IndicatorInvoker.Invoke(Market(bars), name, arguments));
            }
            catch (InvalidOperationException ex) when (kind is not null && ex.GetBaseException() is NotSupportedException)
            {
                refused = true;
                return new Dictionary<string, List<double>>();
            }
        }
    }

    private static void Compare(string label, string key, IReadOnlyList<double> prefix, IReadOnlyList<double> full, List<string> failures)
    {
        if (prefix.Count != ShortRun || full.Count != LongRun)
        {
            failures.Add($"{label}: '{key}' has {prefix.Count} values for {ShortRun} bars and {full.Count} for {LongRun}");
            return;
        }

        for (var i = 0; i < ShortRun; i++)
        {
            var early = prefix[i];
            var late = full[i];
            if (BitConverter.DoubleToInt64Bits(early) != BitConverter.DoubleToInt64Bits(late))
            {
                failures.Add($"{label}: '{key}' at bar {i} is {early:R} on {ShortRun} bars and {late:R} on {LongRun}");
                return;
            }
        }
    }

    private static object[] Arguments(ParameterInfo[] parameters, int averageSlot, MovingAvgType kind)
    {
        // The invoker's parameters start after the StockData; every one before the average keeps its default.
        var arguments = new object[averageSlot + 1];
        for (var i = 0; i < averageSlot; i++)
        {
            arguments[i] = parameters[i].HasDefaultValue && parameters[i].DefaultValue is { } value
                ? value
                : throw new InvalidOperationException($"Parameter '{parameters[i].Name}' has no default to keep.");
        }

        arguments[averageSlot] = kind;
        return arguments;
    }

    private static Dictionary<string, List<double>> AllSeries(StockData result)
    {
        var series = new Dictionary<string, List<double>>(StringComparer.Ordinal)
        {
            ["<primary>"] = result.CustomValuesList,
        };

        foreach (var output in result.OutputValues)
        {
            series[output.Key] = output.Value;
        }

        // A signal decided from later bars is look-ahead too, so the signals are held to the same rule.
        series["<signals>"] = result.SignalsList.Select(signal => (double)(int)signal).ToList();
        return series;
    }

    /// <summary>
    /// A deterministic market with trend, two cycles and irregular noise, gaps between bars, and varying volume.
    /// The first <paramref name="bars"/> bars are the same whatever the count, so only appended bars differ.
    /// </summary>
    private static StockData Market(int bars)
    {
        var open = new List<double>(bars); var high = new List<double>(bars); var low = new List<double>(bars);
        var close = new List<double>(bars); var volume = new List<double>(bars); var dates = new List<DateTime>(bars);
        var previous = 100.0;
        for (var i = 0; i < bars; i++)
        {
            var noise = ((i * 7919L) % 101 - 50) / 25.0;
            var price = 100 + (0.05 * i) + (10 * Math.Sin(i / 7.0)) + (4 * Math.Sin(i / 3.1)) + noise;
            open.Add(previous);
            close.Add(price);
            high.Add(Math.Max(previous, price) + 0.5 + ((i * 31L) % 7) / 7.0);
            low.Add(Math.Min(previous, price) - 0.5 - ((i * 17L) % 5) / 5.0);
            volume.Add(1_000_000 + ((i * 7919L) % 1000) * 1000);
            dates.Add(new DateTime(2015, 1, 1).AddDays(i));
            previous = price;
        }

        return new StockData(open, high, low, close, volume, dates);
    }
}
