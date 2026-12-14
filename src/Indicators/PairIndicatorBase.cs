//     Ooples Finance Stock Indicator Library
//     https://ooples.github.io/OoplesFinance.StockIndicators/
//
//     Copyright © Franklin Moormann, 2020-2022
//     cheatcountry@gmail.com
//
//     This library is free software and it uses the Apache 2.0 license
//     so if you are going to re-use or modify my code then I just ask
//     that you include my copyright info and my contact info in a comment

namespace OoplesFinance.StockIndicators.Indicators;

/// <summary>
/// The arithmetic of an indicator that reads two series at once.
/// </summary>
/// <remarks>
/// Created once per run by <see cref="PairIndicatorBase.CreatePairState"/> and never shared between runs.
/// </remarks>
public interface IPairIndicatorState
{
    /// <summary>Returns the state to how it was before any bar arrived.</summary>
    void Reset();

    /// <summary>Takes this bar's value of each input series and returns this bar's value.</summary>
    double Update(double first, double second);
}

/// <summary>
/// An indicator that reads two series at once, such as one series measured against another.
/// </summary>
/// <remarks>
/// <para>
/// Multi-input is the third of the three relationships between indicators, beside input substitution
/// (<c>new Sma(9).Of(rsi)</c>) and component substitution (<c>new BollingerBands(20, 2, new Hma(20))</c>):
/// <c>new Correlation(60).Of(first, second)</c>.
/// </para>
/// <para>
/// The two inputs are components of this indicator, so they are nodes in the same graph as everything else:
/// each is computed once for the run however many indicators read it, history and a live feed drive them
/// the same way, and either can be a caller's own indicator. Each input contributes its primary series.
/// </para>
/// </remarks>
public abstract class PairIndicatorBase : IndicatorBase
{
    /// <summary>The first input series, or <see langword="null"/> before <see cref="Of(IIndicator, IIndicator)"/>.</summary>
    public IIndicator? First => Components.Count == 2 ? Components[0] : null;

    /// <summary>The second input series, or <see langword="null"/> before <see cref="Of(IIndicator, IIndicator)"/>.</summary>
    public IIndicator? Second => Components.Count == 2 ? Components[1] : null;

    /// <inheritdoc/>
    /// <remarks>
    /// The indicator's own warm-up counted from the later of its two inputs becoming meaningful, so a live
    /// source pulls enough history for the whole chain.
    /// </remarks>
    public sealed override int WarmupBars =>
        OwnWarmupBars + Math.Max(First?.WarmupBars ?? 0, Second?.WarmupBars ?? 0);

    /// <summary>Bars this indicator needs once both inputs are meaningful.</summary>
    protected virtual int OwnWarmupBars => 0;

    /// <summary>
    /// Reads <paramref name="first"/> and <paramref name="second"/> instead of the bars.
    /// </summary>
    /// <exception cref="ArgumentNullException">Thrown when either input is null.</exception>
    /// <exception cref="InvalidOperationException">Thrown when either input is computed from this indicator.</exception>
    public PairIndicatorBase Of(IIndicator first, IIndicator second)
    {
        if (first is null) throw new ArgumentNullException(nameof(first));
        if (second is null) throw new ArgumentNullException(nameof(second));

        if (Reads(first, this) || Reads(second, this))
        {
            throw new InvalidOperationException(
                "An indicator cannot read a series that is computed from itself.");
        }

        Uses(first, second);
        return this;
    }

    /// <summary>Creates the arithmetic. Called once per run, never shared between runs.</summary>
    protected abstract IPairIndicatorState CreatePairState();

    /// <inheritdoc/>
    /// <exception cref="InvalidOperationException">Thrown when the inputs were never set with Of(first, second).</exception>
    protected internal sealed override object? CreateState()
    {
        if (Components.Count != 2)
        {
            throw new InvalidOperationException(
                GetType().Name + " reads two series: call Of(first, second) before configuring it.");
        }

        var state = CreatePairState() ?? throw new InvalidOperationException(
            GetType().Name + ".CreatePairState returned null.");
        return new PairState(state);
    }

    // Walks both the Source chain and the components, since either can close a loop back to this indicator.
    private static bool Reads(IIndicator candidate, IIndicator target)
    {
        var pending = new Stack<IIndicator>();
        var seen = new HashSet<IIndicator>(IndicatorIdentity.Comparer);
        pending.Push(candidate);
        while (pending.Count > 0)
        {
            var next = pending.Pop();
            if (ReferenceEquals(next, target)) return true;
            if (!seen.Add(next)) continue;
            if (next.Source is { } source) pending.Push(source);
            foreach (var component in next.Components) pending.Push(component);
        }

        return false;
    }

    private sealed class PairState(IPairIndicatorState inner) : IComposedIndicatorState, IDisposable
    {
        public void Reset() => inner.Reset();

        public double Update(in Bar bar, ReadOnlySpan<double> components) => inner.Update(components[0], components[1]);

        public void Dispose() => (inner as IDisposable)?.Dispose();
    }
}

/// <summary>
/// Pearson correlation of two series over a rolling window.
/// </summary>
/// <remarks>
/// <para>
/// <c>new Correlation(60).Of(first, second)</c>. Reads 0 until the window is full, and 0 for a window in
/// which either series is flat, where the correlation is undefined. The coefficient is computed from exact
/// window moments and rounds once, so it does not drift as bars roll through the window.
/// </para>
/// </remarks>
public sealed class Correlation : PairIndicatorBase, IMomentumIndicator
{
    /// <summary>Creates a rolling correlation over <paramref name="length"/> bars.</summary>
    /// <remarks>
    /// The length has no default: a correlation reads two series, so it cannot be built and run on its own the way
    /// an indicator with an all-default constructor can. It needs <see cref="PairIndicatorBase.Of(IIndicator, IIndicator)"/>.
    /// </remarks>
    /// <exception cref="ArgumentOutOfRangeException">Thrown when length is below 2.</exception>
    public Correlation(int length)
    {
        if (length < 2) throw new ArgumentOutOfRangeException(nameof(length), "A correlation needs at least two points.");
        Length = length;
    }

    /// <summary>The window length in bars.</summary>
    public int Length { get; }

    /// <inheritdoc/>
    protected override int OwnWarmupBars => Length - 1;

    /// <inheritdoc/>
    protected override IPairIndicatorState CreatePairState() => new State(Length);

    private sealed class State(int length) : IPairIndicatorState
    {
        private readonly PairStatisticsWindow _window = new(length);

        public void Reset() => _window.Reset();

        public double Update(double first, double second)
        {
            _window.Add(first, second);
            return _window.Read(0, flatZero: true) ?? 0;
        }
    }
}
