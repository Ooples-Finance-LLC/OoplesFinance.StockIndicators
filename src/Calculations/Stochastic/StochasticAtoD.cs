
namespace OoplesFinance.StockIndicators;

public static partial class Calculations
{
    /// <summary>
    /// Calculates the adaptive stochastic.
    /// </summary>
    /// <param name="stockData">The stock data.</param>
    /// <param name="length">The length.</param>
    /// <param name="fastLength">Length of the fast.</param>
    /// <param name="slowLength">Length of the slow.</param>
    /// <returns></returns>
    [Obsolete("Use the v2.0 Builder API (StockIndicatorBuilder) instead. See MIGRATION.md for details.")]
    public static StockData CalculateAdaptiveStochastic(this StockData stockData, int length = 50, int fastLength = 50, int slowLength = 200)
    {
        var (input, _, _, _, _) = GetInputValuesList(stockData); var window = new AdaptiveStochasticWindow(length, fastLength, slowLength);
        var values = new List<double>(input.Count); var signals = CreateSignalsList(stockData);
        foreach (var price in input) { var point = window.Next(price, true); values.Add(point.Value); signals?.Add(point.Signal); }
        stockData.SetOutputValues(() => new Dictionary<string, List<double>> { { "Ast", values } }); stockData.SetSignals(signals); stockData.SetCustomValues(values); stockData.IndicatorName = IndicatorName.AdaptiveStochastic; return stockData;
    }


    /// <summary>
    /// Calculates the Bilateral Stochastic Oscillator
    /// </summary>
    /// <param name="stockData"></param>
    /// <param name="maType"></param>
    /// <param name="length"></param>
    /// <param name="signalLength"></param>
    /// <returns></returns>
    [Obsolete("Use the v2.0 Builder API (StockIndicatorBuilder) instead. See MIGRATION.md for details.")]
    public static StockData CalculateBilateralStochasticOscillator(this StockData stockData, MovingAvgType maType = MovingAvgType.SimpleMovingAverage,
        int length = 100, int signalLength = 20)
    {
        var (input, _, _, _, _) = GetInputValuesList(stockData); var external = Builder.Compute.ComponentAverage.HasOverrides || !StrengthWindow.Supports(maType);
        var components = external ? BilateralStochasticWindow.Components(stockData, input, maType, length, signalLength) : null; using var window = new BilateralStochasticWindow(maType, length, signalLength, external);
        var bull = new List<double>(input.Count); var bear = new List<double>(input.Count); var line = new List<double>(input.Count); var signalLine = new List<double>(input.Count); var signals = CreateSignalsList(stockData);
        for (var i = 0; i < input.Count; i++) { var point = window.Next(input[i], true, components?[0][i], components?[1][i], components?[2][i]); bull.Add(point.Bull); bear.Add(point.Bear); line.Add(point.Bso); signalLine.Add(point.SignalLine); signals?.Add(point.Signal); }
        stockData.SetOutputValues(() => new Dictionary<string, List<double>> { { "Bull", bull }, { "Bear", bear }, { "Bso", line }, { "Signal", signalLine } }); stockData.SetSignals(signals); stockData.SetCustomValues(line); stockData.IndicatorName = IndicatorName.BilateralStochasticOscillator; return stockData;
    }


    /// <summary>
    /// Calculates the DiNapoli Preferred Stochastic Oscillator
    /// </summary>
    /// <param name="stockData"></param>
    /// <param name="length1"></param>
    /// <param name="length2"></param>
    /// <param name="length3"></param>
    /// <returns></returns>
    [Obsolete("Use the v2.0 Builder API (StockIndicatorBuilder) instead. See MIGRATION.md for details.")]
    public static StockData CalculateDiNapoliPreferredStochasticOscillator(this StockData stockData, int length1 = 8, int length2 = 3, int length3 = 3)
    {
        List<double> rList = new(stockData.Count);
        List<double> sList = new(stockData.Count);
        List<Signal>? signalsList = CreateSignalsList(stockData);
        var (inputList, highList, lowList, _, _) = GetInputValuesList(stockData);
        var (highestList, lowestList) = GetMaxAndMinValuesList(highList, lowList, length1);

        for (var i = 0; i < stockData.Count; i++)
        {
            var currentValue = inputList[i];
            var max = highestList[i];
            var min = lowestList[i];
            var fast = ClampedRangePosition.Percent(currentValue, min, max);

            var prevR = GetLastOrDefault(rList);
            var r = prevR + ((fast - prevR) / length2);
            rList.Add(r);

            var prevS = GetLastOrDefault(sList);
            var s = prevS + ((r - prevS) / length3);
            sList.Add(s);

            var signal = GetRsiSignal(r - s, prevR - prevS, r, prevR, 70, 30);
            signalsList?.Add(signal);
        }

        stockData.SetOutputValues(() => new Dictionary<string, List<double>>{
            { "Dpso", rList },
            { "Signal", sList }
        });
        stockData.SetSignals(signalsList);
        stockData.SetCustomValues(rList);
        stockData.IndicatorName = IndicatorName.DiNapoliPreferredStochasticOscillator;

        return stockData;
    }


    /// <summary>
    /// Calculates the Double Smoothed Stochastic
    /// </summary>
    /// <param name="stockData"></param>
    /// <param name="maType"></param>
    /// <param name="length1"></param>
    /// <param name="length2"></param>
    /// <param name="length3"></param>
    /// <param name="length4"></param>
    /// <returns></returns>
    [Obsolete("Use the v2.0 Builder API (StockIndicatorBuilder) instead. See MIGRATION.md for details.")]
    public static StockData CalculateDoubleSmoothedStochastic(this StockData stockData, MovingAvgType maType = MovingAvgType.ExponentialMovingAverage, int length1 = 2,
        int length2 = 3, int length3 = 15, int length4 = 3)
    {
        var (input, high, low, _, _) = GetInputValuesList(stockData); var external = Builder.Compute.ComponentAverage.HasOverrides || !StrengthWindow.Supports(maType);
        var components = external ? DoubleSmoothedStochasticWindow.Components(stockData, input, high, low, maType, length1, length2, length3, length4) : null; using var window = new DoubleSmoothedStochasticWindow(maType, length1, length2, length3, length4, external);
        var line = new List<double>(input.Count); var signalLine = new List<double>(input.Count); var signals = CreateSignalsList(stockData);
        for (var i = 0; i < input.Count; i++) { var point = window.Next(high[i], low[i], input[i], true, components?[0][i], components?[1][i], components?[2][i]); line.Add(point.Dss); signalLine.Add(point.SignalLine); signals?.Add(point.Signal); }
        stockData.SetOutputValues(() => new Dictionary<string, List<double>> { { "Dss", line }, { "Signal", signalLine } }); stockData.SetSignals(signals); stockData.SetCustomValues(line); stockData.IndicatorName = IndicatorName.DoubleSmoothedStochastic; return stockData;
    }


    /// <summary>
    /// Calculates the Double Stochastic Oscillator
    /// </summary>
    /// <param name="stockData"></param>
    /// <param name="maType"></param>
    /// <param name="length"></param>
    /// <param name="smoothLength"></param>
    /// <returns></returns>
    [Obsolete("Use the v2.0 Builder API (StockIndicatorBuilder) instead. See MIGRATION.md for details.")]
    public static StockData CalculateDoubleStochasticOscillator(this StockData stockData, MovingAvgType maType = MovingAvgType.SimpleMovingAverage, int length = 14,
        int smoothLength = 3)
    {
        List<double> doubleKList = new(stockData.Count);
        List<Signal>? signalsList = CreateSignalsList(stockData);

        var stochasticList = CalculateStochasticOscillator(stockData, maType, length: length).ChainedValues;
        var (highestList, lowestList) = GetMaxAndMinValuesList(stochasticList, length);

        for (var i = 0; i < stockData.Count; i++)
        {
            var slowK = stochasticList[i];
            var highestSlowK = highestList[i];
            var lowestSlowK = lowestList[i];

            var doubleK = ClampedRangePosition.Percent(slowK, lowestSlowK, highestSlowK);
            doubleKList.Add(doubleK);
        }

        List<double> doubleSlowKList;
        List<double> doubleKSignalList;
        if (maType == MovingAvgType.SimpleMovingAverage)
        {
            using var first = new Streaming.RoundedSimpleMovingAverageSmoother(Math.Max(1, smoothLength));
            using var second = new Streaming.RoundedSimpleMovingAverageSmoother(Math.Max(1, smoothLength));
            doubleSlowKList = doubleKList.Select(value => first.Next(value, true)).ToList();
            doubleKSignalList = doubleSlowKList.Select(value => second.Next(value, true)).ToList();
        }
        else
        {
            // Both calls remain explicit for generated component constructor discovery.
            doubleSlowKList = GetMovingAverageList(stockData, maType, smoothLength, doubleKList);
            doubleKSignalList = GetMovingAverageList(stockData, maType, smoothLength, doubleSlowKList);
        }
        for (var i = 0; i < stockData.Count; i++)
        {
            var doubleSlowK = doubleSlowKList[i];
            var doubleKSignal = doubleKSignalList[i];
            var prevDoubleslowk = i >= 1 ? doubleSlowKList[i - 1] : 0;
            var prevDoubleKSignal = i >= 1 ? doubleKSignalList[i - 1] : 0;

            var signal = GetRsiSignal(doubleSlowK - doubleKSignal, prevDoubleslowk - prevDoubleKSignal, doubleSlowK, prevDoubleslowk, 80, 20);
            signalsList?.Add(signal);
        }

        stockData.SetOutputValues(() => new Dictionary<string, List<double>>{
            { "Dso", doubleSlowKList },
            { "Signal", doubleKSignalList }
        });
        stockData.SetSignals(signalsList);
        stockData.SetCustomValues(doubleSlowKList);
        stockData.IndicatorName = IndicatorName.DoubleStochasticOscillator;

        return stockData;
    }


    /// <summary>
    /// Calculates the DMI Stochastic
    /// </summary>
    /// <param name="stockData"></param>
    /// <param name="maType"></param>
    /// <param name="length1"></param>
    /// <param name="length2"></param>
    /// <param name="length3"></param>
    /// <param name="length4"></param>
    /// <returns></returns>
    [Obsolete("Use the v2.0 Builder API (StockIndicatorBuilder) instead. See MIGRATION.md for details.")]
    public static StockData CalculateDMIStochastic(this StockData stockData, MovingAvgType maType = MovingAvgType.SimpleMovingAverage, int length1 = 10,
        int length2 = 10, int length3 = 3, int length4 = 3)
    {
        List<double> dmiOscillatorList = new(stockData.Count);
        List<double> fastKList = new(stockData.Count);
        List<Signal>? signalsList = CreateSignalsList(stockData);

        var adxList = CalculateAverageDirectionalIndex(stockData, maType, length1);
        var diPlusList = adxList.ChainedOutputs["DiPlus"];
        var diMinusList = adxList.ChainedOutputs["DiMinus"];

        for (var i = 0; i < stockData.Count; i++)
        {
            var pdi = diPlusList[i];
            var ndi = diMinusList[i];

            // Star's DMI oscillator is +DI less -DI, so the stochastic of it is high in an uptrend.
            var dmiOscillator = pdi - ndi;
            dmiOscillatorList.Add(dmiOscillator);
        }

        var (highestList, lowestList) = GetMaxAndMinValuesList(dmiOscillatorList, length2);
        for (var i = 0; i < stockData.Count; i++)
        {
            var highest = highestList[i];
            var lowest = lowestList[i];
            var dmiOscillator = dmiOscillatorList[i];

            var fastK = highest - lowest != 0 ? MinOrMax((dmiOscillator - lowest) / (highest - lowest) * 100, 100, 0) : 0;
            fastKList.Add(fastK);
        }

        var slowKList = GetMovingAverageList(stockData, maType, length3, fastKList);
        var dmiStochList = GetMovingAverageList(stockData, maType, length4, slowKList);
        for (var i = 0; i < stockData.Count; i++)
        {
            var dmiStoch = dmiStochList[i];
            var prevDmiStoch1 = i >= 1 ? dmiStochList[i - 1] : 0;
            var prevDmiStoch2 = i >= 2 ? dmiStochList[i - 2] : 0;

            var signal = GetRsiSignal(dmiStoch - prevDmiStoch1, prevDmiStoch1 - prevDmiStoch2, dmiStoch, prevDmiStoch1, 90, 10);
            signalsList?.Add(signal);
        }

        stockData.SetOutputValues(() => new Dictionary<string, List<double>>{
            { "DmiStochastic", dmiStochList }
        });
        stockData.SetSignals(signalsList);
        stockData.SetCustomValues(dmiStochList);
        stockData.IndicatorName = IndicatorName.DMIStochastic;

        return stockData;
    }

}

