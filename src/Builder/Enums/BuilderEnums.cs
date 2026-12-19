namespace OoplesFinance.StockIndicators.Builder;

/// <summary>
/// Indicates the source kind for indicator data.
/// </summary>
public enum IndicatorSourceKind
{
    /// <summary>
    /// Batch processing mode - all data is available upfront.
    /// </summary>
    Batch,

    /// <summary>
    /// Streaming processing mode - data arrives in real-time.
    /// </summary>
    Streaming
}

/// <summary>
/// Determines when indicators are computed.
/// </summary>
public enum IndicatorComputePolicy
{
    /// <summary>
    /// Indicators are computed on-demand when accessed.
    /// </summary>
    Lazy,

    /// <summary>
    /// All configured indicators are computed immediately.
    /// </summary>
    Eager
}

/// <summary>
/// Preset indicator selections.
/// </summary>
public enum IndicatorPreset
{
    /// <summary>
    /// No default indicators - only compute what is explicitly configured.
    /// This is the recommended default for optimal performance.
    /// </summary>
    None,

    /// <summary>
    /// All available indicators.
    /// </summary>
    All,

    /// <summary>
    /// Core indicators only (SMA, RSI, MACD, Bollinger Bands).
    /// </summary>
    Core,

    /// <summary>
    /// Only specified indicators.
    /// </summary>
    Only
}

/// <summary>
/// Universe of symbols to use.
/// </summary>
public enum SymbolUniverse
{
    /// <summary>
    /// Use provider's default symbols.
    /// </summary>
    ProviderDefault,

    /// <summary>
    /// All US market symbols.
    /// </summary>
    AllUs,

    /// <summary>
    /// All available symbols across all markets.
    /// </summary>
    All
}

/// <summary>
/// Benchmark types for comparison.
/// </summary>
public enum BenchmarkKind
{
    /// <summary>
    /// SPY ETF benchmark.
    /// </summary>
    Spy,

    /// <summary>
    /// QQQ ETF benchmark.
    /// </summary>
    Qqq,

    /// <summary>
    /// Custom symbol benchmark.
    /// </summary>
    Custom
}

/// <summary>
/// Fee model types for backtesting.
/// </summary>
public enum FeeModel
{
    /// <summary>
    /// No fees.
    /// </summary>
    None,

    /// <summary>
    /// Fixed fee per trade.
    /// </summary>
    Fixed,

    /// <summary>
    /// Percentage-based fee.
    /// </summary>
    Percent
}

/// <summary>
/// Which of a stop and a target a backtest fills when one bar reaches both, since a bar's high and low do not
/// say which came first.
/// </summary>
public enum IntrabarFillOrder
{
    /// <summary>
    /// The stop fills first. Conservative: a backtest never books a target the market may not have given it.
    /// </summary>
    WorstCase,

    /// <summary>
    /// The target fills first. Optimistic; useful only as the other bound of what the bar allows.
    /// </summary>
    BestCase,

    /// <summary>
    /// The bar is assumed to travel open, nearer extreme, farther extreme, close - the assumption TradingView's
    /// broker emulator makes without finer bars: when the high is no farther from the open than the low, the high
    /// came first. Still an assumption about one bar, not a reading of finer data.
    /// </summary>
    OhlcPath
}

/// <summary>
/// Slippage model types for backtesting.
/// </summary>
public enum SlippageModel
{
    /// <summary>
    /// No slippage.
    /// </summary>
    None,

    /// <summary>
    /// Fixed tick-based slippage.
    /// </summary>
    FixedTicks,

    /// <summary>
    /// Percentage-based slippage.
    /// </summary>
    Percent
}

/// <summary>
/// Formula operations for computed series.
/// </summary>
public enum FormulaOp
{
    /// <summary>
    /// Add two series.
    /// </summary>
    Add,

    /// <summary>
    /// Subtract two series.
    /// </summary>
    Subtract,

    /// <summary>
    /// Multiply two series.
    /// </summary>
    Multiply,

    /// <summary>
    /// Divide two series.
    /// </summary>
    Divide
}

/// <summary>
/// Types of series nodes in the computation graph.
/// </summary>
public enum SeriesNodeKind
{
    /// <summary>
    /// Base price series.
    /// </summary>
    Base,

    /// <summary>
    /// Indicator-computed series.
    /// </summary>
    Indicator,

    /// <summary>
    /// Formula-computed series.
    /// </summary>
    Formula,

    /// <summary>
    /// Multi-stock indicator (compares stock vs market/benchmark).
    /// </summary>
    MultiStockIndicator
}

/// <summary>
/// Trade actions for auto-trading.
/// </summary>
public enum TradeAction
{
    /// <summary>
    /// Market buy order.
    /// </summary>
    MarketBuy,

    /// <summary>
    /// Market sell order.
    /// </summary>
    MarketSell,

    /// <summary>
    /// Close existing position.
    /// </summary>
    ClosePosition
}
