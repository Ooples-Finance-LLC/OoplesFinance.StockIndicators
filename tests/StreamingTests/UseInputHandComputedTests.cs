using OoplesFinance.StockIndicators.Streaming;

namespace OoplesFinance.StockIndicators.Tests.Unit.StreamingTests;

/// <summary>
/// Every input preset, through representative indicators, against values worked out by hand. v1.1.0's
/// <c>new StockData(..., InputName.X)</c> stored the name and read the closes regardless, so every input gave the
/// close's answer (#182); these pin that each preset now reaches the calculation.
/// </summary>
public sealed class UseInputHandComputedTests
{
    // Open, high, low, close, chosen so every preset differs and every mean below is exact in binary.
    private static readonly (double Open, double High, double Low, double Close)[] Rows =
    {
        (8, 12, 4, 10),
        (10, 16, 8, 14),
        (14, 20, 12, 18),
    };

    // The preset's value on each row, by hand from its definition.
    public static IEnumerable<object[]> Presets()
    {
        yield return new object[] { "Close", new[] { 10d, 14, 18 } };
        yield return new object[] { "Open", new[] { 8d, 10, 14 } };
        yield return new object[] { "High", new[] { 12d, 16, 20 } };
        yield return new object[] { "Low", new[] { 4d, 8, 12 } };
        yield return new object[] { "MedianPrice", new[] { 8d, 12, 16 } };              // (h + l) / 2
        yield return new object[] { "TypicalPrice", new[] { 26d / 3, 38d / 3, 50d / 3 } }; // (h + l + c) / 3
        yield return new object[] { "FullTypicalPrice", new[] { 8.5, 12, 16 } };         // (o + h + l + c) / 4
        yield return new object[] { "WeightedClose", new[] { 9d, 13, 17 } };             // (h + l + 2c) / 4
        yield return new object[] { "AveragePrice", new[] { 9d, 12, 16 } };              // (o + c) / 2
    }

    private static IInputSeries Preset(string name) => name switch
    {
        "Close" => InputSeries.Close,
        "Open" => InputSeries.Open,
        "High" => InputSeries.High,
        "Low" => InputSeries.Low,
        "MedianPrice" => InputSeries.MedianPrice,
        "TypicalPrice" => InputSeries.TypicalPrice,
        "FullTypicalPrice" => InputSeries.FullTypicalPrice,
        "WeightedClose" => InputSeries.WeightedClose,
        "AveragePrice" => InputSeries.AveragePrice,
        _ => throw new ArgumentOutOfRangeException(nameof(name))
    };

    private static StockData Data() => new(Rows.Select(r => r.Open), Rows.Select(r => r.High), Rows.Select(r => r.Low),
        Rows.Select(r => r.Close), Rows.Select(_ => 1000d), Rows.Select((_, i) => DateTime.UnixEpoch.AddDays(i)));

    [Theory]
    [MemberData(nameof(Presets))]
    public void EachPresetReachesTheSimpleAndWeightedAverages(string preset, double[] input)
    {
#pragma warning disable CS0618 // The v1 batch surface is what is under test.
        var sma = Data().UseInput(Preset(preset)).CalculateSimpleMovingAverage(2).CustomValuesList;
        var wma = Data().UseInput(Preset(preset)).CalculateWeightedMovingAverage(2).CustomValuesList;
#pragma warning restore CS0618

        // SMA(2) = (x[i-1] + x[i]) / 2; WMA(2) = (x[i-1] + 2 x[i]) / 3.
        for (var i = 1; i < input.Length; i++)
        {
            Assert.Equal((input[i - 1] + input[i]) / 2, sma[i], 12);
            Assert.Equal((input[i - 1] + 2 * input[i]) / 3, wma[i], 12);
        }
    }

    [Theory]
    [MemberData(nameof(Presets))]
    public void EachPresetReachesTheStreamingState(string preset, double[] input)
    {
        using var state = new CustomInputState(new SimpleMovingAverageState(2), Preset(preset));
        var values = new double[Rows.Length];
        for (var i = 0; i < Rows.Length; i++)
        {
            var r = Rows[i];
            var time = DateTime.UnixEpoch.AddDays(i);
            values[i] = state.Update(new OhlcvBar("HAND", BarTimeframe.Days(1), time, time, r.Open, r.High, r.Low, r.Close, 1000, true),
                true, false).Value;
        }

        for (var i = 1; i < input.Length; i++) Assert.Equal((input[i - 1] + input[i]) / 2, values[i], 12);
    }
}
