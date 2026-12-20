
namespace OoplesFinance.StockIndicators;

public static partial class Calculations
{
    /// <summary>
    /// Calculates the moving average convergence divergence.
    /// </summary>
    /// <param name="stockData">The stock data.</param>
    /// <param name="movingAvgType">Average type of the moving.</param>
    /// <param name="fastLength">Length of the fast.</param>
    /// <param name="slowLength">Length of the slow.</param>
    /// <param name="signalLength">Length of the signal.</param>
    /// <returns></returns>
    [Obsolete("Use the v2.0 Builder API (StockIndicatorBuilder) instead. See MIGRATION.md for details.")]
    public static StockData CalculateMovingAverageConvergenceDivergence(this StockData stockData,
        MovingAvgType movingAvgType = MovingAvgType.ExponentialMovingAverage, int fastLength = 12, int slowLength = 26, int signalLength = 9)
    {
        List<Signal>? signalsList = CreateSignalsList(stockData);
        var (inputList, _, _, _, _) = GetInputValuesList(stockData);

        // The line is the difference of two near-equal averages and the histogram the difference of it and its
        // own average, so a simple average that is merely within a bound of its window's mean becomes a large
        // relative error once they cancel. Each simple stage rounds its exact window once instead.
        var rounded = movingAvgType == MovingAvgType.SimpleMovingAverage;
        var fastEmaList = rounded ? BollingerArithmetic.Mean(inputList, fastLength) : GetMovingAverageList(stockData, movingAvgType, fastLength, inputList);
        var slowEmaList = rounded ? BollingerArithmetic.Mean(inputList, slowLength) : GetMovingAverageList(stockData, movingAvgType, slowLength, inputList);
        var macdList = GetDifferenceList(fastEmaList, slowEmaList);
        var finiteInput = FiniteSignalInput.Create(macdList, out var finiteCount);
        var macdSignalLineList = rounded ? BollingerArithmetic.Mean(finiteInput, signalLength)
            : GetMovingAverageList(stockData, movingAvgType, signalLength, finiteInput);
        for (var i = finiteCount; i < macdSignalLineList.Count; i++) macdSignalLineList[i] = double.NaN;
        var macdHistogramList = GetDifferenceList(macdList, macdSignalLineList);
        for (var i = 0; i < stockData.Count; i++)
        {
            var macdHistogram = macdHistogramList[i];
            var prevMacdHistogram = i >= 1 ? macdHistogramList[i - 1] : 0;

            var signal = GetCompareSignal(macdHistogram, prevMacdHistogram);
            signalsList?.Add(signal);
        }

        stockData.SetOutputValues(() => new Dictionary<string, List<double>>{
            { "Macd", macdList },
            { "Signal", macdSignalLineList },
            { "Histogram", macdHistogramList }
        });
        stockData.SetSignals(signalsList);
        stockData.SetCustomValues(macdList);
        stockData.IndicatorName = IndicatorName.MovingAverageConvergenceDivergence;

        return stockData;
    }


    /// <summary>
    /// Calculates the Moving Average Convergence Divergence Leader
    /// </summary>
    /// <param name="stockData"></param>
    /// <param name="maType"></param>
    /// <param name="fastLength"></param>
    /// <param name="slowLength"></param>
    /// <param name="signalLength"></param>
    /// <returns></returns>
    [Obsolete("Use the v2.0 Builder API (StockIndicatorBuilder) instead. See MIGRATION.md for details.")]
    public static StockData CalculateMovingAverageConvergenceDivergenceLeader(this StockData stockData, 
        MovingAvgType maType = MovingAvgType.ExponentialMovingAverage, int fastLength = 12, int slowLength = 26, int signalLength = 9)
    {
        List<double> macdList = new(stockData.Count);
        List<double> macdHistogramList = new(stockData.Count);
        List<double> diff12List = new(stockData.Count);
        List<double> diff26List = new(stockData.Count);
        List<double> i1List = new(stockData.Count);
        List<double> i2List = new(stockData.Count);
        List<Signal>? signalsList = CreateSignalsList(stockData);
        var (inputList, _, _, _, _) = GetInputValuesList(stockData);

        var emaListInput = FiniteSignalInput.Create(inputList, out var emaListCount);
        var emaList = maType == MovingAvgType.SimpleMovingAverage ? BollingerArithmetic.Mean(emaListInput, fastLength)
            : GetMovingAverageList(stockData, maType, fastLength, emaListInput);
        for (var i = emaListCount; i < emaList.Count; i++) emaList[i] = double.NaN;
        var ema26ListInput = FiniteSignalInput.Create(inputList, out var ema26ListCount);
        var ema26List = maType == MovingAvgType.SimpleMovingAverage ? BollingerArithmetic.Mean(ema26ListInput, slowLength)
            : GetMovingAverageList(stockData, maType, slowLength, ema26ListInput);
        for (var i = ema26ListCount; i < ema26List.Count; i++) ema26List[i] = double.NaN;

        for (var i = 0; i < stockData.Count; i++)
        {
            var currentValue = inputList[i];
            var ema12 = emaList[i];
            var ema26 = ema26List[i];

            var diff12 = currentValue - ema12;
            diff12List.Add(diff12);

            var diff26 = currentValue - ema26;
            diff26List.Add(diff26);
        }

        var diff12EmaListInput = FiniteSignalInput.Create(diff12List, out var diff12EmaListCount);
        var diff12EmaList = maType == MovingAvgType.SimpleMovingAverage ? BollingerArithmetic.Mean(diff12EmaListInput, fastLength)
            : GetMovingAverageList(stockData, maType, fastLength, diff12EmaListInput);
        for (var i = diff12EmaListCount; i < diff12EmaList.Count; i++) diff12EmaList[i] = double.NaN;
        var diff26EmaListInput = FiniteSignalInput.Create(diff26List, out var diff26EmaListCount);
        var diff26EmaList = maType == MovingAvgType.SimpleMovingAverage ? BollingerArithmetic.Mean(diff26EmaListInput, slowLength)
            : GetMovingAverageList(stockData, maType, slowLength, diff26EmaListInput);
        for (var i = diff26EmaListCount; i < diff26EmaList.Count; i++) diff26EmaList[i] = double.NaN;
        for (var i = 0; i < stockData.Count; i++)
        {
            var ema12 = emaList[i];
            var ema26 = ema26List[i];
            var diff12Ema = diff12EmaList[i];
            var diff26Ema = diff26EmaList[i];

            var i1 = ema12 + diff12Ema;
            i1List.Add(i1);

            var i2 = ema26 + diff26Ema;
            i2List.Add(i2);

            var macd = i1 - i2;
            macdList.Add(macd);
        }

        var macdSignalLineListInput = FiniteSignalInput.Create(macdList, out var macdSignalLineListCount);
        var macdSignalLineList = maType == MovingAvgType.SimpleMovingAverage ? BollingerArithmetic.Mean(macdSignalLineListInput, signalLength)
            : GetMovingAverageList(stockData, maType, signalLength, macdSignalLineListInput);
        for (var i = macdSignalLineListCount; i < macdSignalLineList.Count; i++) macdSignalLineList[i] = double.NaN;
        for (var i = 0; i < stockData.Count; i++)
        {
            var macd = macdList[i];
            var macdSignalLine = macdSignalLineList[i];

            var prevMacdHistogram = i >= 1 ? macdHistogramList[i - 1] : 0;
            var macdHistogram = macd - macdSignalLine;
            macdHistogramList.Add(macdHistogram);

            var signal = GetCompareSignal(macdHistogram, prevMacdHistogram);
            signalsList?.Add(signal);
        }

        stockData.SetOutputValues(() => new Dictionary<string, List<double>>{
            { "Macd", macdList },
            { "I1", i1List },
            { "I2", i2List }
        });
        stockData.SetSignals(signalsList);
        stockData.SetCustomValues(macdList);
        stockData.IndicatorName = IndicatorName.MovingAverageConvergenceDivergenceLeader;

        return stockData;
    }


    /// <summary>
    /// Calculates the MacZ Vwap Indicator
    /// </summary>
    /// <param name="stockData"></param>
    /// <param name="maType"></param>
    /// <param name="fastLength"></param>
    /// <param name="slowLength"></param>
    /// <param name="signalLength"></param>
    /// <param name="length1"></param>
    /// <param name="length2"></param>
    /// <param name="gamma"></param>
    /// <returns></returns>
    [Obsolete("Use the v2.0 Builder API (StockIndicatorBuilder) instead. See MIGRATION.md for details.")]
    public static StockData CalculateMacZVwapIndicator(this StockData stockData, MovingAvgType maType = MovingAvgType.SimpleMovingAverage, 
        int fastLength = 12, int slowLength = 25, int signalLength = 9, int length1 = 20, int length2 = 25, double gamma = 0.02)
    {
        var (input, _, _, _, _) = GetInputValuesList(stockData);
        var result = MacZVwapWindow.Calculate(stockData, input, maType, fastLength, slowLength, signalLength, length1, length2, gamma, false);
        var line = result.Line.ToList();
        stockData.SetOutputValues(() => new Dictionary<string, List<double>> { { "Macz", line }, { "Signal", result.SignalLine.ToList() }, { "Histogram", result.Histogram.ToList() } });
        stockData.SetSignals(result.Trades.ToList()); stockData.SetCustomValues(line); stockData.IndicatorName = IndicatorName.MacZVwapIndicator;
        return stockData;
    }


    /// <summary>
    /// Calculates the MacZ Indicator
    /// </summary>
    /// <param name="stockData"></param>
    /// <param name="maType"></param>
    /// <param name="fastLength"></param>
    /// <param name="slowLength"></param>
    /// <param name="signalLength"></param>
    /// <param name="length"></param>
    /// <param name="gamma"></param>
    /// <param name="mult"></param>
    /// <returns></returns>
    [Obsolete("Use the v2.0 Builder API (StockIndicatorBuilder) instead. See MIGRATION.md for details.")]
    public static StockData CalculateMacZIndicator(this StockData stockData, MovingAvgType maType = MovingAvgType.SimpleMovingAverage, 
        int fastLength = 12, int slowLength = 25, int signalLength = 9, int length = 25, double gamma = 0.02, double mult = 1)
    {
        var (input, _, _, _, _) = GetInputValuesList(stockData);
        var result = MacZWindow.Calculate(stockData, input, maType, fastLength, slowLength, signalLength, length, mult, false);
        var line = result.Line.ToList();
        stockData.SetOutputValues(() => new Dictionary<string, List<double>> { { "Macz", line }, { "Signal", result.SignalLine.ToList() }, { "Histogram", result.Histogram.ToList() } });
        stockData.SetSignals(result.Trades.ToList()); stockData.SetCustomValues(line);
        stockData.IndicatorName = IndicatorName.MacZIndicator;
        return stockData;
    }


    /// <summary>
    /// Calculates the Mirrored Moving Average Convergence Divergence
    /// </summary>
    /// <param name="stockData"></param>
    /// <param name="maType"></param>
    /// <param name="length"></param>
    /// <param name="signalLength"></param>
    /// <returns></returns>
    [Obsolete("Use the v2.0 Builder API (StockIndicatorBuilder) instead. See MIGRATION.md for details.")]
    public static StockData CalculateMirroredMovingAverageConvergenceDivergence(this StockData stockData,
        MovingAvgType maType = MovingAvgType.ExponentialMovingAverage, int length = 20, int signalLength = 9)
    {
        List<Signal>? signalsList = CreateSignalsList(stockData);
        var (inputList, _, _, openList, _) = GetInputValuesList(stockData);

        var emaOpenList = maType == MovingAvgType.SimpleMovingAverage ? BollingerArithmetic.Mean(openList, length) : GetMovingAverageList(stockData, maType, length, openList);
        var emaCloseList = maType == MovingAvgType.SimpleMovingAverage ? BollingerArithmetic.Mean(inputList, length) : GetMovingAverageList(stockData, maType, length, inputList);
        var macdList = GetDifferenceList(emaCloseList, emaOpenList);
        var macdMirrorList = GetDifferenceList(emaOpenList, emaCloseList);
        var macdInput = FiniteSignalInput.Create(macdList, out var macdFiniteCount);
        var macdSignalLineList = maType == MovingAvgType.SimpleMovingAverage ? BollingerArithmetic.Mean(macdInput, signalLength) : GetMovingAverageList(stockData, maType, signalLength, macdInput);
        for (var i = macdFiniteCount; i < macdSignalLineList.Count; i++) macdSignalLineList[i] = double.NaN;
        var macdMirrorInput = FiniteSignalInput.Create(macdMirrorList, out var macdMirrorFiniteCount);
        var macdMirrorSignalLineList = maType == MovingAvgType.SimpleMovingAverage ? BollingerArithmetic.Mean(macdMirrorInput, signalLength) : GetMovingAverageList(stockData, maType, signalLength, macdMirrorInput);
        for (var i = macdMirrorFiniteCount; i < macdMirrorSignalLineList.Count; i++) macdMirrorSignalLineList[i] = double.NaN;
        var macdHistogramList = GetDifferenceList(macdList, macdSignalLineList);
        var macdMirrorHistogramList = GetDifferenceList(macdMirrorList, macdMirrorSignalLineList);
        for (var i = 0; i < stockData.Count; i++)
        {
            var macdHistogram = macdHistogramList[i];
            var macdMirrorHistogram = macdMirrorHistogramList[i];
            var prevMacdHistogram = i >= 1 ? macdHistogramList[i - 1] : 0;

            var signal = GetCompareSignal(macdHistogram, prevMacdHistogram);
            signalsList?.Add(signal);
        }

        stockData.SetOutputValues(() => new Dictionary<string, List<double>>{
            { "Macd", macdList },
            { "Signal", macdSignalLineList },
            { "Histogram", macdHistogramList },
            { "MirrorMacd", macdMirrorList },
            { "MirrorSignal", macdMirrorSignalLineList },
            { "MirrorHistogram", macdMirrorHistogramList }
        });
        stockData.SetSignals(signalsList);
        stockData.SetCustomValues(macdList);
        stockData.IndicatorName = IndicatorName.MirroredMovingAverageConvergenceDivergence;

        return stockData;
    }

}

