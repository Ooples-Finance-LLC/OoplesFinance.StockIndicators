using OoplesFinance.StockIndicators.Builder.Signals;
using OoplesFinance.StockIndicators.Builder.Trading;
using OoplesFinance.StockIndicators.Indicators;

namespace OoplesFinance.StockIndicators.Builder.Backtest;

/// <summary>
/// Simulates the configured trade rules against the bars and signals of a run, one bar at a time.
/// </summary>
/// <remarks>
/// <para>
/// This is the backtest node on a run: the same rules that <see cref="StockIndicatorBuilder.ConfigureAutoTrading"/>
/// sends to a broker are filled here against each bar's close instead, so backtesting a strategy is the
/// same program as running it. It advances with the run, so over a finite source the results cover the
/// whole history, and over a live one they are the paper results to date.
/// </para>
/// <para>
/// A buy rule closes a short and opens a long; a sell rule closes a long and opens a short; a close rule
/// closes whatever is open. Stops, targets and the holding limit come from
/// <see cref="BacktestOptions.RiskManagement"/>, and are checked before the bar's signals are acted on.
/// </para>
/// </remarks>
internal sealed class SignalBacktestEngine
{
    private readonly BacktestOptions _options;
    private readonly PositionSizingOptions _positionSizing;
    private readonly RiskManagementOptions _riskManagement;
    private readonly IReadOnlyList<AutoTradeRule> _rules;
    private readonly IReadOnlyList<ExtendedAutoTradeRule> _extendedRules;
    private readonly List<TradeRecord> _trades = new();
    private readonly List<EquityPoint> _equityCurve = new();
    private readonly string _symbol;

    private double _equity;
    private double _peakEquity;
    private double _maxDrawdown;
    private double _maxDrawdownPercent;
    private DateTime _drawdownStart;
    private int _maxDrawdownDays;
    private Position? _currentPosition;
    private double _totalFees;
    private double _totalSlippage;
    private DateTime _dailyStart;
    private double _dailyStartEquity;
    private double _lastMarkedEquity;
    private bool _started;
    private bool _finished;
    private DateTime _firstTime;
    private Bar _lastBar;
    private int _lastIndex = -1;
    private int? _lastTradeIndex;
    private bool _halted;
    private double _previousClose = double.NaN;
    private double _atr = double.NaN;
    private int _trueRanges;

    internal SignalBacktestEngine(BacktestOptions options, AutoTradingConfiguration trading)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _positionSizing = options.PositionSizing ?? new PositionSizingOptions();
        _riskManagement = options.RiskManagement ?? new RiskManagementOptions();
        _rules = trading.Rules;
        _extendedRules = trading.ExtendedRules;
        _symbol = trading.Settings.DefaultSymbol;

        // Every fill is against this run's bars, which are one instrument. A rule for another symbol would be
        // filled at this one's prices and share its position, so it is refused rather than simulated wrongly.
        foreach (var rule in _extendedRules)
            if (rule.Symbol is { } symbol && !string.Equals(symbol, _symbol, StringComparison.OrdinalIgnoreCase))
                throw new NotSupportedException(
                    "A backtest fills against the run's own bars, which are " + _symbol + ". A rule for " + symbol
                    + " cannot be simulated on them; backtest it on a run over " + symbol + ".");

        _equity = options.InitialCapital ?? 100_000;
        _peakEquity = _equity;
        _dailyStartEquity = _equity;
        _lastMarkedEquity = _equity;
    }

    /// <summary>Advances the simulation by one bar and the signals that fired on it.</summary>
    internal void OnBar(Bar bar, int index, IReadOnlyList<SignalEvent> fired)
    {
        if (_finished) return;
        // A bar before the period or inside the warm-up trades nothing, but it is history the ATR may read:
        // skipping it seeded a stop or a size on the first active bar from that bar's range alone.
        if ((_options.StartDate is { } from && bar.Time < from) || (_options.WarmupBars is { } warmup && index < warmup))
        {
            UpdateAtr(bar);
            return;
        }

        // The period is over: what is open closes at the last bar inside it, as it does when a history ends.
        // Only skipping these bars left a live run's position open for as long as the source kept running.
        if (_options.EndDate is { } until && bar.Time > until)
        {
            Finish();
            return;
        }

        if (!_started)
        {
            _started = true;
            _firstTime = bar.Time;
            _drawdownStart = bar.Time;
            _dailyStart = bar.Time;
        }

        _lastBar = bar;
        _lastIndex = index;

        if (bar.Time.Date != _dailyStart.Date)
        {
            _dailyStart = bar.Time;
            // The day starts from equity marked at the previous close, the same marking the limits compare
            // against; realised equity alone left an open position's overnight move out of the baseline.
            _dailyStartEquity = _lastMarkedEquity;
        }

        if (_currentPosition is not null)
        {
            UpdatePositionPnL(bar);
            if (!CheckRiskManagementExit(bar, index)) UpdateTrail(bar);
        }

        // The ATR a stop or a size taken at this close uses includes this bar, which is complete by then.
        UpdateAtr(bar);

        for (var i = 0; i < fired.Count; i++)
        {
            Act(bar, index, fired[i]);
        }

        UpdateEquityCurve(bar);
    }

    /// <summary>Closes what is still open at the last bar, once the source has run out.</summary>
    internal void Finish()
    {
        if (_finished) return;
        _finished = true;
        if (_currentPosition is not null && _lastIndex >= 0)
        {
            ClosePosition(_lastBar, _lastIndex, TradeExitReason.EndOfBacktest);

            // The last point was marked before the closing fill's fee and slippage; the curve ends on the
            // capital the results report.
            _equityCurve.RemoveAt(_equityCurve.Count - 1);
            UpdateEquityCurve(_lastBar);
        }
    }

    /// <summary>The results so far: everything, once <see cref="Finish"/> has run.</summary>
    internal BacktestResults Results()
    {
        var startDate = _options.StartDate ?? (_started ? _firstTime : DateTime.MinValue);
        var endDate = _options.EndDate ?? (_started ? _lastBar.Time : DateTime.MinValue);
        return _started ? CalculateResults(startDate, endDate) : CreateEmptyResults(startDate, endDate);
    }

    /// <summary>Wilder's average true range over <see cref="RiskManagementOptions.AtrPeriod"/> bars, seeded by
    /// the mean of the true ranges seen while fewer than that many exist.</summary>
    private void UpdateAtr(Bar bar)
    {
        var trueRange = double.IsNaN(_previousClose)
            ? bar.High - bar.Low
            : Math.Max(bar.High, _previousClose) - Math.Min(bar.Low, _previousClose);
        _previousClose = bar.Close;
        var period = Math.Max(1, _riskManagement.AtrPeriod ?? 14);
        _trueRanges++;
        _atr = _trueRanges == 1
            ? trueRange
            : _atr + ((trueRange - _atr) / Math.Min(_trueRanges, period));
    }

    private void Act(Bar bar, int index, SignalEvent fired)
    {
        for (var i = 0; i < _rules.Count; i++)
        {
            if (ReferenceEquals(_rules[i].Signal, fired.Signal))
            {
                Apply(bar, index, _rules[i].Action, fired.Name, null);
            }
        }

        for (var i = 0; i < _extendedRules.Count; i++)
        {
            var rule = _extendedRules[i];
            if (rule.Signal is { } signal ? ReferenceEquals(signal, fired.Signal) : rule.Matches(fired.Name))
            {
                Apply(bar, index, rule.Action, fired.Name, rule);
            }
        }
    }

    private void Apply(Bar bar, int index, TradeAction action, string signalName, ExtendedAutoTradeRule? rule)
    {
        // At most one trade every MinTradingInterval bars, counted from the last fill of any kind: two opposing
        // signals on one bar used to open and close within it.
        // Close everything and open nothing, as the broker does with the same rule. Reading only the action
        // here turned a liquidating sell into a short. A liquidation only reduces risk, so the trading interval
        // below never holds it back.
        if (rule is { CloseAllPositions: true })
        {
            ClosePosition(bar, index, TradeExitReason.Signal, signalName);
            return;
        }

        // At most one signal trade every MinTradingInterval bars, counted from the last fill of any kind: two
        // opposing signals on one bar used to open and close within it. Stops, targets and the other risk exits
        // are checked before the signals and are not throttled.
        var interval = Math.Max(1, _options.MinTradingInterval ?? 1);
        if (_lastTradeIndex is { } last && index - last < interval) return;

        var direction = action switch
        {
            TradeAction.MarketBuy => 1,
            TradeAction.MarketSell => -1,
            _ => 0
        };

        if (_currentPosition is not null && _currentPosition.Direction != direction)
        {
            ClosePosition(bar, index, TradeExitReason.Signal, signalName);
        }

        // The drawdown limit stops trading for the rest of the backtest, as RiskManagementOptions describes.
        if (direction != 0 && _currentPosition is null && !_halted && !IsDailyLimitReached(bar))
        {
            OpenPosition(bar, index, direction, signalName, rule);
        }
    }

    /// <summary>
    /// Opens a new position (called by signal evaluation).
    /// </summary>
    private void OpenPosition(Bar bar, int barIndex, int direction, string? signalName, ExtendedAutoTradeRule? rule)
    {
        if (_currentPosition is not null)
        {
            return; // Already in a position
        }

        var quantity = rule?.PositionSize is { } size ? RuleSize(size, rule.StopLoss, bar.Close) : CalculatePositionSize(bar.Close);
        if (quantity <= 0)
        {
            return;
        }

        var slippage = CalculateSlippage(bar.Close, direction);
        var entryPrice = bar.Close + slippage;
        // A percent fee is charged on the fill's value, the slipped price, as the exit's is.
        var fees = CalculateFees(entryPrice * quantity);

        _currentPosition = new Position
        {
            EntryTime = bar.Time,
            EntryPrice = entryPrice,
            EntryBar = barIndex,
            Direction = direction,
            Quantity = quantity,
            EntryFees = fees,
            EntrySlippage = Math.Abs(slippage) * quantity,
            EntrySignal = signalName,
            HighestPrice = entryPrice,
            LowestPrice = entryPrice,
            TrailHigh = entryPrice,
            TrailLow = entryPrice,
            RuleStop = rule?.StopLoss,
            RuleTarget = rule?.TakeProfit,
            EntryAtr = _atr
        };
        _lastTradeIndex = barIndex;

        _equity -= fees;
        _totalFees += fees;
        _totalSlippage += Math.Abs(slippage) * quantity;
    }

    private void ClosePosition(Bar bar, int barIndex, TradeExitReason reason, string? signalName = null,
        double? fillPrice = null, bool slipped = true)
    {
        if (_currentPosition is null)
        {
            return;
        }

        var pos = _currentPosition;
        var direction = pos.Direction;
        // A signal, a time or a risk-limit exit is a market order at the close. A stop or a target fills at the
        // price its order names, which the caller passes.
        var price = fillPrice ?? bar.Close;
        var slippage = slipped ? CalculateSlippage(price, -direction) : 0; // Opposite direction for exit
        var exitPrice = price + slippage;
        var fees = CalculateFees(exitPrice * pos.Quantity);

        // Between the fills, which already carry the slippage. TradeRecord.NetPnL is GrossPnL - Fees - Slippage, so
        // GrossPnL is reported before slippage; reporting the fill difference there took the slippage off twice.
        var fillPnL = (exitPrice - pos.EntryPrice) * pos.Quantity * direction;
        var tradeSlippage = pos.EntrySlippage + Math.Abs(slippage) * pos.Quantity;

        var trade = new TradeRecord
        {
            EntryTime = pos.EntryTime,
            ExitTime = bar.Time,
            Symbol = _symbol,
            Direction = direction,
            EntryPrice = pos.EntryPrice,
            ExitPrice = exitPrice,
            Quantity = pos.Quantity,
            GrossPnL = fillPnL + tradeSlippage,
            Fees = fees + pos.EntryFees,
            Slippage = tradeSlippage,
            ReturnPercent = pos.EntryPrice > 0 ? (exitPrice - pos.EntryPrice) / pos.EntryPrice * 100 * direction : 0,
            DurationBars = barIndex - pos.EntryBar,
            ExitReason = reason,
            EntrySignal = pos.EntrySignal,
            ExitSignal = signalName,
            MaxAdverseExcursion = direction > 0
                ? (pos.EntryPrice - pos.LowestPrice) * pos.Quantity
                : (pos.HighestPrice - pos.EntryPrice) * pos.Quantity,
            MaxFavorableExcursion = direction > 0
                ? (pos.HighestPrice - pos.EntryPrice) * pos.Quantity
                : (pos.EntryPrice - pos.LowestPrice) * pos.Quantity
        };

        _trades.Add(trade);
        _equity += fillPnL - fees; // the entry fee left equity when the position opened
        _totalFees += fees;
        _totalSlippage += Math.Abs(slippage) * pos.Quantity;
        _lastTradeIndex = barIndex;
        if (reason == TradeExitReason.RiskLimit) _halted = true;

        _currentPosition = null;
    }

    private void UpdatePositionPnL(Bar bar)
    {
        if (_currentPosition is null)
        {
            return;
        }

        // Track high/low for MAE/MFE
        if (bar.High > _currentPosition.HighestPrice)
        {
            _currentPosition.HighestPrice = bar.High;
        }
        if (bar.Low < _currentPosition.LowestPrice)
        {
            _currentPosition.LowestPrice = bar.Low;
        }
    }

    /// <summary>
    /// Moves a trailing stop's anchor to this bar's extreme, after the bar's own stop check: within a bar the
    /// high and low do not say which came first, so raising the stop from this bar's high before testing this
    /// bar's low tripped stops on prices the bar may only have reached afterwards.
    /// </summary>
    private void UpdateTrail(Bar bar)
    {
        if (_currentPosition is not { } pos) return;
        if (bar.High > pos.TrailHigh) pos.TrailHigh = bar.High;
        if (bar.Low < pos.TrailLow) pos.TrailLow = bar.Low;
    }

    private bool CheckRiskManagementExit(Bar bar, int barIndex)
    {
        if (_currentPosition is null)
        {
            return false;
        }

        var pos = _currentPosition;

        // A rule's own stop and target, as the broker would attach them to the order, before the defaults.
        double? stopPrice = null;
        var stopReason = TradeExitReason.StopLoss;
        if (pos.RuleStop is { } ruleStop)
        {
            stopPrice = RuleStopPrice(pos, ruleStop);
            if (ruleStop.IsTrailing) stopReason = TradeExitReason.TrailingStop;
        }
        else if (_riskManagement.StopLossType != StopLossType.None)
        {
            stopPrice = CalculateStopPrice(pos);
            if (_riskManagement.StopLossType is StopLossType.TrailingPercent or StopLossType.TrailingDollar)
                stopReason = TradeExitReason.TrailingStop;
        }

        double? targetPrice = null;
        if (pos.RuleTarget is { } ruleTarget)
        {
            var value = (double)ruleTarget.Value;
            targetPrice = ruleTarget.IsPercent
                ? pos.EntryPrice * (1 + (pos.Direction * value / 100))
                : pos.EntryPrice + (pos.Direction * value);
        }
        else if (_riskManagement.TakeProfitType != TakeProfitType.None)
        {
            targetPrice = CalculateTakeProfitPrice(pos);
        }

        if (StopOrTarget(bar, pos.Direction, stopPrice, targetPrice) is { } exit)
        {
            if (exit.IsStop)
                ClosePosition(bar, barIndex, stopReason, fillPrice: exit.Price);
            else
                ClosePosition(bar, barIndex, TradeExitReason.TakeProfit, fillPrice: exit.Price, slipped: false);
            return true;
        }

        // Check max holding period
        if (_riskManagement.MaxHoldingPeriod.HasValue)
        {
            var holdingPeriod = barIndex - pos.EntryBar;
            if (holdingPeriod >= _riskManagement.MaxHoldingPeriod.Value)
            {
                ClosePosition(bar, barIndex, TradeExitReason.MaxHoldingPeriod);
                return true;
            }
        }

        // Check max drawdown, on equity marked to this bar: an open loss is a drawdown, and realised equity alone
        // let an unrealised 20% loss through a 10% limit.
        if (_riskManagement.MaxDrawdownPercent.HasValue)
        {
            var marked = MarkedEquity(bar);
            var peak = Math.Max(_peakEquity, marked);
            var currentDrawdown = peak > 0 ? (peak - marked) / peak * 100 : 0;
            if (currentDrawdown >= _riskManagement.MaxDrawdownPercent.Value)
            {
                ClosePosition(bar, barIndex, TradeExitReason.RiskLimit);
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Which of a stop and a target this bar fills, and at what price, or null when it reaches neither.
    /// </summary>
    /// <remarks>
    /// A bar that opens beyond a level fills it at the open: a stop then fills worse than its price, a target
    /// better. Otherwise a level the bar's range reaches fills at its own price. A bar that reaches both without
    /// opening beyond either is resolved by <see cref="BacktestOptions.IntrabarFillOrder"/>.
    /// </remarks>
    private (bool IsStop, double Price)? StopOrTarget(Bar bar, int direction, double? stop, double? target)
    {
        // Beyond: on the losing side of a level for this position. Reaches: on the winning side.
        bool Beyond(double price, double level) => direction > 0 ? price <= level : price >= level;
        bool Reaches(double price, double level) => direction > 0 ? price >= level : price <= level;
        var adverse = direction > 0 ? bar.Low : bar.High;
        var favourable = direction > 0 ? bar.High : bar.Low;

        if (stop is { } s && Beyond(bar.Open, s)) return (true, bar.Open);
        if (target is { } t && Reaches(bar.Open, t)) return (false, bar.Open);

        var stopHit = stop is { } s2 && Beyond(adverse, s2);
        var targetHit = target is { } t2 && Reaches(favourable, t2);
        if (stopHit && targetHit)
        {
            var stopFirst = _options.IntrabarFillOrder switch
            {
                IntrabarFillOrder.BestCase => false,
                IntrabarFillOrder.OhlcPath => direction > 0
                    ? bar.Open - bar.Low < bar.High - bar.Open
                    : bar.High - bar.Open < bar.Open - bar.Low,
                _ => true
            };
            return stopFirst ? (true, stop ?? bar.Close) : (false, target ?? bar.Close);
        }

        if (stopHit) return (true, stop ?? bar.Close);
        if (targetHit) return (false, target ?? bar.Close);
        return null;
    }

    private double CalculateStopPrice(Position pos)
    {
        var stopValue = _riskManagement.StopLossValue ?? 2.0;

        return _riskManagement.StopLossType switch
        {
            StopLossType.FixedPercent => pos.Direction > 0
                ? pos.EntryPrice * (1 - stopValue / 100)
                : pos.EntryPrice * (1 + stopValue / 100),

            StopLossType.FixedDollar => pos.Direction > 0
                ? pos.EntryPrice - stopValue
                : pos.EntryPrice + stopValue,

            StopLossType.TrailingPercent => pos.Direction > 0
                ? pos.TrailHigh * (1 - stopValue / 100)
                : pos.TrailLow * (1 + stopValue / 100),

            StopLossType.TrailingDollar => pos.Direction > 0
                ? pos.TrailHigh - stopValue
                : pos.TrailLow + stopValue,

            StopLossType.AtrBased => pos.EntryPrice - (pos.Direction * AtrStopDistance(pos.EntryAtr)),

            _ => pos.Direction > 0 ? 0 : double.MaxValue
        };
    }

    private double AtrStopDistance(double atr) => atr * (_riskManagement.AtrStopMultiplier ?? 2.0);

    /// <summary>
    /// The price distance from entry to the configured stop, in the stop's own unit: a percent of the price, a
    /// dollar amount per share, or a multiple of the ATR. Reading every stop as a percent made a $5 stop on a
    /// $200 price a $10 risk.
    /// </summary>
    private double StopDistance(double price, double atr)
    {
        var stopValue = _riskManagement.StopLossValue ?? 2.0;
        return _riskManagement.StopLossType switch
        {
            StopLossType.FixedDollar or StopLossType.TrailingDollar => stopValue,
            StopLossType.AtrBased => AtrStopDistance(atr),
            _ => price * (stopValue / 100)
        };
    }

    private double CalculateTakeProfitPrice(Position pos)
    {
        var profitValue = _riskManagement.TakeProfitValue ?? 3.0;

        return _riskManagement.TakeProfitType switch
        {
            TakeProfitType.FixedPercent => pos.Direction > 0
                ? pos.EntryPrice * (1 + profitValue / 100)
                : pos.EntryPrice * (1 - profitValue / 100),

            TakeProfitType.FixedDollar => pos.Direction > 0
                ? pos.EntryPrice + profitValue
                : pos.EntryPrice - profitValue,

            TakeProfitType.RiskRewardRatio => CalculateRiskRewardTarget(pos, profitValue),

            TakeProfitType.AtrBased => pos.EntryPrice
                + (pos.Direction * pos.EntryAtr * (_riskManagement.AtrProfitMultiplier ?? 3.0)),

            _ => pos.Direction > 0 ? double.MaxValue : 0
        };
    }

    private double CalculateRiskRewardTarget(Position pos, double ratio)
    {
        var riskAmount = StopDistance(pos.EntryPrice, pos.EntryAtr);
        var rewardAmount = riskAmount * ratio;

        return pos.Direction > 0
            ? pos.EntryPrice + rewardAmount
            : pos.EntryPrice - rewardAmount;
    }

    /// <summary>Realised equity plus the open position valued at this bar's close.</summary>
    private double MarkedEquity(Bar bar) => _currentPosition is { } pos
        ? _equity + ((bar.Close - pos.EntryPrice) * pos.Quantity * pos.Direction)
        : _equity;

    private static double RuleStopPrice(Position pos, StopLoss stop)
    {
        var value = (double)stop.Value;
        var anchor = stop.IsTrailing ? (pos.Direction > 0 ? pos.TrailHigh : pos.TrailLow) : pos.EntryPrice;
        return stop.IsPercent
            ? anchor * (1 - (pos.Direction * value / 100))
            : anchor - (pos.Direction * value);
    }

    /// <summary>The quantity a rule's own sizing asks for, read the way the broker engine reads it.</summary>
    private double RuleSize(PositionSize size, StopLoss? stop, double price)
    {
        if (price <= 0) return 0;
        var value = (double)size.Value;
        switch (size.Method)
        {
            case TradingPositionSizing.Fixed:
                return value;
            case TradingPositionSizing.PercentOfEquity:
                return Math.Floor(_equity * value / 100 / price);
            case TradingPositionSizing.RiskBased:
                if (stop is null) return value;
                var perShare = stop.IsPercent ? price * (double)stop.Value / 100 : (double)stop.Value;
                return perShare > 0 ? Math.Floor(value / perShare) : value;
            case TradingPositionSizing.AllIn:
                return Math.Floor(_equity / price);
            default:
                return value;
        }
    }

    private bool IsDailyLimitReached(Bar bar)
    {
        var equity = MarkedEquity(bar);
        if (_riskManagement.DailyLossLimitPercent.HasValue)
        {
            var dailyLoss = (_dailyStartEquity - equity) / _dailyStartEquity * 100;
            if (dailyLoss >= _riskManagement.DailyLossLimitPercent.Value)
            {
                return true;
            }
        }

        if (_riskManagement.DailyProfitTargetPercent.HasValue)
        {
            var dailyProfit = (equity - _dailyStartEquity) / _dailyStartEquity * 100;
            if (dailyProfit >= _riskManagement.DailyProfitTargetPercent.Value)
            {
                return true;
            }
        }

        return false;
    }

    private double CalculatePositionSize(double price)
    {
        if (price <= 0)
        {
            return 0;
        }

        return _positionSizing.Method switch
        {
            PositionSizingMethod.FixedUnits => _positionSizing.FixedUnits ?? 100,

            PositionSizingMethod.FixedDollar => Math.Floor((_positionSizing.FixedDollarAmount ?? 10000) / price),

            PositionSizingMethod.PercentOfEquity => Math.Floor(_equity * (_positionSizing.EquityPercent ?? 10) / 100 / price),

            PositionSizingMethod.RiskPercent => CalculateRiskBasedSize(price),

            PositionSizingMethod.Kelly => CalculateKellySize(price),

            _ => _positionSizing.FixedUnits ?? 100
        };
    }

    private double CalculateRiskBasedSize(double price)
    {
        var riskPercent = _positionSizing.EquityPercent ?? 2;
        var riskAmount = _equity * (riskPercent / 100);
        var stopAmount = StopDistance(price, _atr);

        if (!(stopAmount > 0))
        {
            return 0;
        }

        return Math.Floor(riskAmount / stopAmount);
    }

    private double CalculateKellySize(double price)
    {
        // Calculate Kelly fraction based on historical win rate and avg win/loss
        if (_trades.Count < 10)
        {
            // Not enough data, use fixed sizing
            return Math.Floor(_equity * 0.02 / price);
        }

        var wins = _trades.Count(t => t.NetPnL > 0);
        var losses = _trades.Count(t => t.NetPnL < 0);
        var winRate = (double)wins / _trades.Count;
        var avgWin = _trades.Where(t => t.NetPnL > 0).Select(t => t.NetPnL).DefaultIfEmpty(0).Average();
        var avgLoss = Math.Abs(_trades.Where(t => t.NetPnL < 0).Select(t => t.NetPnL).DefaultIfEmpty(0).Average());

        if (avgLoss <= 0)
        {
            return 0;
        }

        var kellyFraction = winRate - ((1 - winRate) / (avgWin / avgLoss));
        kellyFraction = Math.Max(0, Math.Min(kellyFraction, 1));
        kellyFraction *= _positionSizing.KellyFraction ?? 0.5; // Apply fractional Kelly

        var investAmount = _equity * kellyFraction;
        return Math.Floor(investAmount / price);
    }

    private double CalculateFees(double tradeValue)
    {
        return (_options.FeeModel ?? FeeModel.None) switch
        {
            FeeModel.Fixed => _options.FixedFee ?? 0,
            FeeModel.Percent => tradeValue * (_options.PercentFee ?? 0) / 100,
            _ => 0
        };
    }

    private double CalculateSlippage(double price, int direction)
    {
        var slippageAmount = (_options.SlippageModel ?? SlippageModel.None) switch
        {
            SlippageModel.FixedTicks => (_options.SlippageTicks ?? 0) * 0.01, // Assume 1 tick = $0.01
            SlippageModel.Percent => price * (_options.SlippagePercent ?? 0) / 100,
            _ => 0
        };

        // Slippage is adverse: buy at higher price, sell at lower price
        return slippageAmount * direction;
    }

    private void UpdateEquityCurve(Bar bar)
    {
        // Calculate unrealized P&L if in a position
        var unrealizedPnL = 0.0;
        if (_currentPosition is not null)
        {
            unrealizedPnL = (bar.Close - _currentPosition.EntryPrice) * _currentPosition.Quantity * _currentPosition.Direction;
        }

        var totalEquity = _equity + unrealizedPnL;
        _lastMarkedEquity = totalEquity;

        // Update peak and drawdown
        if (totalEquity > _peakEquity)
        {
            _peakEquity = totalEquity;
            _drawdownStart = bar.Time;
        }

        var drawdown = _peakEquity - totalEquity;
        var drawdownPercent = _peakEquity > 0 ? drawdown / _peakEquity * 100 : 0;

        // Each measured on its own: the deepest fall in percent need not be the largest in dollars, nor the
        // longest. Tracking all three from the largest dollar fall reported 10% after an earlier 20% decline.
        _maxDrawdown = Math.Max(_maxDrawdown, drawdown);
        _maxDrawdownPercent = Math.Max(_maxDrawdownPercent, drawdownPercent);
        if (drawdown > 0)
            _maxDrawdownDays = Math.Max(_maxDrawdownDays, (bar.Time - _drawdownStart).Days);

        _equityCurve.Add(new EquityPoint(bar.Time, totalEquity, drawdown, drawdownPercent));
    }

    private BacktestResults CalculateResults(DateTime startDate, DateTime endDate)
    {
        var initialCapital = _options.InitialCapital ?? 100_000;
        var totalDays = Math.Max(1, (endDate - startDate).TotalDays);
        var years = totalDays / 365.25;

        // What the account is worth now: an open position counts at the last close, as it does on the curve.
        var finalEquity = _equityCurve.Count > 0 ? _equityCurve[_equityCurve.Count - 1].Equity : _equity;

        var winningTrades = _trades.Where(t => t.NetPnL > 0).ToList();
        var losingTrades = _trades.Where(t => t.NetPnL < 0).ToList();

        var grossProfit = winningTrades.Sum(t => t.NetPnL);
        var grossLoss = Math.Abs(losingTrades.Sum(t => t.NetPnL));

        var avgWin = winningTrades.Count > 0 ? winningTrades.Average(t => t.NetPnL) : 0;
        var avgLoss = losingTrades.Count > 0 ? Math.Abs(losingTrades.Average(t => t.NetPnL)) : 0;

        var profitFactor = grossLoss > 0 ? grossProfit / grossLoss : grossProfit > 0 ? double.PositiveInfinity : 0;
        var expectancy = _trades.Count > 0 ? _trades.Average(t => t.NetPnL) : 0;

        // Calculate Sharpe and Sortino ratios
        var returns = CalculateDailyReturns();
        var sharpeRatio = CalculateSharpeRatio(returns);
        var sortinoRatio = CalculateSortinoRatio(returns);

        // Calculate streaks
        var (longestWinStreak, longestLoseStreak) = CalculateStreaks();

        // Calculate CAGR
        // An account at or below zero has lost everything; a fractional power of a negative ratio is NaN.
        var cagr = years <= 0 ? 0
            : finalEquity <= 0 ? -100
            : (Math.Pow(finalEquity / initialCapital, 1 / years) - 1) * 100;

        // Annualized return
        var annualizedReturn = years > 0 ? ((finalEquity / initialCapital - 1) / years) * 100 : 0;

        // Calmar ratio
        var calmarRatio = _maxDrawdownPercent > 0 ? annualizedReturn / _maxDrawdownPercent : 0;

        return new BacktestResults
        {
            StartDate = startDate,
            EndDate = endDate,
            InitialCapital = initialCapital,
            FinalCapital = finalEquity,
            AnnualizedReturnPercent = annualizedReturn,
            TotalTrades = _trades.Count,
            WinningTrades = winningTrades.Count,
            LosingTrades = losingTrades.Count,
            AverageWin = avgWin,
            AverageLoss = avgLoss,
            ProfitFactor = profitFactor,
            Expectancy = expectancy,
            MaxDrawdown = _maxDrawdown,
            MaxDrawdownPercent = _maxDrawdownPercent,
            MaxDrawdownDurationDays = _maxDrawdownDays,
            SharpeRatio = sharpeRatio,
            SortinoRatio = sortinoRatio,
            CalmarRatio = calmarRatio,
            TotalFees = _totalFees,
            TotalSlippage = _totalSlippage,
            LongestWinningStreak = longestWinStreak,
            LongestLosingStreak = longestLoseStreak,
            LargestWin = winningTrades.Count > 0 ? winningTrades.Max(t => t.NetPnL) : 0,
            LargestLoss = losingTrades.Count > 0 ? Math.Abs(losingTrades.Min(t => t.NetPnL)) : 0,
            AverageTradeDurationBars = _trades.Count > 0 ? _trades.Average(t => t.DurationBars) : 0,
            EquityCurve = _options.IncludeEquityCurve ? _equityCurve.ToArray() : Array.Empty<EquityPoint>(),
            Trades = _options.IncludeTradeDetails ? _trades.ToArray() : Array.Empty<TradeRecord>(),
            MonthlyReturns = CalculateMonthlyReturns(initialCapital),
            Cagr = cagr
        };
    }

    /// <summary>
    /// The change in marked equity over each calendar month, in dollars: an open position's gain counts in the
    /// month it happened, not all in the month it closed. The months sum to the net profit.
    /// </summary>
    private Dictionary<string, double> CalculateMonthlyReturns(double initialCapital)
    {
        var months = new Dictionary<string, double>();
        var monthStart = initialCapital;
        for (var i = 0; i < _equityCurve.Count; i++)
        {
            var point = _equityCurve[i];
            var isMonthEnd = i == _equityCurve.Count - 1
                || _equityCurve[i + 1].Date.Year != point.Date.Year
                || _equityCurve[i + 1].Date.Month != point.Date.Month;
            if (!isMonthEnd) continue;
            months[point.Date.ToString("yyyy-MM", System.Globalization.CultureInfo.InvariantCulture)] =
                point.Equity - monthStart;
            monthStart = point.Equity;
        }

        return months;
    }

    /// <summary>
    /// How many of the curve's bars make a year: the bars per year the curve actually spans, so a ratio over
    /// hourly bars is not annualised as if each bar were a trading day. 252 when the curve spans no time.
    /// </summary>
    private double PeriodsPerYear(int returns)
    {
        if (_equityCurve.Count < 2) return 252;
        var years = (_equityCurve[_equityCurve.Count - 1].Date - _equityCurve[0].Date).TotalDays / 365.25;
        return years > 0 ? returns / years : 252;
    }

    private List<double> CalculateDailyReturns()
    {
        var returns = new List<double>();
        if (_equityCurve.Count < 2)
        {
            return returns;
        }

        for (var i = 1; i < _equityCurve.Count; i++)
        {
            var prev = _equityCurve[i - 1].Equity;
            var curr = _equityCurve[i].Equity;
            if (prev > 0)
            {
                returns.Add((curr - prev) / prev);
            }
        }

        return returns;
    }

    private double CalculateSharpeRatio(List<double> returns)
    {
        if (returns.Count < 2)
        {
            return 0;
        }

        var avgReturn = returns.Average();
        var stdDev = CalculateStdDev(returns, avgReturn);
        if (stdDev <= 0)
        {
            return 0;
        }

        return avgReturn / stdDev * Math.Sqrt(PeriodsPerYear(returns.Count));
    }

    private double CalculateSortinoRatio(List<double> returns)
    {
        if (returns.Count < 2)
        {
            return 0;
        }

        var avgReturn = returns.Average();
        if (!returns.Exists(r => r < 0))
        {
            return avgReturn > 0 ? double.PositiveInfinity : 0;
        }

        // Downside deviation against a zero target over every observation, as Sortino defines it: the root mean
        // square of the shortfalls, the gains counting as zero. Dividing by the losing count less one made a
        // single loss a zero deviation and the ratio zero.
        var downsideDev = Math.Sqrt(returns.Sum(r => r < 0 ? r * r : 0) / returns.Count);
        return avgReturn / downsideDev * Math.Sqrt(PeriodsPerYear(returns.Count));
    }

    private static double CalculateStdDev(List<double> values, double mean)
    {
        if (values.Count < 2)
        {
            return 0;
        }

        var sumSquares = values.Sum(v => (v - mean) * (v - mean));
        return Math.Sqrt(sumSquares / (values.Count - 1));
    }

    private (int winStreak, int loseStreak) CalculateStreaks()
    {
        var maxWinStreak = 0;
        var maxLoseStreak = 0;
        var currentWinStreak = 0;
        var currentLoseStreak = 0;

        foreach (var trade in _trades)
        {
            if (trade.NetPnL > 0)
            {
                currentWinStreak++;
                currentLoseStreak = 0;
                maxWinStreak = Math.Max(maxWinStreak, currentWinStreak);
            }
            else if (trade.NetPnL < 0)
            {
                currentLoseStreak++;
                currentWinStreak = 0;
                maxLoseStreak = Math.Max(maxLoseStreak, currentLoseStreak);
            }
        }

        return (maxWinStreak, maxLoseStreak);
    }

    private BacktestResults CreateEmptyResults(DateTime startDate, DateTime endDate)
    {
        var initialCapital = _options.InitialCapital ?? 100_000;
        return new BacktestResults
        {
            StartDate = startDate,
            EndDate = endDate,
            InitialCapital = initialCapital,
            FinalCapital = initialCapital,
            AnnualizedReturnPercent = 0,
            TotalTrades = 0,
            WinningTrades = 0,
            LosingTrades = 0,
            AverageWin = 0,
            AverageLoss = 0,
            ProfitFactor = 0,
            Expectancy = 0,
            MaxDrawdown = 0,
            MaxDrawdownPercent = 0,
            MaxDrawdownDurationDays = 0,
            SharpeRatio = 0,
            SortinoRatio = 0,
            CalmarRatio = 0,
            TotalFees = 0,
            TotalSlippage = 0,
            LongestWinningStreak = 0,
            LongestLosingStreak = 0,
            LargestWin = 0,
            LargestLoss = 0,
            AverageTradeDurationBars = 0,
            EquityCurve = Array.Empty<EquityPoint>(),
            Trades = Array.Empty<TradeRecord>(),
            MonthlyReturns = new Dictionary<string, double>(),
            Cagr = 0
        };
    }

    /// <summary>
    /// Internal position tracking.
    /// </summary>
    private sealed class Position
    {
        public DateTime EntryTime { get; set; }
        public double EntryPrice { get; set; }
        public int EntryBar { get; set; }
        public int Direction { get; set; }
        public double Quantity { get; set; }
        public double EntryFees { get; set; }
        public double EntrySlippage { get; set; }
        public string? EntrySignal { get; set; }
        public double HighestPrice { get; set; }
        public double LowestPrice { get; set; }
        /// <summary>The highest high through the previous bar: what a trailing stop is measured from.</summary>
        public double TrailHigh { get; set; }
        /// <summary>The lowest low through the previous bar.</summary>
        public double TrailLow { get; set; }
        public StopLoss? RuleStop { get; set; }
        public TakeProfit? RuleTarget { get; set; }
        public double EntryAtr { get; set; }
    }
}
