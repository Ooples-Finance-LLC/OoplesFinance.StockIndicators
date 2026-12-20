//     Ooples Finance Stock Indicator Library
//     https://ooples.github.io/OoplesFinance.StockIndicators/
//
//     Copyright © Franklin Moormann, 2020-2022
//     cheatcountry@gmail.com
//
//     This library is free software and it uses the Apache 2.0 license
//     so if you are going to re-use or modify my code then I just ask
//     that you include my copyright info and my contact info in a comment

using OoplesFinance.StockIndicators.Validation;

namespace OoplesFinance.StockIndicators.Indicators;

/// <summary>
/// The arithmetic of an indicator that reads two series at once.
/// </summary>
/// <remarks>
/// Created by <see cref="PairIndicatorBase.CreatePairState"/> for each run, and never shared between runs. The
/// builder may also create one to check the indicator can run, and dispose it unused.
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
    /// source pulls enough history for the whole chain. An input that needs w bars is meaningful from the
    /// w-th bar, which is also the first of the bars this indicator needs, so the two overlap by one. An input
    /// whose startup contract lets it publish NaN before its warm-up (<see cref="IndicatorStartupPolicy.NaN"/>
    /// or <see cref="IndicatorStartupPolicy.FiniteOrNaN"/>) may still be NaN on its w-th bar, so it is only
    /// counted meaningful from the bar after, and there is no overlap. A pair that itself declares such a
    /// startup contract reports the index of its first meaningful bar, as the contract requires, rather than
    /// the count of bars up to and including it.
    /// </remarks>
    public sealed override int WarmupBars
    {
        get
        {
            // Pairs of pairs that share inputs would otherwise walk each shared input once per path, which
            // grows exponentially with depth. One walk remembers each pair it has measured; the memory is
            // dropped when the outermost read returns, so rebinding an input with Of is seen by the next read.
            var outermost = _walk is null;
            var walk = _walk ??= new Dictionary<PairIndicatorBase, int>(SameNode.Instance);
            try
            {
                if (walk.TryGetValue(this, out var known)) return known;
                var measured = MeasureWarmup();
                walk[this] = measured;
                return measured;
            }
            finally
            {
                if (outermost) _walk = null;
            }
        }
    }

    [ThreadStatic]
    private static Dictionary<PairIndicatorBase, int>? _walk;

    /// <summary>Compares pairs by identity: two equal-looking pairs over different inputs are different nodes.</summary>
    private sealed class SameNode : IEqualityComparer<PairIndicatorBase>
    {
        internal static readonly SameNode Instance = new();

        public bool Equals(PairIndicatorBase? x, PairIndicatorBase? y) => ReferenceEquals(x, y);

        public int GetHashCode(PairIndicatorBase obj) => System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(obj);
    }

    private int MeasureWarmup()
    {
        var first = First;
        var second = Second;
        var inputs = first is null ? 0 : MeaningfulFrom(first);
        // One input read twice is walked once, so a pair built from itself does not double the walk.
        if (second is not null && !ReferenceEquals(first, second)) inputs = Math.Max(inputs, MeaningfulFrom(second));
        var own = Math.Max(0, OwnWarmupBars);
        // Bars until this pair's own value is meaningful: from the later input on, its own window overlaps
        // that input's first meaningful bar. Saturates rather than overflowing, as other composites do.
        var needed = own == 0 ? Math.Max(0L, inputs) : Math.Max(1L, inputs) + own - 1;
        // A pair whose own startup contract publishes NaN until then must be finite from WarmupBars on and
        // NaN before it, so its warm-up is the index of that first meaningful bar, one less than the count.
        if (needed > 0 && StartsUpWithNaN(this)) needed--;
        return (int)Math.Min(int.MaxValue, needed);
    }

    /// <summary>Whether an indicator's startup contract lets its primary series be NaN before its warm-up.</summary>
    private static bool StartsUpWithNaN(IIndicator indicator)
    {
        if (indicator is not IIndicatorStartupContract startup) return false;
        var primary = indicator is IPrimaryOutputIndicator named ? named.PrimaryOutput : indicator.Outputs[0];
        return startup.StartupPolicy(primary.Slot) != IndicatorStartupPolicy.Finite;
    }

    /// <summary>How many bars an input needs before its primary series is certainly meaningful.</summary>
    private static long MeaningfulFrom(IIndicator input)
    {
        long warmup = Math.Max(0, input.WarmupBars);
        return warmup > 0 && StartsUpWithNaN(input) ? warmup + 1 : warmup;
    }

    /// <summary>Bars of meaningful input this indicator needs before its own value is meaningful.</summary>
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

        if (IndicatorGraph.Reads(first, this) || IndicatorGraph.Reads(second, this))
        {
            throw new InvalidOperationException(
                "An indicator cannot read a series that is computed from itself.");
        }

        Uses(first, second);
        return this;
    }

    /// <summary>Creates the arithmetic for one run, never shared between runs. May also be called for a check.</summary>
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

        if (Source is not null)
        {
            // The single-input Of() is inherited but the arithmetic reads only the two inputs, so a source
            // would be pulled through the run and then ignored.
            throw new InvalidOperationException(
                GetType().Name + " reads its two series from Of(first, second); it cannot also take Of(source).");
        }

        var state = CreatePairState() ?? throw new InvalidOperationException(
            GetType().Name + ".CreatePairState returned null.");
        return new PairState(state);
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
    /// A correlation reads two series, so even with every default it cannot run on its own: it needs
    /// <see cref="PairIndicatorBase.Of(IIndicator, IIndicator)"/>.
    /// </remarks>
    /// <exception cref="ArgumentOutOfRangeException">Thrown when length is below 2.</exception>
    public Correlation(int length = 20)
    {
        if (length < 2) throw new ArgumentOutOfRangeException(nameof(length), "A correlation needs at least two points.");
        Length = length;
    }

    /// <summary>The window length in bars.</summary>
    public int Length { get; }

    /// <inheritdoc/>
    protected override int OwnWarmupBars => Length;

    /// <inheritdoc cref="PairIndicatorBase.Of(IIndicator, IIndicator)"/>
    /// <remarks>Returns the correlation itself, so a fluent chain keeps <see cref="Length"/>.</remarks>
    public new Correlation Of(IIndicator first, IIndicator second)
    {
        base.Of(first, second);
        return this;
    }

    /// <inheritdoc/>
    protected override IPairIndicatorState CreatePairState() => new State(Length);

    private sealed class State(int length) : IPairIndicatorState
    {
        private readonly PairStatisticsWindow _window = new(length);

        public void Reset() => _window.Reset();

        public double Update(double first, double second)
        {
            // An input may publish NaN while it starts up, and an input's own arithmetic can overflow to an
            // infinity. Neither bar has a pair to measure, so the window starts again from the next bar that
            // has both values, as it would on the input's first bar.
            if (double.IsNaN(first) || double.IsNaN(second) || double.IsInfinity(first) || double.IsInfinity(second))
            {
                _window.Reset();
                return 0;
            }

            _window.Add(first, second);
            return _window.Read(0, flatZero: true) ?? 0;
        }
    }
}
