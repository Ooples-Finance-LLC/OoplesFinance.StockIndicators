using OoplesFinance.StockIndicators.Builder.Backtest;
using OoplesFinance.StockIndicators.Builder.Compute;
using OoplesFinance.StockIndicators.Builder.Catalogs;
using OoplesFinance.StockIndicators.Builder.Signals;
using OoplesFinance.StockIndicators.Builder.Specs;
using OoplesFinance.StockIndicators.Streaming;

namespace OoplesFinance.StockIndicators.Builder;

/// <summary>
/// Fluent builder for configuring stock indicators.
/// </summary>
public sealed class StockIndicatorBuilder
{
    private IndicatorDataSource? _configuredSource;
    private Indicators.IBarSource? _barSource;
    // Set only while a build that began on borrowed columns runs on the exact routes.
    private Indicators.IBarSource? _materializedSource;
    // Not readonly only so a signal build can give its private copy of this builder its own list.
    private List<Indicators.IIndicator> _configuredIndicators = new();
    // Typed fused builds do not need the legacy graph or callback catalogs.
    // Keep per-builder instances when a legacy configuration first uses them.
    private Dictionary<SeriesHandle, SeriesNode>? _nodes;
    private Dictionary<SeriesHandle, SeriesNode> Nodes => _nodes ??= new();
    private Dictionary<IndicatorNodeKey, SeriesHandle>? _indicatorNodes;
    private Dictionary<IndicatorNodeKey, SeriesHandle> IndicatorNodes => _indicatorNodes ??= new();
    private Dictionary<IndicatorKey, SeriesHandle>? _keys;
    private Dictionary<IndicatorKey, SeriesHandle> Keys => _keys ??= new();
    private Dictionary<SeriesKey, SeriesHandle>? _baseSeries;
    private Dictionary<SeriesKey, SeriesHandle> BaseSeries => _baseSeries ??= new();
    private Dictionary<string, IndicatorDataSource>? _namedSources;
    private Dictionary<string, IndicatorDataSource> NamedSources => _namedSources ??= new(StringComparer.OrdinalIgnoreCase);
    private IndicatorCatalog? _indicators;
    private IndicatorCatalog IndicatorsCatalog => _indicators ??= new(this);
    private readonly List<ISignal> _configuredSignals = new();
    private NotificationCatalog? _notifications;
    private NotificationCatalog Notifications => _notifications ??= new();
    private AutoTradingCatalog? _autoTrading;
    private AutoTradingCatalog AutoTrading => _autoTrading ??= new();
    private BehaviorOptions? _behavior;
    private BehaviorOptions Behavior => _behavior ??= new();
    private IndicatorOptions? _indicatorOptions;
    private SymbolOptions? _symbolOptions;
    private DataOptions? _dataOptions;
    private BacktestOptions? _backtestOptions;
    private BenchmarkOptions? _benchmarkOptions;
    private IReadOnlyList<SymbolId>? _resolvedSymbols;
    private BarTimeframe? _resolvedTimeframe;
    private SeriesKey? _defaultSeriesKey;
    private bool _defaultsApplied;
    private bool _requiresRuntime;
    private IndicatorExecutionBackend _executionBackend;

    /// <summary>Describes the last successful asynchronous build; null after a failed build.</summary>
    public IndicatorExecutionInfo? LastExecution { get; private set; }

    /// <summary>Selects CPU, automatic, or required GPU execution for finite typed runs.</summary>
    public StockIndicatorBuilder ConfigureExecution(IndicatorExecutionBackend backend)
    {
        if (!Enum.IsDefined(typeof(IndicatorExecutionBackend), backend))
            throw new ArgumentOutOfRangeException(nameof(backend));
        _executionBackend = backend;
        return this;
    }

    /// <summary>
    /// The application setting that names the arithmetic a builder starts with: <c>Exact</c> or <c>Fast</c>.
    /// Set it in the project file as a <c>RuntimeHostConfigurationOption</c>, or with
    /// <see cref="AppDomain.SetData(string, object)"/> before the first builder is created.
    /// </summary>
    public const string DefaultNumericsSetting = "OoplesFinance.StockIndicators.DefaultNumerics";

    // Read once: a builder is created far more often than an application changes its mind.
    private static readonly IndicatorNumerics ConfiguredDefault =
        DefaultNumericsFrom(AppDomain.CurrentDomain.GetData(DefaultNumericsSetting));

    /// <summary>The arithmetic a setting's value selects; anything but a defined name selects fast.</summary>
    internal static IndicatorNumerics DefaultNumericsFrom(object? setting) =>
        setting is string name && Enum.TryParse<IndicatorNumerics>(name, true, out var chosen)
            && chosen is IndicatorNumerics.Exact or IndicatorNumerics.Fast
            ? chosen
            : IndicatorNumerics.Fast;

    private IndicatorNumerics _numerics = ConfiguredDefault;

    /// <summary>Selects fast (the default) or exact arithmetic for finite array-backed builds.</summary>
    /// <remarks>
    /// Fast applies when every configured indicator has a fast kernel and the source is a bar array without
    /// warm-up; any other build keeps the exact route, and <see cref="LastExecution"/> says which one ran.
    /// </remarks>
    /// <exception cref="ArgumentOutOfRangeException">Thrown when numerics is not a defined value.</exception>
    public StockIndicatorBuilder ConfigureNumerics(IndicatorNumerics numerics)
    {
        if (numerics is not (IndicatorNumerics.Exact or IndicatorNumerics.Fast))
            throw new ArgumentOutOfRangeException(nameof(numerics));
        _numerics = numerics;
        return this;
    }

    private static readonly IndicatorExecutionInfo FastExecutionInfo =
        new(IndicatorExecutionBackend.Cpu, null, "Fast double execution over borrowed bars.");

    // The source of the last fast build, from which a legacy Build() makes its history if it is ever asked to.
    private Indicators.ISynchronousBarSource? _borrowedHistory;

    private IndicatorDataSource HistoryOf(Indicators.ISynchronousBarSource borrowed)
    {
        var history = IndicatorDataSource.FromValidatedHistory(new Lazy<StockData>(() =>
        {
            var owned = new Indicators.OwnedBarHistory();
            borrowed.AppendValidated(owned, CancellationToken.None);
            return CreateOwnedBatch(owned);
        }));
        _configuredSource = history;
        _borrowedHistory = null;
        return history;
    }

    /// <summary>Whether the last build asked for the fast route and a kernel left it to the exact one.</summary>
    internal bool FastLeftUndecided { get; private set; }

    private Indicators.IIndicatorRun? TryBuildFast(Indicators.IBarSource source, bool latestOnly, CancellationToken cancellationToken)
    {
        FastLeftUndecided = false;
        if (_numerics != IndicatorNumerics.Fast || _executionBackend == IndicatorExecutionBackend.Gpu
            || !CanUseDirectFusedExecution
            || Indicators.Fast.FastExecution.Plan(_configuredIndicators) is not { } kernels)
            return null;
        IReadOnlyList<Indicators.Bar> bars;
        Indicators.Fast.FastColumns columns;
        if (source is Indicators.IColumnBarSource columnar)
        {
            bars = columnar.Columns;
            columns = new Indicators.Fast.FastColumns(columnar.Columns);
        }
        else if ((source as Indicators.ISynchronousBarSource)?.DirectBars is { } direct)
        {
            bars = direct;
            columns = new Indicators.Fast.FastColumns(direct);
        }
        else return null;
        cancellationToken.ThrowIfCancellationRequested();
        // The run keeps its own list: the builder's can be added to after this build.
        var indicators = _configuredIndicators.ToArray();
        double[][][] outputs;
        int warmup;
        try
        {
            outputs = Indicators.Fast.FastExecution.Execute(columns, indicators, kernels, cancellationToken, out warmup);
        }
        catch (Indicators.Fast.FastUndecidedException)
        {
            // A kernel met a value its own rounding would decide. The exact route has an answer, so the
            // build is its, as a build with no kernel is.
            FastLeftUndecided = true;
            return null;
        }
        LastExecution = FastExecutionInfo;
        if (!latestOnly)
        {
            // A later legacy Build() reads this builder's history. Nothing is copied, and nothing is even
            // set up, unless that happens; the copy is then validated in full, as the exact routes validate theirs.
            _configuredSource = null;
            _borrowedHistory = (Indicators.ISynchronousBarSource)source;
            return new Indicators.IndicatorRun(indicators, outputs, bars, warmup);
        }
        var series = Indicators.IndicatorRun.SeriesOf(indicators, outputs);
        var count = bars.Count;
        Indicators.IBarSnapshot? latest = null;
        if (count != 0)
        {
            var warmed = count >= warmup;
            if (warmed)
                foreach (var values in series.Values)
                    if (double.IsNaN(values[count - 1])) { warmed = false; break; }
            latest = new Indicators.BarSnapshot(bars[count - 1], count - 1, series, warmed);
        }
        return new Indicators.LatestOnlyIndicatorRun(series, count, latest);
    }

    private IndicatorHistoryMode _historyMode;

    /// <summary>Selects retained bar history. Completed indicator series are available in both modes.</summary>
    /// <remarks>Full is the default and supports finite snapshot replay. LatestOnly retains
    /// only the latest finite snapshot. Live feeds continue to enumerate new snapshots in either mode.</remarks>
    public StockIndicatorBuilder ConfigureHistory(IndicatorHistoryMode mode)
    {
        if (!Enum.IsDefined(typeof(IndicatorHistoryMode), mode))
            throw new ArgumentOutOfRangeException(nameof(mode));
        _historyMode = mode;
        return this;
    }

    private async Task<Indicators.IIndicatorRun> BuildLatestOnlyAsync(CancellationToken cancellationToken = default)
    {
        LastExecution = null;
        cancellationToken.ThrowIfCancellationRequested();
        var source = _materializedSource ?? _barSource
            ?? throw new InvalidOperationException("No bar source. Call ConfigureSource before BuildAsync.");
        if (!source.IsFinite) return await BuildWithHistoryAsync(cancellationToken).ConfigureAwait(false);
#if !NETFRAMEWORK
        if (_executionBackend == IndicatorExecutionBackend.Gpu && CanUseDirectFusedExecution
            && (source as Indicators.ISynchronousBarSource)?.DirectBars is { } gpuSource
            && Indicators.ValuesBarExecution.SupportsGpu(_configuredIndicators) && KnobsAtDefaults)
            return ExecutePointwiseGpu(gpuSource, null, cancellationToken);
        if (_executionBackend != IndicatorExecutionBackend.Gpu && CanUseDirectFusedExecution
            && (source as Indicators.ISynchronousBarSource)?.DirectBars is { } direct
            && Indicators.ValuesBarExecution.Supports(_configuredIndicators) && KnobsAtDefaults)
        {
            var values = Indicators.ValuesBarExecution.Execute(direct, _configuredIndicators, cancellationToken);
            LastExecution = new(IndicatorExecutionBackend.Cpu, null, "CPU values execution without retained bar history.");
            return values;
        }
        if (CanUseDirectFusedExecution
            && (source as Indicators.ISynchronousBarSource)?.DirectBars is { } fusedSource
            && Indicators.FusedBarExecution.TryCreate(_configuredIndicators, fusedSource.Length) is { } plan && KnobsAtDefaults)
        {
            var execution = plan.Execute(fusedSource, null, cancellationToken, _executionBackend);
            var outputs = new Dictionary<Indicators.IIndicatorOutput, double[]>();
            int warmup = 0;
            foreach (var indicator in _configuredIndicators)
            {
                var values = plan.Values(indicator);
                for (int slot = 0; slot < indicator.Outputs.Count; slot++)
                    outputs[indicator.Outputs[slot]] = values[slot];
                warmup = Math.Max(warmup, Math.Max(indicator.WarmupBars, indicator.Source?.WarmupBars ?? 0));
            }
            cancellationToken.ThrowIfCancellationRequested();
            Indicators.IBarSnapshot? latest = fusedSource.Length == 0 ? null
                : new Indicators.BarSnapshot(plan.LatestBar, fusedSource.Length - 1, outputs,
                    fusedSource.Length >= warmup && outputs.Values.All(v => !double.IsNaN(v[fusedSource.Length - 1])));
            var result = new Indicators.LatestOnlyIndicatorRun(outputs, fusedSource.Length, latest);
            LastExecution = execution;
            return result;
        }
#endif
        // Preserve the established route for arbitrary graphs, sources, warmup and
        // unsupported execution plans. Do not keep temporary history in this builder.
        var previousSource = _configuredSource;
        try
        {
            using var run = await BuildWithHistoryAsync(cancellationToken).ConfigureAwait(false);
            return ((Indicators.IndicatorRun)run).AsLatestOnly();
        }
        catch { LastExecution = null; throw; }
        finally { _configuredSource = previousSource; }
    }
#if !NETFRAMEWORK
    private Indicators.IIndicatorRun ExecutePointwiseGpu(Indicators.Bar[] source, Indicators.OwnedBarHistory? history,
        CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        if (source.Length == 0) throw new NotSupportedException("An empty run has no device work to execute.");
        if (!Indicators.TensorsGpuExecution.TryGet(out var gpu, out var reason))
            throw new NotSupportedException(reason);
        var result = Indicators.ValuesBarExecution.Execute(source, _configuredIndicators, cancellation, history, gpu);
        LastExecution = new(IndicatorExecutionBackend.Gpu, gpu!.DeviceName,
            "Fused FP64 pointwise kernel executed through AiDotNet.Tensors OpenCL.");
        return result;
    }
#endif
    private int _nextId;

    // Legacy execution can invoke customer callbacks which change the typed
    // configuration. Pilot fusion is restricted to runs without that boundary.
    private bool CanUseDirectFusedExecution => !_requiresRuntime && (_nodes is null || _nodes.Count == 0)
        && (_keys is null || _keys.Count == 0) && (_namedSources is null || _namedSources.Count == 0)
        && _indicatorOptions is null
        && _symbolOptions is null && _dataOptions is null && _benchmarkOptions is null;

    // The direct paths implement batch-only parameters at their defaults; see IBatchKnobs. Asked only once a direct
    // path has accepted the graph, so an options value that is invalid keeps the error its own path raises.
    private bool KnobsAtDefaults => !Specs.BatchKnobs.AwayFromDefaults(_configuredIndicators);

    /// <summary>
    /// Creates a new stock indicator builder.
    /// </summary>
    /// <param name="source">The data source to use.</param>
    public StockIndicatorBuilder()
        : this(null, deferred: true)
    {
    }

    /// <summary>Creates a builder over a data source.</summary>
    /// <param name="source">The data source to use.</param>
    /// <exception cref="ArgumentNullException">Thrown when source is null.</exception>
    public StockIndicatorBuilder(IndicatorDataSource source)
        : this(source ?? throw new ArgumentNullException(nameof(source)), deferred: false)
    {
    }

    private StockIndicatorBuilder(IndicatorDataSource? source, bool deferred = true)
    {
        _ = deferred;
        _configuredSource = source;
        _nextId = 1;
    }

    /// <summary>
    /// Adds a named data source for multi-stock indicators (e.g., market comparison).
    /// </summary>
    /// <param name="name">The name to identify this data source (e.g., "market", "spy").</param>
    /// <param name="source">The data source containing the comparison data.</param>
    /// <returns>This builder for chaining.</returns>
    /// <remarks>
    /// Multi-stock indicators like RSMKIndicator compare a stock against a market index.
    /// Use this method to register comparison data, then reference it via catalog.Price("market").
    /// </remarks>
    public StockIndicatorBuilder AddDataSource(string name, IndicatorDataSource source)
    {
        if (string.IsNullOrWhiteSpace(name))
            throw new ArgumentException("Data source name cannot be null or empty.", nameof(name));
        if (source is null)
            throw new ArgumentNullException(nameof(source));

        NamedSources[name] = source;
        return this;
    }

    /// <summary>
    /// Gets a named data source.
    /// </summary>
    internal IndicatorDataSource? GetNamedSource(string name)
    {
        return NamedSources.TryGetValue(name, out var source) ? source : null;
    }

    /// <summary>
    /// Gets the primary data source.
    /// </summary>
    /// <summary>
    /// Reads the bars from <paramref name="source"/> when the run is built.
    /// </summary>
    /// <remarks>
    /// Finite or live is the source''s business, not the builder''s. That is the whole point: the two
    /// programs differ by which source is handed over and by nothing else.
    /// </remarks>
    /// <exception cref="ArgumentNullException">Thrown when source is null.</exception>
    /// <summary>Publishes live bars from the first one, before the indicators have warmed up.</summary>
    /// <remarks>
    /// A live run suppresses bars computed over less than <see cref="Indicators.IIndicator.WarmupBars"/>
    /// inputs, because their values are arithmetic over too little history to act on. Call this to receive
    /// them anyway - to show a feed filling, say - and read
    /// <see cref="Indicators.IBarSnapshot.IsWarmedUp"/> to tell which are worth acting on. It has no effect
    /// on a finite source.
    /// </remarks>
    private bool _publishBeforeWarmup;

    public StockIndicatorBuilder PublishBeforeWarmup()
    {
        _publishBeforeWarmup = true;
        return this;
    }

    public StockIndicatorBuilder ConfigureSource(Indicators.IBarSource source)
    {
        _barSource = source ?? throw new ArgumentNullException(nameof(source));
        return this;
    }

    /// <summary>
    /// The indicators to compute, as objects rather than names.
    /// </summary>
    /// <exception cref="ArgumentNullException">Thrown when indicators, or any of them, is null.</exception>
    public StockIndicatorBuilder ConfigureIndicators(params Indicators.IIndicator[] indicators)
    {
        if (indicators is null) throw new ArgumentNullException(nameof(indicators));

        foreach (var indicator in indicators)
        {
            if (indicator is null)
            {
                throw new ArgumentNullException(nameof(indicators), "An indicator cannot be null.");
            }

            McClellanBreadth.RequireNetAdvances(indicator, nameof(indicators));
            _configuredIndicators.Add(indicator);
        }

        return this;
    }

    /// <summary>
    /// The indicators to compute, from any sequence.
    /// </summary>
    /// <exception cref="ArgumentNullException">Thrown when indicators is null.</exception>
    public StockIndicatorBuilder ConfigureIndicators(IEnumerable<Indicators.IIndicator> indicators)
    {
        if (indicators is null) throw new ArgumentNullException(nameof(indicators));
        return ConfigureIndicators([.. indicators]);
    }

    /// <summary>
    /// Reads the source and computes every configured indicator.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Backed by the existing evaluator: each indicator becomes the specification its batch calculation
    /// already understands, so the values are the ones the v1 surface has always produced. A new API that
    /// returns different numbers is not a new API.
    /// </para>
    /// </remarks>
    /// <exception cref="InvalidOperationException">Thrown when no source was configured.</exception>
    public Task<Indicators.IIndicatorRun> BuildAsync(CancellationToken cancellationToken = default)
    {
        // Without a signal node there is nothing to evaluate per bar, so the run is the indicators' run and
        // pays nothing for the signal machinery.
        // A build that fails at any stage, including before a run is started, reports no execution.
        LastExecution = null;
        if (_configuredSignals.Count == 0 && _notifications is null && _autoTrading is null && _backtestOptions is null)
            return BuildIndicatorsAsync(cancellationToken);
        return BuildSignalsResettingExecutionAsync(cancellationToken);
    }

    private async Task<Indicators.IIndicatorRun> BuildSignalsResettingExecutionAsync(CancellationToken cancellationToken)
    {
        try
        {
            return await BuildWithSignalsAsync(cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            LastExecution = null;
            throw;
        }
    }

    /// <summary>
    /// Builds the indicators' run with every series a signal reads, then puts the signal node over it.
    /// </summary>
    private async Task<Indicators.IIndicatorRun> BuildWithSignalsAsync(CancellationToken cancellationToken)
    {
        if (_historyMode == IndicatorHistoryMode.LatestOnly && _barSource is { IsFinite: true })
            throw new NotSupportedException("Signals are evaluated on every bar, which a latest-only history does "
                + "not keep. Use ConfigureHistory(IndicatorHistoryMode.Full).");

        var plan = new SignalPlan(_configuredSignals, Notifications, AutoTrading, _backtestOptions);

        // A signal can read a series nobody configured. It is computed for the signal by a copy of this builder
        // with its own indicator list, so this builder's configuration is never touched: adding to it across the
        // await let two builds from one builder remove each other's inputs, or the caller's later indicators.
        var indicators = new List<Indicators.IIndicator>(_configuredIndicators);
        foreach (var signal in plan.Signals)
            foreach (var input in signal.Inputs)
                if (!indicators.Exists(indicator => ReferenceEquals(indicator, input.Indicator)))
                    indicators.Add(input.Indicator);

        var copy = (StockIndicatorBuilder)MemberwiseClone();
        copy._configuredIndicators = indicators;

        // A history backtest covers every bar from the first, warm-up included. A live run hands the signal node
        // its warm-up bars too, so the same strategy is dated and annualised the same way live; the node still
        // shows the caller only what the caller asked to see.
        if (_backtestOptions is not null) copy._publishBeforeWarmup = true;
        Indicators.IIndicatorRun inner;
        try
        {
            inner = await copy.BuildIndicatorsAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            LastExecution = copy.LastExecution;
        }

        try
        {
            return await SignalRun.CreateAsync(inner, plan, _publishBeforeWarmup, cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            inner.Dispose();
            throw;
        }
    }

    private Task<Indicators.IIndicatorRun> BuildIndicatorsAsync(CancellationToken cancellationToken)
    {
        // A fast build completes synchronously, so it is answered here without an async state machine. Its
        // failures still arrive through the task, as they do from the asynchronous routes.
        if (_numerics == IndicatorNumerics.Fast)
        {
            try
            {
                if (_barSource is { IsFinite: true } finite)
                {
                    LastExecution = null;
                    if (TryBuildFast(finite, _historyMode == IndicatorHistoryMode.LatestOnly, cancellationToken) is { } fast)
                        return Task.FromResult(fast);
                    if (finite is Indicators.IColumnBarSource columnar)
                        return BuildFromColumnsAsync(columnar.Columns, cancellationToken);
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                LastExecution = null;
                return Task.FromCanceled<Indicators.IIndicatorRun>(cancellationToken);
            }
#pragma warning disable CA1031 // Not swallowed: the failure is handed to the caller through the returned task.
            catch (Exception failure)
#pragma warning restore CA1031
            {
                LastExecution = null;
                return Task.FromException<Indicators.IIndicatorRun>(failure);
            }
        }
        // The exact routes take their direct paths only from an array of bars. Borrowed columns read one bar
        // at a time miss every one of them, at tens to hundreds of times the cost, so they are assembled once.
        if (_numerics != IndicatorNumerics.Fast && _barSource is { IsFinite: true } bounded
            && bounded is Indicators.IColumnBarSource borrowed)
            return BuildFromColumnsAsync(borrowed.Columns, cancellationToken);
        return _historyMode == IndicatorHistoryMode.LatestOnly
            ? BuildLatestOnlyAsync(cancellationToken) : BuildWithHistoryAsync(cancellationToken);
    }

    /// <summary>
    /// Runs a build the fast kernels cannot serve on the exact routes. Those are built around an array of
    /// bars and take their direct paths only when handed one, so the borrowed columns are assembled into
    /// bars once here instead of being read back one bar at a time.
    /// </summary>
    private async Task<Indicators.IIndicatorRun> BuildFromColumnsAsync(Indicators.BarColumns columns,
        CancellationToken cancellationToken)
    {
        var bars = new Indicators.Bar[columns.Count];
        for (var i = 0; i < bars.Length; i++) bars[i] = columns[i];
        _materializedSource = Indicators.Bars.From(bars);
        try
        {
            return await (_historyMode == IndicatorHistoryMode.LatestOnly
                ? BuildLatestOnlyAsync(cancellationToken) : BuildWithHistoryAsync(cancellationToken)).ConfigureAwait(false);
        }
        finally
        {
            _materializedSource = null;
        }
    }

    private async Task<Indicators.IIndicatorRun> BuildWithHistoryAsync(CancellationToken cancellationToken)
    {
        // A build that fails reports no execution, whichever stage it failed in.
        try
        {
            return await BuildWithHistoryCoreAsync(cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            LastExecution = null;
            throw;
        }
    }

    private async Task<Indicators.IIndicatorRun> BuildWithHistoryCoreAsync(CancellationToken cancellationToken)
    {
        LastExecution = null;
        var execution = new IndicatorExecutionInfo(IndicatorExecutionBackend.Cpu, null, "Ordinary CPU graph execution.");
        var source = _materializedSource ?? _barSource ?? throw new InvalidOperationException(
            "No bar source. Call ConfigureSource before BuildAsync.");

        // Before the drain, not after: a live source never runs out, so reading it into lists first blocks
        // forever. That is exactly what it did.
        if (!source.IsFinite)
        {
            if (_executionBackend == IndicatorExecutionBackend.Gpu)
                throw new NotSupportedException("GPU execution currently requires a finite array-backed source.");
            var live = await BuildLiveAsync(source, cancellationToken).ConfigureAwait(false);
            LastExecution = execution;
            return live;
        }

        var bars = new Indicators.OwnedBarHistory();

        // Warm-up is consumed first and contributes to state, but not published history.
        var warmupCount = 0;
        await foreach (var bar in source.ReadWarmupAsync(cancellationToken).ConfigureAwait(false))
        {
            Validation.IndicatorInputDomain.Finite.Validate(bar);
            bars.Add(bar);
            warmupCount++;
        }

        var direct = (source as Indicators.ISynchronousBarSource)?.DirectBars;
        var fused = warmupCount == 0 && direct is not null && CanUseDirectFusedExecution
            ? Indicators.FusedBarExecution.TryCreate(_configuredIndicators, direct.Length) : null;
        if (fused is not null && !KnobsAtDefaults) fused = null;
        if (fused is not null)
        {
            execution = fused.Execute(direct!, bars, cancellationToken, _executionBackend);
        }
#if !NETFRAMEWORK
        else if (_executionBackend == IndicatorExecutionBackend.Gpu && warmupCount == 0 && direct is not null
            && CanUseDirectFusedExecution && Indicators.ValuesBarExecution.SupportsGpu(_configuredIndicators) && KnobsAtDefaults)
        {
            var result = ExecutePointwiseGpu(direct, bars, cancellationToken);
            _configuredSource = IndicatorDataSource.FromValidatedHistory(new Lazy<StockData>(() => CreateOwnedBatch(bars)), bars);
            return result;
        }
        else if (_executionBackend != IndicatorExecutionBackend.Gpu && warmupCount == 0 && direct is not null
            && CanUseDirectFusedExecution && Indicators.ValuesBarExecution.SupportsOwned(_configuredIndicators) && KnobsAtDefaults)
        {
            var result = Indicators.ValuesBarExecution.Execute(direct, _configuredIndicators, cancellationToken, bars);
            _configuredSource = IndicatorDataSource.FromValidatedHistory(new Lazy<StockData>(() => CreateOwnedBatch(bars)), bars);
            LastExecution = new(IndicatorExecutionBackend.Cpu, null, "Fused CPU values execution with owned history.");
            return result;
        }
#endif
        else if (_executionBackend == IndicatorExecutionBackend.Gpu)
        {
            throw new NotSupportedException("GPU execution currently supports plain typed array-backed SMA, Asin, Asin.Of(Sma), and standalone candle arithmetic, rounding transforms or engulfing patterns without warmup sources or legacy callbacks.");
        }
        else if (source is Indicators.ISynchronousBarSource synchronous)
        {
            synchronous.AppendValidated(bars, cancellationToken);
        }
        else
        {
            await foreach (var bar in source.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                Validation.IndicatorInputDomain.Finite.Validate(bar);
                bars.Add(bar);
            }
        }

        // Custom states read owned bars directly. Defer the legacy column bridge
        // until a built-in evaluator or component-average calculation requests it.
        var batch = new Lazy<StockData>(() => CreateOwnedBatch(bars));
        _configuredSource = IndicatorDataSource.FromValidatedHistory(batch, bars, fused);

        // The typed-only pilot plan already owns its validated history and final
        // outputs. No legacy graph, callback or option can observe a runtime here.
        // Retain the source for a later legacy Build(), rather than building that
        // second graph and runtime speculatively on every typed run.
        if (fused is not null)
        {
            var outputs = new Dictionary<Indicators.IIndicatorOutput, double[]>();
            var warmup = 0;
            foreach (var indicator in _configuredIndicators)
            {
                var values = fused.Values(indicator);
                for (var slot = 0; slot < indicator.Outputs.Count; slot++) outputs[indicator.Outputs[slot]] = values[slot];
                warmup = Math.Max(warmup, Math.Max(indicator.WarmupBars, indicator.Source?.WarmupBars ?? 0));
            }
            LastExecution = execution;
            return new Indicators.IndicatorRun(null, outputs, bars, 0, warmup);
        }

        // Everything reachable, not just what was configured: an indicator used as a component or chained
        // onto still has to be computed, and a built-in one still belongs in the evaluator rather than being
        // re-implemented by the custom engine.
        var reachable = new List<Indicators.IIndicator>();
        var seen = new HashSet<Indicators.IIndicator>(Indicators.IndicatorIdentity.Comparer);
        foreach (var indicator in _configuredIndicators)
        {
            CollectReachable(indicator, seen, reachable);
        }

        // The bars are validated for what reads them. An average that only stands in for a built-in's own
        // smoothing reads the series that built-in hands it, never the bars, so the bars are not held to its
        // domain - the set a live run validates too. One also configured or read elsewhere is still reached.
        var readsBars = new List<Indicators.IIndicator>();
        var readsBarsSeen = new HashSet<Indicators.IIndicator>(Indicators.IndicatorIdentity.Comparer);
        foreach (var indicator in _configuredIndicators)
        {
            CollectReachable(indicator, readsBarsSeen, readsBars, SubstitutesComponents);
        }

        var handles = new Dictionary<Indicators.IIndicator, SeriesHandle[]>(Indicators.IndicatorIdentity.Comparer);
        foreach (var indicator in readsBars)
        {
            if (indicator.Source is not null) continue;
            var domain = Validation.IndicatorInputDomain.StableFor(indicator);
            if (ReferenceEquals(domain, Validation.IndicatorInputDomain.Finite)) continue;
            foreach (var bar in bars)
                (domain ?? Validation.IndicatorInputDomain.For(indicator)).Validate(bar);
        }
        foreach (var indicator in reachable)
        {
            Indicators.IndicatorContract.RequireComputable(indicator);

            if (indicator is not Indicators.IBuiltInIndicator builtIn)
            {
                continue;
            }

            // The evaluator computes a built-in over price with whatever its options say. That is the right
            // answer only when the indicator asked for nothing else. One that reads another indicator's
            // series, or was handed a component the options cannot carry, goes to the graph engine instead -
            // where a component is just another node, which is what the graph was always for. Registering it
            // here would answer over close prices with a default smoother and look like it had worked.
            if (NeedsGraph(indicator))
            {
                continue;
            }

            var series = IndicatorsCatalog.Price();
            var seriesKey = ResolveSeriesKey(series);
            var slots = new SeriesHandle[indicator.Outputs.Count];

            for (var slot = 0; slot < indicator.Outputs.Count; slot++)
            {
                var outputKey = indicator.Outputs.Count > 1
                    ? OutputKeyFor(indicator, slot)
                    : builtIn.BatchOutput;

                var spec = outputKey is { } output
                    ? IndicatorSpecs.Create(builtIn.BatchName, builtIn.CreateOptions(), output)
                    : IndicatorSpecs.Create(builtIn.BatchName, builtIn.CreateOptions());

                slots[slot] = AddIndicator(spec, series, seriesKey, null);
            }

            handles[indicator] = slots;
        }

        // Only reviewed, sealed state families can omit the legacy runtime. Check
        // the entire graph: a source/component can carry callbacks or require the
        // built-in evaluator even when the configured root does not.
        if (warmupCount == 0 && direct is not null && CanUseDirectFusedExecution
            && reachable.Count != 0 && reachable.All(CanExecuteWithoutLegacyRuntime) && KnobsAtDefaults)
        {
            var engine = new Indicators.CustomIndicatorEngine(bars, _ => null, finiteInputValidated: true);
            var outputs = new Dictionary<Indicators.IIndicatorOutput, double[]>();
            foreach (var indicator in _configuredIndicators)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var values = engine.Compute(indicator);
                for (var slot = 0; slot < indicator.Outputs.Count; slot++)
                    outputs[indicator.Outputs[slot]] = values[slot];
            }
            cancellationToken.ThrowIfCancellationRequested();
            LastExecution = new(IndicatorExecutionBackend.Cpu, null, "CPU state graph execution without legacy runtime.");
            return new Indicators.IndicatorRun(null, outputs, bars, 0, reachable.Max(indicator => indicator.WarmupBars));
        }

        var runtime = BuildRuntime();
        try
        {
        runtime.Start();

        Indicators.CustomIndicatorEngine? engine = null;
        Indicators.CustomIndicatorEngine CreateEngine() => new(bars, resolveBuiltIn: indicator =>
        {
            if (!handles.TryGetValue(indicator, out var slots))
            {
                return null;
            }

            var values = new double[slots.Length][];
            for (var i = 0; i < slots.Length; i++)
            {
                values[i] = runtime.GetSeries(slots[i]).AsSpan().ToArray();
            }

            return values;
        },
        createBuiltInState: CreateBuiltInStreamingState,
        computeWithAverage: (indicator, averages, chained) => ComputeWithAverages(batch.Value, indicator, averages, chained),
        finiteInputValidated: true);

        var series2 = new Dictionary<Indicators.IIndicatorOutput, double[]>();
        foreach (var indicator in _configuredIndicators)
        {
            var values = (engine ??= CreateEngine()).Compute(indicator);
            for (var slot = 0; slot < indicator.Outputs.Count; slot++)
            {
                // The warm-up primed the states; it is not part of the answer.
                series2[indicator.Outputs[slot]] = warmupCount == 0
                    ? values[slot]
                    : values[slot].Skip(warmupCount).ToArray();
            }
        }

        LastExecution = execution;
        return new Indicators.IndicatorRun(
            runtime, series2, bars.AfterWarmup(warmupCount), warmupCount,
            reachable.Count == 0 ? 0 : reachable.Max(indicator => indicator.WarmupBars));
        }
        catch
        {
            runtime.Dispose();
            throw;
        }
    }

    /// <summary>The streaming state a built-in runs with when the evaluator cannot answer for it.</summary>
    private static (object? State, IReadOnlyList<IndicatorOutput>? Keys) CreateBuiltInStreamingState(
        Indicators.IIndicator indicator)
    {
        if (indicator is not Indicators.IBuiltInIndicator builtIn)
        {
            return (null, null);
        }

        var spec = IndicatorSpecs.Create(builtIn.BatchName, builtIn.CreateOptions());
        return (StreamingIndicatorFactory.CreateState(spec), GeneratedIndicatorOutputs.OutputsFor(builtIn.BatchName));
    }

    /// <summary>
    /// A built-in's own batch calculation over <paramref name="data"/>, with each average it asks for answered
    /// by the matching component, in the order it asks.
    /// </summary>
    private static (double[][]? Values, int Requests) ComputeWithAverages(StockData data,
        Indicators.IIndicator indicator,
        IReadOnlyList<Func<IReadOnlyList<double>, int, IReadOnlyList<double>>> averages,
        double[]? chained = null)
    {
        if (chained is not null)
        {
            // The series Of() names is what the calculation reads, as a chained batch call reads it.
            data = data.CloneBarsForScratch();
            data.SetInputSeries(new List<double>(chained));
        }

        // Compute each declared output with its average requests answered in component order.
        // A successful primary series alone does not prove that every output can be substituted.
        if (indicator is not Indicators.IBuiltInIndicator builtIn)
        {
            return (null, 0);
        }

        using var context = new ComputeContext();
        var outputs = new double[indicator.Outputs.Count][];
        var requestedAverage = false;
        var requests = 0;
        for (var slot = 0; slot < outputs.Length; slot++)
        {
            var key = outputs.Length > 1 ? OutputKeyFor(indicator, slot) : builtIn.BatchOutput;
            if (outputs.Length > 1 && key is null)
                throw new NotSupportedException(indicator.GetType().Name
                    + " has no batch output mapping for slot " + slot + ".");
            var spec = key is { } output
                ? IndicatorSpecs.Create(builtIn.BatchName, builtIn.CreateOptions(), output)
                : IndicatorSpecs.Create(builtIn.BatchName, builtIn.CreateOptions());
            // Each output evaluates the same component graph. Restart its substitution cursor,
            // so the first average receives the first component for every published output.
            using (ComponentAverage.Arm(averages))
            {
                var buffer = IndicatorCompute.TryComputeFast(data, spec, context);
                if (buffer is null) return (null, 0);
                using (buffer.Value)
                {
                    if (ComponentAverage.Substitutions != ComponentAverage.Requests)
                        return (null, ComponentAverage.Requests);
                    // A primary output can be independent of the average used
                    // by its Signal. Require substitution across the indicator,
                    // while accepting outputs that make no average request.
                    if (ComponentAverage.Requests > 0)
                    {
                        requestedAverage = true;
                        requests = ComponentAverage.Requests;
                        LastAverageLength = ComponentAverage.LengthAsked;
                        LastAverageRequests = requests;
                    }
                    outputs[slot] = buffer.Value.Span.ToArray();
                }
            }
        }
        return requestedAverage ? (outputs, requests) : (null, 0);
    }

    private static bool CanExecuteWithoutLegacyRuntime(Indicators.IIndicator indicator) =>
        indicator is Indicators.RollingPriceSum || Indicators.SharedCpuStates.Contains(indicator);

    private static StockData CreateOwnedBatch(IReadOnlyList<Indicators.Bar> bars)
    {
        var opens = new List<double>(bars.Count);
        var highs = new List<double>(bars.Count);
        var lows = new List<double>(bars.Count);
        var closes = new List<double>(bars.Count);
        var volumes = new List<double>(bars.Count);
        var dates = new List<DateTime>(bars.Count);
        foreach (var bar in bars)
        {
            opens.Add(bar.Open);
            highs.Add(bar.High);
            lows.Add(bar.Low);
            closes.Add(bar.Close);
            volumes.Add(bar.Volume);
            dates.Add(bar.Time);
        }
        return StockData.FromOwnedColumns(opens, highs, lows, closes, volumes, dates);
    }

    /// <summary>
    /// A run over a source whose bars have not run out.
    /// </summary>
    /// <remarks>
    /// Built-ins are driven by their streaming states, which is the only way to compute them a bar at a time.
    /// Not every indicator has one - the factory returns null - and saying which one cannot run live beats
    /// publishing a number from something else.
    /// </remarks>
    /// <exception cref="NotSupportedException">Thrown when an indicator cannot be computed a bar at a time.</exception>
    private async Task<Indicators.IIndicatorRun> BuildLiveAsync(
        Indicators.IBarSource source, CancellationToken cancellationToken)
    {
        var reachable = new List<Indicators.IIndicator>();
        var seen = new HashSet<Indicators.IIndicator>(Indicators.IndicatorIdentity.Comparer);
        foreach (var indicator in _configuredIndicators)
        {
            CollectReachable(indicator, seen, reachable, SubstitutesComponents);
        }

        var states = new Dictionary<Indicators.IIndicator, object>(Indicators.IndicatorIdentity.Comparer);
        var outputKeys = new Dictionary<Indicators.IIndicator, IReadOnlyList<IndicatorOutput>>(
            Indicators.IndicatorIdentity.Comparer);

        try
        {
            foreach (var indicator in reachable)
            {
                Indicators.IndicatorContract.RequireComputable(indicator);

                if (indicator is Indicators.IBuiltInIndicator substituted && Indicators.CustomIndicatorEngine
                        .NeedsComponentSubstitution(indicator))
                {
                    // The options name one MovingAvgType, so they cannot carry these components. The same order
                    // the finite path takes: the indicator's own arithmetic over its component nodes, if it has
                    // one, and otherwise its streaming state with each average it asks for answered by the
                    // matching component's state.
                    var own = OwnState(indicator);
                    if (own is not null)
                    {
                        states[indicator] = own;
                        continue;
                    }

                    var spec = IndicatorSpecs.Create(substituted.BatchName, substituted.CreateOptions());
                    states[indicator] = ComponentSubstitutionState.TryCreate(indicator,
                            component => component.Source is not null
                                ? throw new NotSupportedException(component.GetType().Name + " is a component and "
                                    + "smooths the series it is handed; it cannot also read the source given with Of().")
                                : OwnState(component)
                                ?? (Indicators.CustomIndicatorEngine.NeedsComponentSubstitution(component)
                                    // Its own components would be replaced by its options' single average.
                                    ? throw new NotSupportedException(component.GetType().Name + " has components of its own, "
                                        + "which a live run cannot substitute inside another indicator's components.")
                                    : CreateBuiltInStreamingState(component).State),
                            () => StreamingIndicatorFactory.CreateState(spec), out var refusal)
                        ?? throw new NotSupportedException(indicator.GetType().Name + " cannot take its components "
                            + "against a live source: " + refusal + " Use a finite source.");
                    outputKeys[indicator] = GeneratedIndicatorOutputs.OutputsFor(substituted.BatchName);
                    continue;
                }

                if (indicator is Indicators.IBuiltInIndicator builtIn)
                {
                    var spec = IndicatorSpecs.Create(builtIn.BatchName, builtIn.CreateOptions());
                    var streaming = StreamingIndicatorFactory.CreateState(spec);
                    states[indicator] = streaming ?? throw new NotSupportedException(
                        indicator.GetType().Name + " has no streaming state, so it cannot run against a live "
                        + "source. Use a finite source, or an indicator that can be computed a bar at a time.");
                    outputKeys[indicator] = GeneratedIndicatorOutputs.OutputsFor(builtIn.BatchName);
                    continue;
                }

                states[indicator] = OwnState(indicator) ?? throw new NotSupportedException(
                    indicator.GetType().Name + " supplies no arithmetic.");
            }
        }
        catch
        {
            // A later indicator that cannot run must not strand the states already built for earlier ones.
            foreach (var built in states.Values) (built as IDisposable)?.Dispose();
            throw;
        }

        var run = new Indicators.LiveIndicatorRun(source, reachable, states, outputKeys, _configuredIndicators,
            reachable.Where(SubstitutesComponents).Select(ComponentWarmup).DefaultIfEmpty(0).Max())
        {
            PublishBeforeWarmup = _publishBeforeWarmup,
            RetainWarmupSnapshots = _configuredSignals.Count > 0
        };
        try
        {
            await run.WarmAsync(cancellationToken).ConfigureAwait(false);
            return run;
        }
        catch
        {
            run.Dispose();
            throw;
        }
    }
    /// <summary>Whether a live run hands this indicator's components to its own streaming state.</summary>
    private static bool SubstitutesComponents(Indicators.IIndicator indicator)
    {
        if (indicator is not Indicators.IBuiltInIndicator
            || !Indicators.CustomIndicatorEngine.NeedsComponentSubstitution(indicator))
        {
            return false;
        }

        var own = OwnState(indicator);
        (own as IDisposable)?.Dispose();
        return own is null;
    }

    /// <summary>The longest warm-up among an indicator's components and their own sources, all the way down.</summary>
    private static int ComponentWarmup(Indicators.IIndicator indicator)
    {
        var longest = 0;
        foreach (var component in indicator.Components)
        {
            // A substituted component never reads a source of its own (one given with Of() is refused).
            longest = Math.Max(longest, Math.Max(component.WarmupBars, ComponentWarmup(component)));
        }

        return longest;
    }

    private static object? OwnState(Indicators.IIndicator indicator) => indicator switch
    {
        Indicators.IndicatorBase single => single.CreateState(),
        Indicators.MultiOutputIndicatorBase multi => multi.CreateState(),
        _ => null
    };

    [ThreadStatic] private static int _lastAverageLength;
    [ThreadStatic] private static int _lastAverageRequests;

    /// <summary>
    /// The period the last substituted average on this thread was asked for, so a test can mirror it exactly.
    /// Per thread, so concurrent runs never read each other's.
    /// </summary>
    internal static int LastAverageLength { get => _lastAverageLength; set => _lastAverageLength = value; }

    /// <summary>
    /// How many averages the last substitution on this thread answered, so a test can tell whether comparing
    /// against the named form is a fair question: one MovingAvgType applies to all of them, one IMovingAverage
    /// does not.
    /// </summary>
    internal static int LastAverageRequests { get => _lastAverageRequests; set => _lastAverageRequests = value; }

    /// <summary>Whether a built-in asked for something the evaluator has no way to give it.</summary>
    private static bool NeedsGraph(Indicators.IIndicator indicator)
    {
        // Of() - the indicator reads another indicator's series rather than the bars.
        if (indicator.Source is not null)
        {
            return true;
        }

        // A single MovingAvgType cannot represent separately configured smoothing stages.
        if (indicator.Components.Count > 1) return true;

        // Uses() - a component that is not one of ours collapses to nothing in CreateOptions, because the
        // options types name a smoother by MovingAvgType and a caller's own type has no member there.
        foreach (var component in indicator.Components)
        {
            if (component is not Indicators.IBuiltInMovingAverage)
            {
                return true;
            }

            // A built-in average with a knob away from its default (DoubleExponentialSmoothing's alpha, say)
            // is not what its MovingAvgType alone names, so collapsing it would drop the knob.
            if (Specs.BatchKnobs.AwayFromDefaults(new[] { component }))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Walks an indicator's components and chained source, depth first, without repeating one.</summary>
    private static void CollectReachable(
        Indicators.IIndicator indicator,
        HashSet<Indicators.IIndicator> seen,
        List<Indicators.IIndicator> ordered,
        Func<Indicators.IIndicator, bool>? ownsComponents = null)
    {
        if (!seen.Add(indicator))
        {
            return;
        }

        // A live built-in whose components stand in for its averages drives their states itself, with the
        // series it smooths. Driving them again as nodes over the bars would be a second state per component
        // computing a series nothing reads.
        if (ownsComponents is null || !ownsComponents(indicator))
        {
            foreach (var component in indicator.Components)
            {
                CollectReachable(component, seen, ordered, ownsComponents);
            }
        }
        else
        {
            // Not a node of their own, but still configured by the caller: refuse an uncomputable one here,
            // as a node would be refused, rather than inside the parent on its first bar.
            foreach (var component in indicator.Components)
            {
                Indicators.IndicatorContract.RequireComputable(component);
            }
        }

        if (indicator.Source is not null)
        {
            CollectReachable(indicator.Source, seen, ordered, ownsComponents);
        }

        ordered.Add(indicator);
    }
    /// <summary>The published output a multi-output indicator''s slot stands for.</summary>
    private static IndicatorOutput? OutputKeyFor(Indicators.IIndicator indicator, int slot) =>
        GeneratedIndicatorOutputs.OutputsFor(((Indicators.IBuiltInIndicator)indicator).BatchName) is { } keys
        && slot < keys.Count
            ? keys[slot]
            : null;

    internal IndicatorDataSource PrimarySource => Source;

    /// <summary>
    /// The data source, once one has been configured.
    /// </summary>
    /// <remarks>
    /// Deferred rather than a constructor argument, because ConfigureSource takes an IBarSource whose bars
    /// have to be read before a StockData exists to hand over. Asking for it too early is a mistake worth
    /// naming rather than a null reference somewhere downstream.
    /// </remarks>
    /// <exception cref="InvalidOperationException">Thrown when no source has been configured.</exception>
    private IndicatorDataSource Source =>
        _configuredSource ?? (_borrowedHistory is { } borrowed ? HistoryOf(borrowed) : null)
        ?? throw new InvalidOperationException(
            "No data source. Pass one to the constructor, or call ConfigureSource before building.");

    /// <summary>
    /// Configures the symbols to use.
    /// </summary>
    public StockIndicatorBuilder ConfigureSymbols(SymbolOptions? options = null)
    {
        _symbolOptions = options;
        _resolvedSymbols = null;
        _defaultSeriesKey = null;
        return this;
    }

    /// <summary>
    /// Configures data options.
    /// </summary>
    public StockIndicatorBuilder ConfigureData(DataOptions? options = null)
    {
        _dataOptions = options;
        _resolvedTimeframe = null;
        _defaultSeriesKey = null;
        return this;
    }

    /// <summary>
    /// Configures indicators through the catalog lambda.
    /// </summary>
    /// <remarks>
    /// Superseded by the overloads taking indicator objects, where chaining is <c>new Sma(9).Of(rsi)</c>
    /// rather than a captured <see cref="SeriesHandle"/>, and a result is addressed by the object the caller
    /// configured rather than by a handle they had to remember to keep.
    /// </remarks>
    [Obsolete("Pass indicator objects instead: ConfigureIndicators(new Rsi(14), new Sma(9).Of(rsi)). "
        + "This overload will be removed after v2 ships.")]
    public StockIndicatorBuilder ConfigureIndicators(IndicatorOptions? options = null, Action<IndicatorCatalog>? configure = null)
    {
        _indicatorOptions = options ?? new IndicatorOptions();
        _defaultsApplied = false;
        ApplyIndicatorDefaults();
        configure?.Invoke(IndicatorsCatalog);
        return this;
    }

    /// <summary>
    /// Configures indicators with a callback.
    /// </summary>
    [Obsolete("Pass indicator objects instead: ConfigureIndicators(new Rsi(14), new Sma(9).Of(rsi)). "
        + "This overload will be removed after v2 ships.")]
    public StockIndicatorBuilder ConfigureIndicators(Action<IndicatorCatalog> configure)
    {
#pragma warning disable CS0618 // The pair is deprecated together; one calling the other is not a new use.
        return ConfigureIndicators(null, configure);
#pragma warning restore CS0618
    }

    /// <summary>
    /// The signals the run evaluates on every warmed-up bar, as objects rather than names.
    /// </summary>
    /// <remarks>
    /// A signal is a node on the run: the series it reads are computed whether or not they were passed to
    /// <see cref="ConfigureIndicators(Indicators.IIndicator[])"/>, and once built the run reports where each
    /// one fired through <see cref="Indicators.IIndicatorRun.Signals"/> and <c>bar[signal]</c>. Notifications,
    /// auto-trading and the backtest act on those firings.
    /// </remarks>
    /// <exception cref="ArgumentNullException">Thrown when signals, or any of them, is null.</exception>
    public StockIndicatorBuilder ConfigureSignals(params ISignal[] signals)
    {
        if (signals is null) throw new ArgumentNullException(nameof(signals));
        foreach (var signal in signals)
        {
            _configuredSignals.Add(signal ?? throw new ArgumentNullException(nameof(signals), "A signal cannot be null."));
        }

        return this;
    }

    /// <summary>The v1.1.0 signal catalog overload. One per arity, without defaults, so no new call binds to it.</summary>
    [System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
    [Obsolete(LegacySignalApi.Signals, true)]
    public StockIndicatorBuilder ConfigureSignals(SignalOptions? options) =>
        throw LegacySignalApi.Removed(LegacySignalApi.Signals);

    /// <summary>The v1.1.0 signal catalog overload.</summary>
    [System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
    [Obsolete(LegacySignalApi.Signals, true)]
    public StockIndicatorBuilder ConfigureSignals(SignalOptions? options, Action<SignalCatalog>? configure) =>
        throw LegacySignalApi.Removed(LegacySignalApi.Signals);

    /// <summary>The v1.1.0 signal catalog overload.</summary>
    [System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
    [Obsolete(LegacySignalApi.Signals, true)]
    public StockIndicatorBuilder ConfigureSignals(Action<SignalCatalog> configure) =>
        throw LegacySignalApi.Removed(LegacySignalApi.Signals);

    /// <summary>The v1.1.0 backtest entry point.</summary>
    [System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
    [Obsolete(LegacySignalApi.Backtest, true)]
    public BacktestResults Backtest() => throw LegacySignalApi.Removed(LegacySignalApi.Backtest);

    /// <summary>The v1.1.0 backtest entry point.</summary>
    [System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
    [Obsolete(LegacySignalApi.Backtest, true)]
    public BacktestResults Backtest(Action<BacktestOptions>? configure) =>
        throw LegacySignalApi.Removed(LegacySignalApi.Backtest);

    /// <summary>
    /// The signals the run evaluates, from any sequence.
    /// </summary>
    /// <exception cref="ArgumentNullException">Thrown when signals is null.</exception>
    public StockIndicatorBuilder ConfigureSignals(IEnumerable<ISignal> signals)
    {
        if (signals is null) throw new ArgumentNullException(nameof(signals));
        return ConfigureSignals([.. signals]);
    }

    /// <summary>
    /// Where the run sends a signal when it fires.
    /// </summary>
    /// <remarks>
    /// The run dispatches as it publishes: each bar of a live source, before that bar is handed to the caller,
    /// and the last bar of a finite one, which is the present of the history it read. Earlier bars of a
    /// history are not sent - replaying a year of firings into a webhook is not a notification. A channel that
    /// throws does not stop the run; its exception is kept on <see cref="SignalEvent.DispatchFailures"/>.
    /// </remarks>
    public StockIndicatorBuilder ConfigureNotifications(Action<NotificationCatalog>? configure = null)
    {
        configure?.Invoke(Notifications);
        return this;
    }

    /// <summary>
    /// What the run trades when a signal fires.
    /// </summary>
    /// <remarks>
    /// Rules are dispatched on the same bars as notifications: every live bar, and only the last bar of a
    /// finite source, so building over history never places an order for the past. The backtest simulates
    /// these same rules on every bar instead; see <see cref="ConfigureBacktesting"/>.
    /// </remarks>
    public StockIndicatorBuilder ConfigureAutoTrading(Action<AutoTradingCatalog>? configure = null)
    {
        configure?.Invoke(AutoTrading);
        return this;
    }

    /// <summary>
    /// Simulates the auto-trading rules against every bar the run reads.
    /// </summary>
    /// <remarks>
    /// The results are on <see cref="Indicators.IIndicatorRun.Backtest"/>: complete once a finite source has
    /// been read, and the paper results to date on a live one. Nothing is sent to a broker or adapter by the
    /// simulation; a buy rule opens a long (closing a short), a sell rule opens a short (closing a long), and a
    /// close rule closes.
    /// </remarks>
    public StockIndicatorBuilder ConfigureBacktesting(BacktestOptions? options = null)
    {
        _backtestOptions = options ?? new BacktestOptions();
        return this;
    }

    /// <summary>
    /// Configures benchmarking options.
    /// </summary>
    public StockIndicatorBuilder ConfigureBenchmarking(BenchmarkOptions? options = null)
    {
        _benchmarkOptions = options ?? new BenchmarkOptions();
        return this;
    }

    /// <summary>
    /// Configures behavior options.
    /// </summary>
    public StockIndicatorBuilder ConfigureBehavior(Action<BehaviorOptions> configure)
    {
        _requiresRuntime = true;
        configure?.Invoke(Behavior);
        return this;
    }

    /// <summary>
    /// Builds the indicator runtime.
    /// </summary>
    public IndicatorRuntime Build()
    {
        // The runtime Build returns has no signal, notification, auto-trading or backtest node; those run only on
        // the run BuildAsync returns. Building without them would drop them without a word.
        if (_configuredSignals.Count > 0 || _notifications is not null || _autoTrading is not null || _backtestOptions is not null)
        {
            LastExecution = null;
            throw new InvalidOperationException("Signals, notifications, auto-trading and backtesting run on the run "
                + "BuildAsync returns; Build() would ignore them. Call BuildAsync, or remove them from this builder.");
        }

        return BuildRuntime();
    }

    // The runtime under BuildAsync, which wraps it in the signal nodes Build() itself refuses to drop.
    private IndicatorRuntime BuildRuntime()
    {
        if (_executionBackend == IndicatorExecutionBackend.Gpu)
        {
            LastExecution = null;
            throw new NotSupportedException("Required GPU execution is available through BuildAsync only.");
        }
        return Build(System.Buffers.ArrayPool<double>.Shared);
    }

    internal IndicatorRuntime Build(System.Buffers.ArrayPool<double> computePool)
    {
        EnsureDefaults();

        var symbols = ResolveSymbols();
        var timeframe = ResolveDefaultTimeframe();
        var activeSeries = ResolveActiveSeries();
        var streamingOptions = ResolveStreamingOptions(symbols, timeframe);

        return new IndicatorRuntime(
            Source,
            new Dictionary<SeriesHandle, SeriesNode>(Nodes),
            new Dictionary<IndicatorKey, SeriesHandle>(Keys),
            Behavior,
            activeSeries,
            symbols,
            streamingOptions,
            _benchmarkOptions,
            Source.Kind == IndicatorSourceKind.Batch ? NamedSources.ToDictionary(
                pair => new SeriesKey(new SymbolId(pair.Key), timeframe),
                pair => pair.Value.BatchData ?? throw new InvalidOperationException("Batch evaluation requires batch data for named source '"+pair.Key+"'.")) : null,
            computePool);
    }

    /// <summary>
    /// Whether identical indicator computations share one node. On by default.
    /// </summary>
    /// <remarks>
    /// <para>
    /// With this on, asking twice for the same indicator with the same parameters on the same input
    /// returns the same handle and the work happens once. Results are unchanged either way - the graph
    /// is a description of what to compute, and computing it twice produces the same numbers.
    /// </para>
    /// <para>
    /// Turn it off to confirm that a difference in output is not coming from node sharing. It should
    /// never be necessary, and if it ever is, that is a defect worth reporting rather than a setting
    /// worth leaving off.
    /// </para>
    /// </remarks>
    public bool EnableCommonSubexpressionElimination { get; set; } = true;

    internal SeriesHandle AddIndicator(IndicatorSpec spec, SeriesHandle input, SeriesKey seriesKey, IndicatorKey? key)
    {
        // Two requests for the same computation on the same input share one node. The builder already
        // does this for price series in GetOrCreateBaseSeries; without it here, asking for an SMA(20)
        // on the close twice built two nodes and computed it twice. Sharing is safe because a node is
        // a description of a computation rather than a result: evaluation is deterministic, and
        // subscribing to the same handle twice is a no-op (IndicatorRuntime.ActivateSeries is a set).
        //
        // A specification that cannot be compared by value yields no key, and then this behaves as it
        // did before. See IndicatorNodeKey for why that direction is the safe one.
        var nodeKey = EnableCommonSubexpressionElimination
            ? IndicatorNodeKey.TryCreate(seriesKey, input, spec)
            : null;

        if (nodeKey is not null && IndicatorNodes.TryGetValue(nodeKey, out var existing))
        {
            if (key.HasValue)
            {
                Keys[key.Value] = existing;
            }

            return existing;
        }

        var handle = NewHandle();
        Nodes[handle] = SeriesNode.Indicator(seriesKey, input, spec);
        if (key.HasValue)
        {
            Keys[key.Value] = handle;
        }

        if (nodeKey is not null)
        {
            IndicatorNodes[nodeKey] = handle;
        }

        return handle;
    }

    internal SeriesHandle AddFormula(SeriesHandle left, SeriesHandle right, Func<double, double, double> formula)
    {
        var handle = NewHandle();
        Nodes[handle] = SeriesNode.CreateFormula(ResolveSeriesKey(left), left, right, formula);
        return handle;
    }

    internal SeriesHandle AddMultiStockIndicator(IndicatorSpec spec, SeriesHandle stockInput, SeriesHandle marketInput, SeriesKey seriesKey, IndicatorKey? key)
    {
        var handle = NewHandle();
        Nodes[handle] = SeriesNode.MultiStockIndicator(seriesKey, stockInput, marketInput, spec);
        if (key.HasValue)
        {
            Keys[key.Value] = handle;
        }

        return handle;
    }

    internal SeriesHandle GetHandle(IndicatorKey key)
    {
        if (Keys.TryGetValue(key, out var handle))
        {
            return handle;
        }

        throw new InvalidOperationException($"Indicator key '{key}' has not been configured.");
    }

    internal SeriesHandle GetDefaultSeriesHandle()
    {
        var key = ResolveDefaultSeriesKey();
        return GetOrCreateBaseSeries(key);
    }

    internal SeriesHandle GetOrCreateBaseSeries(SeriesKey key)
    {
        if (BaseSeries.TryGetValue(key, out var handle))
        {
            return handle;
        }

        handle = NewHandle();
        BaseSeries[key] = handle;
        Nodes[handle] = SeriesNode.Base(key);
        return handle;
    }

    internal SeriesKey ResolveDefaultSeriesKey()
    {
        if (_defaultSeriesKey.HasValue)
        {
            return _defaultSeriesKey.Value;
        }

        var symbols = ResolveSymbols();
        if (symbols.Count == 0)
        {
            symbols = SymbolDefaults.AllUs;
        }

        var timeframe = ResolveDefaultTimeframe();
        _defaultSeriesKey = new SeriesKey(symbols[0], timeframe);
        return _defaultSeriesKey.Value;
    }

    internal SeriesKey ResolveSeriesKey(SeriesHandle handle)
    {
        if (Nodes.TryGetValue(handle, out var node))
        {
            return node.SeriesKey;
        }

        return ResolveDefaultSeriesKey();
    }

    private void EnsureDefaults()
    {
        _indicatorOptions ??= new IndicatorOptions();
        _dataOptions ??= new DataOptions();
        ResolveDefaultSeriesKey();

        ApplyIndicatorDefaults();
    }

    private void ApplyIndicatorDefaults()
    {
        if (_defaultsApplied)
        {
            return;
        }

        // Default to None for optimal performance - only compute explicitly configured indicators
        var selection = _indicatorOptions?.Selection ?? IndicatorSelection.None();
        IndicatorsCatalog.ApplyDefaults(selection);
        _defaultsApplied = true;
    }

    private IReadOnlyList<SymbolId> ResolveSymbols()
    {
        if (_resolvedSymbols != null)
        {
            return _resolvedSymbols;
        }

        var symbols = _symbolOptions?.Symbols;
        if (symbols != null && symbols.Count > 0)
        {
            _resolvedSymbols = symbols;
            return symbols;
        }

        if (Source.ProviderDefaults != null && Source.ProviderDefaults.TryGetDefaultSymbols(out var defaults)
            && defaults.Count > 0)
        {
            _resolvedSymbols = defaults;
            return defaults;
        }

        if (_symbolOptions?.Universe == SymbolUniverse.All)
        {
            _resolvedSymbols = SymbolDefaults.All;
            return _resolvedSymbols;
        }

        _resolvedSymbols = SymbolDefaults.AllUs;
        return _resolvedSymbols;
    }

    private BarTimeframe ResolveDefaultTimeframe()
    {
        if (_resolvedTimeframe != null)
        {
            return _resolvedTimeframe;
        }

        if (_dataOptions?.Timeframe != null)
        {
            _resolvedTimeframe = _dataOptions.Timeframe;
            return _resolvedTimeframe;
        }

        if (Source.ProviderDefaults != null && Source.ProviderDefaults.TryGetDefaultTimeframe(out var providerTimeframe))
        {
            _resolvedTimeframe = providerTimeframe;
            return providerTimeframe;
        }

        _resolvedTimeframe = BarTimeframe.Tick;
        return _resolvedTimeframe;
    }

    // Every node is active: signals no longer live on this graph, so nothing narrows what it computes.
    private IReadOnlyCollection<SeriesHandle> ResolveActiveSeries() => Nodes.Keys;

    private StreamingOptions? ResolveStreamingOptions(IReadOnlyList<SymbolId> symbols, BarTimeframe timeframe)
    {
        if (Source.Kind != IndicatorSourceKind.Streaming)
        {
            return null;
        }

        if (_dataOptions?.StreamingOptions != null)
        {
            // Clone to avoid mutating caller's options object
            var custom = CloneStreamingOptions(_dataOptions.StreamingOptions);
            custom.Symbols ??= ToSymbolStrings(symbols);
            return custom;
        }

        if (Source.ProviderDefaults != null)
        {
            var providerOptions = Source.ProviderDefaults.CreateStreamingOptions(symbols, timeframe);
            if (providerOptions != null)
            {
                providerOptions.Symbols ??= ToSymbolStrings(symbols);
                return providerOptions;
            }
        }

        return CreateDefaultStreamingOptions(symbols);
    }

    private static StreamingOptions CloneStreamingOptions(StreamingOptions source)
    {
        return new StreamingOptions
        {
            Symbols = source.Symbols,
            Timeframes = source.Timeframes,
            SubscribeTrades = source.SubscribeTrades,
            SubscribeQuotes = source.SubscribeQuotes,
            SubscribeBars = source.SubscribeBars,
            UpdatePolicy = source.UpdatePolicy,
            QuotePriceMode = source.QuotePriceMode,
            OutOfOrderPolicy = source.OutOfOrderPolicy,
            ReorderWindow = source.ReorderWindow,
            MaxBufferSize = source.MaxBufferSize,
            ProcessingMode = source.ProcessingMode,
            BackpressurePolicy = source.BackpressurePolicy,
            MaxPendingMessages = source.MaxPendingMessages,
            IncludeOutputValues = source.IncludeOutputValues,
            IndicatorOptions = source.IndicatorOptions,
            Indicators = source.Indicators
        };
    }

    private static StreamingOptions CreateDefaultStreamingOptions(IReadOnlyList<SymbolId> symbols)
    {
        return new StreamingOptions
        {
            Symbols = ToSymbolStrings(symbols),
            SubscribeTrades = true,
            SubscribeQuotes = false,
            SubscribeBars = false,
            UpdatePolicy = StreamingUpdatePolicy.FinalOnly,
            ProcessingMode = StreamingProcessingMode.Inline,
            IncludeOutputValues = true
        };
    }

    private static IReadOnlyList<string> ToSymbolStrings(IReadOnlyList<SymbolId> symbols)
    {
        var result = new string[symbols.Count];
        for (var i = 0; i < symbols.Count; i++)
        {
            result[i] = symbols[i].Value;
        }
        return result;
    }

    private SeriesHandle NewHandle()
    {
        var handle = new SeriesHandle(_nextId);
        _nextId++;
        return handle;
    }
}
