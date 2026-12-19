//     Ooples Finance Stock Indicator Library
//     https://ooples.github.io/OoplesFinance.StockIndicators/
//
//     Copyright © Franklin Moormann, 2020-2022
//     cheatcountry@gmail.com
//
//     This library is free software and it uses the Apache 2.0 license
//     so if you are going to re-use or modify my code then I just ask
//     that you include my copyright info and my contact info in a comment

using OoplesFinance.StockIndicators.Builder;
using OoplesFinance.StockIndicators.Builder.Backtest;
using OoplesFinance.StockIndicators.Builder.Signals;

namespace OoplesFinance.StockIndicators.Indicators;

/// <summary>
/// What a configured set of indicators produced over a source.
/// </summary>
/// <remarks>
/// <para>
/// Finite snapshot replay requires Full history configuration; LatestOnly retains completed series and
/// the latest snapshot. Live sources enumerate new snapshots in either mode. There is
/// no string indexer, deliberately: a series is addressed by the indicator object the caller configured, or by
/// one of its typed output members.
/// </para>
/// </remarks>
public interface IIndicatorRun : IAsyncEnumerable<IBarSnapshot>, IDisposable
{
    /// <summary>The series this indicator published.</summary>
    /// <exception cref="ArgumentNullException">Thrown when indicator is null.</exception>
    /// <exception cref="KeyNotFoundException">Thrown when the indicator was not configured on this run.</exception>
    ReadOnlySpan<double> this[IIndicator indicator] { get; }

    /// <summary>One of an indicator's published series.</summary>
    /// <exception cref="ArgumentNullException">Thrown when output is null.</exception>
    /// <exception cref="KeyNotFoundException">Thrown when the output's indicator was not configured.</exception>
    ReadOnlySpan<double> this[IIndicatorOutput output] { get; }

    /// <summary>How many bars were read.</summary>
    int BarCount { get; }

    /// <summary>Whether the source has run out, which a live one never does.</summary>
    bool IsComplete { get; }

    /// <summary>The most recent bar and what every indicator made of it.</summary>
    /// <exception cref="InvalidOperationException">Thrown before any bar has arrived.</exception>
    IBarSnapshot Latest { get; }

    /// <summary>Every firing of a configured signal, in bar order.</summary>
    /// <remarks>
    /// Complete for a finite source when the run is handed back; for a live one, everything fired on the bars
    /// enumerated so far. Empty when no signal was configured.
    /// </remarks>
    IReadOnlyList<SignalEvent> Signals { get; }

    /// <summary>The simulated results of the auto-trading rules over the bars read.</summary>
    /// <remarks>Final once a finite source has been read; the paper results to date on a live one.</remarks>
    /// <exception cref="InvalidOperationException">Thrown when no backtest was configured.</exception>
    BacktestResults Backtest { get; }
}

/// <summary>
/// A run over a finite source, computed in full before it is handed back.
/// </summary>
/// <remarks>
/// Owns completed series and retained history. Eligible fused pilot plans produce these directly;
/// other runs retain the evaluator runtime. Both routes preserve the existing numerical contracts
/// and keep published snapshots alive after disposal without exposing pooled buffers.
/// </remarks>
internal sealed class IndicatorRun : IIndicatorRun
{
    private Dictionary<IIndicatorOutput, double[]>? _series;
    // A fast run holds each configured indicator's series by position. Reading one is a walk over a handful
    // of references; the dictionary the snapshots share is built only if a snapshot is asked for.
    private readonly IIndicator[]? _indicators;
    private readonly double[][][]? _outputs;
    /// <summary>
    /// True when the run computed its built-ins through the general batch evaluator, the route every
    /// direct path is held to; false when a direct path produced the series.
    /// </summary>
    /// <remarks>
    /// The name predates the removal of the legacy runtime; it is renamed <c>UsedEvaluator</c> in the
    /// follow-up series that replaces <c>ConfigureBehavior</c>, which rewrites the tests that read it.
    /// </remarks>
    internal bool HasLegacyRuntime { get; }
    // Series already own their arrays. Transferring their dictionary retains neither
    // this run nor its runtime/history, and does not copy the output payload again.
    internal IIndicatorRun AsLatestOnly() => new LatestOnlyIndicatorRun(Series, BarCount, BarCount == 0 ? null : Latest);

    internal IndicatorRun(IIndicator[] indicators, double[][][] outputs, IReadOnlyList<Bar> bars, int warmupRequired)
    {
        _indicators = indicators;
        _outputs = outputs;
        _bars = bars;
        _warmupRequired = warmupRequired;
        BarCount = bars.Count;
    }

    private Dictionary<IIndicatorOutput, double[]> Series => _series ??= SeriesOf(_indicators ?? [], _outputs ?? []);

    /// <summary>Every published series of a positional result, keyed by its output.</summary>
    internal static Dictionary<IIndicatorOutput, double[]> SeriesOf(IIndicator[] indicators, double[][][] outputs)
    {
        var series = new Dictionary<IIndicatorOutput, double[]>();
        for (var i = 0; i < indicators.Length; i++)
            for (var slot = 0; slot < outputs[i].Length; slot++)
                series[indicators[i].Outputs[slot]] = outputs[i][slot];
        return series;
    }
    private readonly IReadOnlyList<Bar> _bars;
    private readonly int _warmupBarsSeen, _warmupRequired;

    internal IndicatorRun(Dictionary<IIndicatorOutput, double[]> series,
        IReadOnlyList<Bar> bars, int warmupBarsSeen, int warmupRequired, bool usedEvaluator = false)
    {
        HasLegacyRuntime = usedEvaluator;
        _series = series;
        _bars = bars;
        _warmupBarsSeen = warmupBarsSeen; _warmupRequired = warmupRequired;
        BarCount = bars.Count;
    }

    /// <inheritdoc/>
    public ReadOnlySpan<double> this[IIndicator indicator]
    {
        get
        {
            if (indicator is null) throw new ArgumentNullException(nameof(indicator));

            // A single-output indicator is its own output, which is what lets run[rsi] work without the
            // caller naming one. A multi-output indicator names the series it stands for, because the batch's
            // key order does not always publish that one first: Outputs[0] is the efficiency ratio on Kaufman's
            // adaptive average and the positive directional indicator on the average directional index.
            return this[IndicatorContract.PrimaryOutput(indicator)];
        }
    }

    /// <inheritdoc/>
    public ReadOnlySpan<double> this[IIndicatorOutput output] => SeriesArray(output);

    /// <summary>
    /// The array a published series is held in, not a copy of it. Internal: the comparison benchmarks read
    /// it so that their arm does not pay for a copy the competitor's arm, which fills its caller's array,
    /// never makes. A flag series may be one that other runs share, so it is only ever read.
    /// </summary>
    internal double[] SeriesArray(IIndicatorOutput output)
    {
        if (output is null) throw new ArgumentNullException(nameof(output));

        if (_series is null && _indicators is { } indicators && _outputs is { } outputs)
        {
            var owner = output.Indicator;
            for (var i = 0; i < indicators.Length; i++)
                if (ReferenceEquals(indicators[i], owner) && (uint)output.Slot < (uint)outputs[i].Length
                    && ReferenceEquals(owner.Outputs[output.Slot], output))
                    return outputs[i][output.Slot];
        }

        if (!Series.TryGetValue(output, out var values))
        {
            throw new KeyNotFoundException(
                "That series was not configured on this run. Pass the indicator to ConfigureIndicators "
                + "before reading it.");
        }

        return values;
    }

    /// <inheritdoc/>
    public int BarCount { get; }

    /// <inheritdoc/>
    public bool IsComplete => true;

    /// <inheritdoc/>
    public IBarSnapshot Latest => BarCount > 0
        ? new BarSnapshot(_bars[BarCount - 1], BarCount - 1, Series, IsWarmedUp(BarCount - 1))
        : throw new InvalidOperationException("No bars have arrived yet.");

    /// <summary>
    /// Every bar in order, so a loop over history reads exactly like a loop over a live feed.
    /// </summary>
    /// <remarks>
    /// A finite run has already computed everything by the time it is handed back, so this replays what it
    /// holds rather than doing work. The loop ends, which is what history means.
    /// </remarks>
    public async IAsyncEnumerator<IBarSnapshot> GetAsyncEnumerator(
        CancellationToken cancellationToken = default)
    {
        for (var i = 0; i < BarCount; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            yield return new BarSnapshot(_bars[i], i, Series, IsWarmedUp(i));
        }

        await Task.CompletedTask.ConfigureAwait(false);
    }

    /// <inheritdoc/>
    public IReadOnlyList<SignalEvent> Signals => NoSignals.Events;

    /// <inheritdoc/>
    public BacktestResults Backtest => throw NoSignals.NoBacktest();

    /// <inheritdoc/>
    public void Dispose()
    {
        // The run owns arrays only; nothing is pooled or held open.
    }

    private bool IsWarmedUp(int index) => _warmupBarsSeen + index + 1 >= _warmupRequired
        && Series.Values.All(values => !double.IsNaN(values[index]));
}
