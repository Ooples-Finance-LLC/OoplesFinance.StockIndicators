using OoplesFinance.StockIndicators.Builder.Backtest;
using OoplesFinance.StockIndicators.Builder.Catalogs;
using OoplesFinance.StockIndicators.Builder.Notifications;
using OoplesFinance.StockIndicators.Builder.Trading;
using OoplesFinance.StockIndicators.Indicators;

namespace OoplesFinance.StockIndicators.Builder.Signals;

/// <summary>What a builder configured downstream of its indicators: signals and what acts on them.</summary>
internal sealed class SignalPlan
{
    internal SignalPlan(IReadOnlyList<ISignal> signals, NotificationCatalog notifications, AutoTradingCatalog trading,
        BacktestOptions? backtest)
    {
        // The same signal configured twice is one node: two states would fire it twice on every bar, and each
        // firing sends every order matched to it.
        var distinct = new List<ISignal>(signals.Count);
        foreach (var signal in signals)
            if (!distinct.Exists(seen => ReferenceEquals(seen, signal)))
                distinct.Add(signal);
        Signals = distinct.ToArray();
        foreach (var signal in Signals)
            SignalInputs.RequireCausal(signal);
        Channels = notifications.Build();
        Routes = notifications.BuildRoutes();
        Trading = trading.Build();
        Backtest = backtest;
    }

    internal ISignal[] Signals { get; }

    internal IReadOnlyList<INotificationChannel> Channels { get; }

    internal IReadOnlyList<NotificationRoute> Routes { get; }

    internal AutoTradingConfiguration Trading { get; }

    internal BacktestOptions? Backtest { get; }
}

/// <summary>Sends a fired signal to every channel, route, adapter and broker rule that asked for it.</summary>
internal sealed class SignalDispatcher : IDisposable
{
    private readonly SignalPlan _plan;
    private readonly TradeExecutionEngine? _engine;
    private readonly bool _trades;

    private int _disposed;

    internal SignalDispatcher(SignalPlan plan)
    {
        _plan = plan;

        // A backtest fills the rules against its own bars. Sending what it fires to a broker or an adapter as
        // well would place real orders for simulated history - the last bar of a backtest included.
        _trades = plan.Backtest is null;
        if (_trades && plan.Trading.Broker is { } broker && plan.Trading.ExtendedRules.Count > 0)
            _engine = new TradeExecutionEngine(broker, plan.Trading.Settings, plan.Trading.ExtendedRules);

        foreach (var socket in BuilderSockets(plan)) socket.Acquire();
    }

    // The connections the builder opened. One builder's channel is shared by every run built from it.
    private static IEnumerable<WebSocketNotificationChannel> BuilderSockets(SignalPlan plan) =>
        plan.Channels.Concat(plan.Routes.SelectMany(route => route.Channels))
            .OfType<WebSocketNotificationChannel>()
            .Where(socket => socket.CreatedByBuilder)
            .Distinct();

    /// <summary>Notifies every channel and, unless this is a backtest, places every matching order.</summary>
    /// <param name="fired">What fired.</param>
    /// <param name="close">The close of the bar it fired on: the price of the run's own instrument.</param>
    /// <param name="cancellationToken">Cancels the dispatch.</param>
    internal async Task DispatchAsync(SignalEvent fired, double close, CancellationToken cancellationToken)
    {
        var notification = new NotificationEvent(fired.Signal, fired.Name, fired.Value, fired.Time)
        {
            SignalId = Array.FindIndex(_plan.Signals, signal => ReferenceEquals(signal, fired.Signal)) + 1
        };

        foreach (var channel in _plan.Channels)
            await SendAsync(channel, notification, fired, cancellationToken).ConfigureAwait(false);

        foreach (var route in _plan.Routes)
        {
            if (!route.Matches(notification)) continue;
            foreach (var channel in route.Channels)
                await SendAsync(channel, notification, fired, cancellationToken).ConfigureAwait(false);
        }

        if (!_trades) return;

        // A caller who cancelled while a channel was sending gets no orders placed after it.
        cancellationToken.ThrowIfCancellationRequested();

        var settings = _plan.Trading.Settings;
        foreach (var rule in _plan.Trading.Rules)
        {
            if (!ReferenceEquals(rule.Signal, fired.Signal)) continue;

            // The broker engine refuses on these two settings; an adapter is the same order by another route.
            if (settings.EmergencyStop)
            {
                fired.AddDispatchFailure(new InvalidOperationException(
                    "Emergency stop is set, so the order for " + fired.Name + " was not sent."));
                continue;
            }

            if (settings.RequireConfirmation)
            {
                fired.AddDispatchFailure(new InvalidOperationException(ConfirmationRequired(fired.Name)));
                continue;
            }

            try
            {
                rule.Adapter.Execute(new TradeRequest(fired.Signal, rule.Action, fired.Time));
            }
#pragma warning disable CA1031 // Not swallowed: kept on the event for the caller, so one adapter cannot stop the run.
            catch (Exception failure) when (!CancelledBy(failure, cancellationToken))
#pragma warning restore CA1031
            {
                fired.AddDispatchFailure(failure);
            }
        }

        if (_engine is null) return;
        try
        {
            var price = double.IsNaN(close) || double.IsInfinity(close) || close <= 0 ? (decimal?)null : (decimal)close;
            var result = await _engine.ProcessNotificationAsync(notification, price, cancellationToken).ConfigureAwait(false);
            if (result.BlockedReason is { } reason)
                fired.AddDispatchFailure(new InvalidOperationException(reason));
            else if (!result.Success && !result.IsNoMatch)
                fired.AddDispatchFailure(new InvalidOperationException(
                    "The broker did not fill the order for " + fired.Name + "."));
        }
#pragma warning disable CA1031 // Not swallowed: kept on the event for the caller, so one broker cannot stop the run.
        catch (Exception failure) when (!CancelledBy(failure, cancellationToken))
#pragma warning restore CA1031
        {
            fired.AddDispatchFailure(failure);
        }
    }

    private static async Task SendAsync(INotificationChannel channel, NotificationEvent notification, SignalEvent fired,
        CancellationToken cancellationToken)
    {
        try
        {
            // A built-in channel reports a failed delivery here; its public NotifyAsync only prints it.
            if (channel is IReportingNotificationChannel reporting)
                await reporting.DeliverAsync(notification, cancellationToken).ConfigureAwait(false);
            else
                await channel.NotifyAsync(notification, cancellationToken).ConfigureAwait(false);
        }
#pragma warning disable CA1031 // Not swallowed: kept on the event for the caller, so one channel cannot stop the run.
        catch (Exception failure) when (!CancelledBy(failure, cancellationToken))
#pragma warning restore CA1031
        {
            fired.AddDispatchFailure(failure);
        }
    }

    /// <summary>
    /// Whether <paramref name="failure"/> is the caller's own cancellation, which ends the run. A channel's or a
    /// broker's own timeout is a cancellation too, but the caller asked for nothing: it is that send's failure.
    /// </summary>
    private static bool CancelledBy(Exception failure, CancellationToken cancellationToken) =>
        failure is OperationCanceledException && cancellationToken.IsCancellationRequested;

    public void Dispose()
    {
        _engine?.Dispose();

        // Release the connections the builder opened; the last run using one closes it, so ending one run no
        // longer pulls the socket from under another still sending on it. A channel the caller passed in is theirs.
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        foreach (var socket in BuilderSockets(_plan)) socket.Release();
    }

    /// <summary>Why an order was not sent when the settings ask for a confirmation nothing here can give.</summary>
    internal static string ConfirmationRequired(string signalName) =>
        "Trading requires confirmation, which an automatic run cannot give, so the order for " + signalName
        + " was not sent.";
}

/// <summary>
/// The signal node over an indicators' run: evaluates every configured signal on each warmed-up bar, and
/// drives notifications, auto-trading and the backtest from what fires.
/// </summary>
/// <remarks>
/// <para>
/// Signals see exactly the bars a live run publishes - the warmed-up ones - whichever source the run is
/// over, so history fires where live would have. A finite run is evaluated in full before it is handed back;
/// a live one is evaluated bar by bar as it is enumerated, and a bar's dispatch completes before the bar is
/// handed to the caller, which is the backpressure the enumeration already gives.
/// </para>
/// </remarks>
internal sealed class SignalRun : IIndicatorRun
{
    private static readonly SignalEvent[] None = Array.Empty<SignalEvent>();

    private readonly IIndicatorRun _inner;
    private readonly SignalPlan _plan;
    private readonly ISignalState[] _states;
    private readonly (IIndicatorOutput Input, IIndicatorOutput Flag)[][] _presence;

    /// <summary>The indicators' run the signal node sits over.</summary>
    internal IIndicatorRun Inner => _inner;
    private readonly bool[] _holding;
    private readonly List<SignalEvent> _events = new();
    private readonly Dictionary<int, SignalEvent[]> _byBar = new();
    private readonly SignalBacktestEngine? _backtest;
    private readonly SignalDispatcher _dispatcher;
    private readonly bool _finite;
    private readonly bool _publishBeforeWarmup;
    private readonly object _gate = new();
    private SignalEvent[] _latestFired = None;
    private int _latestIndex = -1;
    private IBarSnapshot? _latestBar;
    private IReadOnlyList<SignalEvent>? _eventsView;
    private int _liveEnumerators;

    private SignalRun(IIndicatorRun inner, SignalPlan plan, bool publishBeforeWarmup)
    {
        _inner = inner;
        _plan = plan;
        _publishBeforeWarmup = publishBeforeWarmup;
        _finite = inner.IsComplete;
        _states = plan.Signals.Select(signal => signal.CreateState()).ToArray();
        _presence = plan.Signals.Select(SignalInputs.PresenceFlags).ToArray();
        _holding = new bool[_states.Length];
        if (plan.Backtest is { } options)
            _backtest = new SignalBacktestEngine(options, plan.Trading);

        // A live run computed its warm-up bars without publishing them. The signals still remember them, so
        // a cross on the first published bar is measured against the last warm-up bar, and a level that held
        // through warm-up has not just become true.
        if (inner is LiveIndicatorRun live)
            foreach (var bar in live.TakeWarmupSnapshots())
                Prime(bar);

        // Last: the dispatcher acquires shared WebSocket channels, and nothing after it can throw, so a failed
        // backtest setup or warm-up evaluation above never leaves a channel acquired with no run to release it.
        _dispatcher = new SignalDispatcher(plan);
    }

    /// <summary>Evaluates every signal on a bar without firing anything.</summary>
    private void Prime(IBarSnapshot bar)
    {
        for (var i = 0; i < _states.Length; i++)
            _holding[i] = Holds(i, bar, out _);
    }

    /// <summary>
    /// Whether signal <paramref name="i"/> holds on this bar. A series whose presence flag reads zero is not
    /// defined on this bar: its value there is a placeholder, and an <c>IsBelow(30)</c> would fire on it. The
    /// signal still evaluates, with that series reading NaN: a leaf on it does not hold and keeps its memory
    /// (a cross bridges the gap), while the other children of an <c>Any</c> or <c>AtLeast</c> still count, and
    /// every child's memory stays current. Skipping the whole signal suppressed those composites and froze
    /// their crosses on the previous defined bar.
    /// </summary>
    private bool Holds(int i, IBarSnapshot bar, out double value)
    {
        var flags = _presence[i];
        HashSet<IIndicatorOutput>? undefined = null;
        for (var f = 0; f < flags.Length; f++)
        {
            if (!(bar[flags[f].Flag] != 0))
                (undefined ??= new HashSet<IIndicatorOutput>(ReferenceComparer.Instance)).Add(flags[f].Input);
        }

        return _states[i].Evaluate(undefined is null ? bar : new UndefinedInputs(bar, undefined), out value);
    }

    /// <summary>A bar on which some inputs read NaN because their presence flags say they are not defined.</summary>
    private sealed class UndefinedInputs(IBarSnapshot bar, HashSet<IIndicatorOutput> undefined) : IBarSnapshot
    {
        public Bar Bar => bar.Bar;

        public double this[IIndicator indicator] =>
            indicator is IIndicatorOutput output && undefined.Contains(output) ? double.NaN : bar[indicator];

        public double this[IIndicatorOutput output] => undefined.Contains(output) ? double.NaN : bar[output];

        public int Index => bar.Index;

        public bool this[ISignal signal] => bar[signal];

        public IReadOnlyList<SignalEvent> Signals => bar.Signals;

        public bool IsWarmedUp => bar.IsWarmedUp;
    }

    private sealed class ReferenceComparer : IEqualityComparer<IIndicatorOutput>
    {
        internal static readonly ReferenceComparer Instance = new();

        public bool Equals(IIndicatorOutput? x, IIndicatorOutput? y) => ReferenceEquals(x, y);

        public int GetHashCode(IIndicatorOutput obj) => System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(obj);
    }

    /// <param name="inner">The indicators' run.</param>
    /// <param name="plan">The signals and what acts on them.</param>
    /// <param name="publishBeforeWarmup">Whether the caller asked to see a live run's bars before they are
    /// warmed up. The inner run may publish them anyway, for the backtest; they are not passed on unless so.</param>
    /// <param name="cancellationToken">Cancels the build.</param>
    internal static async Task<IIndicatorRun> CreateAsync(IIndicatorRun inner, SignalPlan plan,
        bool publishBeforeWarmup, CancellationToken cancellationToken)
    {
        var run = new SignalRun(inner, plan, publishBeforeWarmup);
        try
        {
            if (run._finite) await run.EvaluateHistoryAsync(cancellationToken).ConfigureAwait(false);
            return run;
        }
        catch
        {
            run._dispatcher.Dispose();
            throw;
        }
    }

    /// <summary>Evaluates every bar of a finite run, then dispatches what fired on the last one.</summary>
    private async Task EvaluateHistoryAsync(CancellationToken cancellationToken)
    {
        var lastClose = double.NaN;
        await foreach (var bar in _inner.WithCancellation(cancellationToken).ConfigureAwait(false))
        {
            Advance(bar);
            lastClose = bar.Bar.Close;
        }

        _backtest?.Finish();

        // The last bar is the present of a history; anything earlier is the past, and is not sent anywhere.
        if (_byBar.TryGetValue(_inner.BarCount - 1, out var present))
            foreach (var fired in present)
                await _dispatcher.DispatchAsync(fired, lastClose, cancellationToken).ConfigureAwait(false);
    }

    private SignalEvent[] Advance(IBarSnapshot bar)
    {
        lock (_gate) return AdvanceLocked(bar);
    }

    private SignalEvent[] AdvanceLocked(IBarSnapshot bar)
    {
        // A bar computed over too little history evaluates no signal, but it is still a bar the backtest holds
        // a position through and dates its results from - live as well as in history, which is why a live run
        // with a backtest hands these bars over.
        if (!bar.IsWarmedUp)
        {
            _backtest?.OnBar(bar.Bar, bar.Index, None);
            _latestFired = None;
            _latestIndex = bar.Index;
            _latestBar = bar;
            return None;
        }

        List<SignalEvent>? fired = null;
        for (var i = 0; i < _states.Length; i++)
        {
            var holds = Holds(i, bar, out var value);
            if (holds && !_holding[i])
                (fired ??= new List<SignalEvent>()).Add(new SignalEvent(_plan.Signals[i], bar.Index, bar.Bar.Time, value));
            _holding[i] = holds;
        }

        var events = fired is null ? None : fired.ToArray();
        if (events.Length > 0)
        {
            _events.AddRange(events);
            _eventsView = null;

            // Only a history looks events up by bar; a live run answers from the latest bar alone.
            if (_finite) _byBar[bar.Index] = events;
        }

        _backtest?.OnBar(bar.Bar, bar.Index, events);
        _latestFired = events;
        _latestIndex = bar.Index;
        _latestBar = bar;
        return events;
    }

    /// <inheritdoc/>
    public ReadOnlySpan<double> this[IIndicator indicator] => _inner[indicator];

    /// <inheritdoc/>
    public ReadOnlySpan<double> this[IIndicatorOutput output] => _inner[output];

    /// <inheritdoc/>
    public int BarCount => _inner.BarCount;

    /// <inheritdoc/>
    public bool IsComplete => _inner.IsComplete;

    /// <inheritdoc/>
    public IBarSnapshot Latest
    {
        get
        {
            // A live run's inner run moves to a bar before this node has evaluated it; answering from the inner
            // latest bar then reported that bar with no signals even when some fired on it. The bar this node
            // last evaluated and its events are read together, under the lock that writes them.
            if (!_finite)
            {
                lock (_gate)
                {
                    if (_latestBar is { } evaluated) return Wrap(evaluated, _latestFired);
                }
            }

            var latest = _inner.Latest;
            return Wrap(latest, EventsAt(latest.Index));
        }
    }

    /// <inheritdoc/>
    /// <remarks>A snapshot: a live run's later events are not added to a list already handed out.</remarks>
    public IReadOnlyList<SignalEvent> Signals
    {
        get
        {
            lock (_gate) return _eventsView ??= _events.ToArray();
        }
    }

    /// <inheritdoc/>
    public BacktestResults Backtest
    {
        get
        {
            if (_backtest is null) throw NoSignals.NoBacktest();
            lock (_gate) return _backtest.Results();
        }
    }

    /// <inheritdoc/>
    public async IAsyncEnumerator<IBarSnapshot> GetAsyncEnumerator(CancellationToken cancellationToken = default)
    {
        if (_finite)
        {
            // Already evaluated: replay the bars with what fired on each.
            await foreach (var bar in _inner.WithCancellation(cancellationToken).ConfigureAwait(false))
                yield return Wrap(bar, EventsAt(bar.Index));
            yield break;
        }

        // Every bar advances the one set of signal states and the one backtest, so two enumerations at once
        // would each see half the bars and fire on a mixture of both.
        if (Interlocked.CompareExchange(ref _liveEnumerators, 1, 0) != 0)
            throw new InvalidOperationException(
                "This live run is already being enumerated. Enumerate it once and share the bars it yields.");
        try
        {
            await foreach (var bar in _inner.WithCancellation(cancellationToken).ConfigureAwait(false))
            {
                var fired = Advance(bar);
                if (!bar.IsWarmedUp && !_publishBeforeWarmup) continue;
                foreach (var signal in fired)
                    await _dispatcher.DispatchAsync(signal, bar.Bar.Close, cancellationToken).ConfigureAwait(false);
                yield return Wrap(bar, fired);
            }

            if (_inner.IsComplete)
                lock (_gate) _backtest?.Finish();
        }
        finally
        {
            Volatile.Write(ref _liveEnumerators, 0);
        }
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        _dispatcher.Dispose();
        _inner.Dispose();
    }

    private IReadOnlyList<SignalEvent> EventsAt(int index)
    {
        if (!_finite)
            lock (_gate) return index == _latestIndex ? _latestFired : None;
        return _byBar.TryGetValue(index, out var events) ? events : None;
    }

    private IBarSnapshot Wrap(IBarSnapshot bar, IReadOnlyList<SignalEvent> fired) => new SignalBarSnapshot(bar, fired, _plan.Signals);

    private sealed class SignalBarSnapshot(IBarSnapshot inner, IReadOnlyList<SignalEvent> fired, ISignal[] configured)
        : IBarSnapshot
    {
        public Bar Bar => inner.Bar;

        public double this[IIndicator indicator] => inner[indicator];

        public double this[IIndicatorOutput output] => inner[output];

        public bool this[ISignal signal]
        {
            get
            {
                if (signal is null) throw new ArgumentNullException(nameof(signal));
                // By reference, as firing is matched: an ISignal with value equality is not another's alias.
                if (!Array.Exists(configured, candidate => ReferenceEquals(candidate, signal)))
                    throw NoSignals.NotConfigured();
                for (var i = 0; i < fired.Count; i++)
                    if (ReferenceEquals(fired[i].Signal, signal)) return true;
                return false;
            }
        }

        public IReadOnlyList<SignalEvent> Signals => fired;

        public int Index => inner.Index;

        public bool IsWarmedUp => inner.IsWarmedUp;
    }
}

/// <summary>What a signal may read, and which of what it reads says whether a value is defined.</summary>
internal static class SignalInputs
{
    /// <summary>
    /// Refuses a signal that reads, directly or through a chain, an indicator whose value on a bar depends on
    /// later bars.
    /// </summary>
    /// <remarks>
    /// Such an indicator - a retrospective fractal confirmed by the bars after it, a regression refitted to the
    /// whole input, a zig-zag that redraws its last leg - is only known once those bars exist. A backtest that
    /// fires on it trades on information nobody had at the time, and a live run cannot compute it at all.
    /// </remarks>
    /// <exception cref="NotSupportedException">The signal reads such an indicator.</exception>
    internal static void RequireCausal(ISignal signal)
    {
        if (signal is null) throw new ArgumentNullException(nameof(signal));
        var seen = new List<IIndicator>();
        var pending = new Stack<IIndicator>(signal.Inputs.Select(input => input.Indicator));
        while (pending.Count > 0)
        {
            var indicator = pending.Pop();
            if (seen.Exists(other => ReferenceEquals(other, indicator))) continue;
            seen.Add(indicator);
            if (LooksAhead(indicator))
                throw new NotSupportedException(
                    signal.Name + " reads " + indicator.GetType().Name + ", whose value on a bar depends on later "
                    + "bars. A signal on it would act on information that did not exist yet.");

            if (indicator.Source is { } source) pending.Push(source);
            foreach (var component in indicator.Components) pending.Push(component);
        }
    }

    private static bool LooksAhead(IIndicator indicator) =>
        indicator is IHistoricalIndicator
        || indicator is IBuiltInIndicator { BatchName: Enums.IndicatorName.ZigZag };

    /// <summary>
    /// The presence flags that say whether each series the signal reads is defined on a bar: the indicator's
    /// <c>Is{Output}Defined</c> or <c>{Output}IsDefined</c> output for that series, the one its
    /// <c>IsDefined(output)</c> method names, or else its <c>IsDefined</c> output.
    /// </summary>
    internal static (IIndicatorOutput Input, IIndicatorOutput Flag)[] PresenceFlags(ISignal signal)
    {
        var flags = new List<(IIndicatorOutput Input, IIndicatorOutput Flag)>();
        foreach (var input in signal.Inputs)
        {
            var indicator = input.Indicator;
            var properties = indicator.GetType().GetProperties(
                System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance);
            var named = properties.FirstOrDefault(property =>
                typeof(IIndicatorOutput).IsAssignableFrom(property.PropertyType)
                && property.GetIndexParameters().Length == 0
                && ReferenceEquals(property.GetValue(indicator), input))?.Name;
            if (named is not null && named.EndsWith("Defined", StringComparison.Ordinal))
                continue;

            var flag = (named is null ? null : Flag(properties, indicator, "Is" + named + "Defined")
                    ?? Flag(properties, indicator, named + "IsDefined"))
                ?? FlagFor(indicator, input)
                ?? Flag(properties, indicator, "IsDefined");
            if (flag is not null && !ReferenceEquals(flag, input))
                flags.Add((input, flag));
        }

        return flags.ToArray();
    }

    private static IIndicatorOutput? FlagFor(IIndicator indicator, IIndicatorOutput input)
    {
        var method = indicator.GetType().GetMethod("IsDefined", new[] { typeof(IIndicatorOutput) });
        if (method is null || !typeof(IIndicatorOutput).IsAssignableFrom(method.ReturnType)) return null;
        try
        {
            return method.Invoke(indicator, new object[] { input }) as IIndicatorOutput;
        }
        catch (System.Reflection.TargetInvocationException refused) when (refused.InnerException is ArgumentException)
        {
            // The method answers only for value outputs; this input is one of the flags, which has no flag.
            return null;
        }
    }

    private static IIndicatorOutput? Flag(System.Reflection.PropertyInfo[] properties, IIndicator indicator, string name) =>
        properties.FirstOrDefault(property => property.Name == name
            && typeof(IIndicatorOutput).IsAssignableFrom(property.PropertyType)
            && property.GetIndexParameters().Length == 0)?.GetValue(indicator) as IIndicatorOutput;
}

/// <summary>What a run or snapshot with no signal node answers.</summary>
internal static class NoSignals
{
    internal static IReadOnlyList<SignalEvent> Events { get; } = Array.Empty<SignalEvent>();

    internal static KeyNotFoundException NotConfigured() => new(
        "That signal was not configured on this run. Pass it to ConfigureSignals before reading it.");

    internal static InvalidOperationException NoBacktest() => new(
        "No backtest was configured on this run. Call ConfigureBacktesting before BuildAsync.");

    internal static bool Fired(ISignal signal)
    {
        if (signal is null) throw new ArgumentNullException(nameof(signal));
        throw NotConfigured();
    }
}
