using System.Reflection;
using OoplesFinance.StockIndicators.Builder;

namespace OoplesFinance.StockIndicators.Tests.Unit.ValidationTests;

/// <summary>
/// An indicator's value at a bar may depend only on that bar and the ones before it. Run on the first 400
/// bars and again on the first 300, every series must agree on those 300 bars, bit for bit. A value that
/// changes when later bars are appended has read the future, which in a backtest is look-ahead bias.
/// </summary>
/// <remarks>
/// Every indicator <see cref="IndicatorInvoker"/> reaches is checked with every <see cref="MovingAvgType"/>
/// its batch method accepts. A filter whose published definition is centred is exempt only through
/// <see cref="IndicatorCausality"/>, never by a list kept here.
/// </remarks>
public sealed class IndicatorPrefixStabilityTests
{
    private const int LongRun = 400;
    private const int ShortRun = 300;

    /// <summary>
    /// Indicators that need a second price series and cannot be invoked with one symbol's bars.
    /// </summary>
    private static readonly HashSet<IndicatorName> NeedsMarketData = new()
    {
        IndicatorName.ComparePriceMomentumOscillator,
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

    [Theory]
    [MemberData(nameof(AllIndicators))]
    public void EarlierValuesDoNotChangeWhenLaterBarsArrive(IndicatorName name)
    {
        if (IndicatorCausality.IsNonCausal(name))
        {
            return;
        }

        var parameters = IndicatorInvoker.GetParameters(name) ?? Array.Empty<ParameterInfo>();
        var averageSlot = Array.FindIndex(parameters, p => p.ParameterType == typeof(MovingAvgType));
        var kinds = averageSlot < 1
            ? new MovingAvgType?[] { null }
            : Enum.GetValues(typeof(MovingAvgType)).Cast<MovingAvgType>().Select(k => (MovingAvgType?)k).ToArray();
        var failures = new List<string>();

        foreach (var kind in kinds)
        {
            if (kind is { } average && IndicatorCausality.IsNonCausal(average))
            {
                continue;
            }

            var arguments = kind is { } chosen ? Arguments(parameters, averageSlot, chosen) : Array.Empty<object>();
            var label = kind is { } named ? $"{name} with {named}" : name.ToString();
            Dictionary<string, List<double>> full, prefix;
            try
            {
                full = AllSeries(IndicatorInvoker.Invoke(Market(LongRun), name, arguments));
            }
            catch (InvalidOperationException) when (kind is not null)
            {
                // An average this indicator does not support is refused for every length of history alike.
                continue;
            }

            prefix = AllSeries(IndicatorInvoker.Invoke(Market(ShortRun), name, arguments));
            foreach (var series in prefix)
            {
                if (!full.TryGetValue(series.Key, out var longer))
                {
                    failures.Add($"{label}: '{series.Key}' is published on {ShortRun} bars but not on {LongRun}");
                    continue;
                }

                if (series.Value.Count == 0 && longer.Count == 0)
                {
                    continue;
                }

                if (series.Value.Count != ShortRun || longer.Count != LongRun)
                {
                    failures.Add($"{label}: '{series.Key}' has {series.Value.Count} values for {ShortRun} bars and {longer.Count} for {LongRun}");
                    continue;
                }

                for (var i = 0; i < ShortRun; i++)
                {
                    var early = series.Value[i];
                    var late = longer[i];
                    if (BitConverter.DoubleToInt64Bits(early) != BitConverter.DoubleToInt64Bits(late)
                        && !(double.IsNaN(early) && double.IsNaN(late)))
                    {
                        failures.Add($"{label}: '{series.Key}' at bar {i} is {early:R} on {ShortRun} bars and {late:R} on {LongRun}");
                        break;
                    }
                }
            }
        }

        Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
    }

    private static object[] Arguments(ParameterInfo[] parameters, int averageSlot, MovingAvgType kind)
    {
        // Parameter 0 is the StockData; every parameter before the average keeps its default.
        var arguments = new object[averageSlot];
        for (var i = 1; i < averageSlot; i++)
        {
            arguments[i - 1] = parameters[i].HasDefaultValue && parameters[i].DefaultValue is { } value
                ? value
                : throw new InvalidOperationException($"Parameter '{parameters[i].Name}' has no default to keep.");
        }

        arguments[averageSlot - 1] = kind;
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
