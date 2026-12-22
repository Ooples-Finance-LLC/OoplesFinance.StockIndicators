//     Ooples Finance Stock Indicator Library
//     https://ooples.github.io/OoplesFinance.StockIndicators/
//
//     Copyright © Franklin Moormann, 2020-2022
//     cheatcountry@gmail.com
//
//     This library is free software and it uses the Apache 2.0 license
//     so if you are going to re-use or modify my code then I just ask
//     that you include my copyright info and my contact info in a comment

using OoplesFinance.StockIndicators.Streaming;

namespace OoplesFinance.StockIndicators.Indicators;

/// <summary>
/// An indicator that reads a second, named bar source next to the run's own bars: a stock against a
/// market index, say.
/// </summary>
/// <remarks>
/// <para>
/// The second source is registered on the builder with
/// <see cref="Builder.StockIndicatorBuilder.AddDataSource(string, IBarSource)"/> under the name this
/// indicator gives as <see cref="SecondSource"/>. Its bars are paired with the run's bars by time, not by
/// position: two feeds rarely share every bar, and pairing the tenth bar of one with the tenth bar of the
/// other is a different question the moment either skips one.
/// </para>
/// <para>
/// The run publishes one finite value per bar of its own source. A bar that has no second-source bar to be
/// paired with under <see cref="Alignment"/> and <see cref="MaximumSecondSourceAge"/> fails the build, naming
/// the bar, rather than leaving a gap in the series.
/// </para>
/// </remarks>
public interface ISecondSourceIndicator : IIndicator
{
    /// <summary>The name the second source was registered under.</summary>
    string SecondSource { get; }

    /// <summary>
    /// Which second-source bar a bar of the run is paired with: one at exactly the same time
    /// (<see cref="SeriesAlignmentPolicy.Strict"/>), or the latest one at or before it
    /// (<see cref="SeriesAlignmentPolicy.LastKnown"/>).
    /// </summary>
    SeriesAlignmentPolicy Alignment { get; }

    /// <summary>
    /// How old a <see cref="SeriesAlignmentPolicy.LastKnown"/> second-source bar may be and still be
    /// paired. Null places no limit.
    /// </summary>
    TimeSpan? MaximumSecondSourceAge { get; }
}

/// <summary>
/// The built-in indicators that read a second named source.
/// </summary>
/// <remarks>
/// <para>
/// Each is driven by its multi-series streaming state, the arithmetic the live multi-series engine runs, so
/// a finite run and a live feed answer from one implementation. Callers cannot derive from it: the pairing is
/// part of the library's contract, not an extension point, and a build refuses any other
/// <see cref="ISecondSourceIndicator"/>.
/// </para>
/// <para>
/// A length below one is read as one, exactly as the batch calculation each one reproduces reads it.
/// </para>
/// </remarks>
public abstract class SecondSourceIndicatorBase : ISecondSourceIndicator, IPrimaryOutputIndicator
{
    private readonly IIndicatorOutput[] _outputs;

    private protected SecondSourceIndicatorBase(string secondSource, int outputCount, SeriesAlignmentPolicy alignment,
        TimeSpan? maximumSecondSourceAge)
    {
        if (string.IsNullOrWhiteSpace(secondSource))
            throw new ArgumentException("Name the second source this indicator reads.", nameof(secondSource));
        if (!Enum.IsDefined(typeof(SeriesAlignmentPolicy), alignment))
            throw new ArgumentOutOfRangeException(nameof(alignment));
        if (maximumSecondSourceAge < TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(maximumSecondSourceAge), "An age cannot be negative.");
        if (maximumSecondSourceAge is not null && alignment == SeriesAlignmentPolicy.Strict)
            throw new ArgumentException("A strict pairing only takes a bar at the same time, so an age limit cannot "
                + "apply; pass SeriesAlignmentPolicy.LastKnown with it.", nameof(maximumSecondSourceAge));

        SecondSource = secondSource;
        Alignment = alignment;
        MaximumSecondSourceAge = maximumSecondSourceAge;
        _outputs = new IIndicatorOutput[outputCount];
        for (var i = 0; i < outputCount; i++) _outputs[i] = new IndicatorOutputHandle(this, i);
    }

    /// <inheritdoc/>
    public string SecondSource { get; }

    /// <inheritdoc/>
    public SeriesAlignmentPolicy Alignment { get; }

    /// <inheritdoc/>
    public TimeSpan? MaximumSecondSourceAge { get; }

    /// <summary>Always null: a second-source indicator reads the run's bars and its second source directly.</summary>
    public IIndicator? Source => null;

    /// <inheritdoc/>
    public IReadOnlyList<IIndicatorOutput> Outputs => _outputs;

    /// <inheritdoc/>
    public IReadOnlyList<IIndicator> Components => [];

    /// <inheritdoc/>
    public abstract int WarmupBars { get; }

    /// <inheritdoc/>
    public IIndicatorOutput PrimaryOutput => _outputs[0];

    /// <summary>The keys the state publishes, in output-slot order.</summary>
    private protected abstract string[] OutputKeys { get; }

    /// <summary>A fresh state reading <paramref name="primary"/> against <paramref name="second"/>.</summary>
    private protected abstract IMultiSeriesIndicatorState CreateState(SeriesKey primary, SeriesKey second);

    /// <summary>Refuses an average the library does not define, when the indicator is created.</summary>
    private protected static MovingAvgType RequireDefined(MovingAvgType maType) =>
        Enum.IsDefined(typeof(MovingAvgType), maType) ? maType
            : throw new ArgumentOutOfRangeException(nameof(maType), maType, "Pick a defined moving-average type.");

    /// <summary>The output keys in slot order, for the validation references.</summary>
    internal IReadOnlyList<string> ValidationOutputKeys => OutputKeys;

    /// <summary>
    /// The state's constructor arguments by parameter name, for the independent multi-series reference.
    /// </summary>
    internal abstract IReadOnlyDictionary<string, object?> FormulaParameters { get; }

    /// <summary>A fresh state over two validation keys; the caller disposes it.</summary>
    internal IMultiSeriesIndicatorState CreateValidationState(SeriesKey primary, SeriesKey second) =>
        CreateState(primary, second);

    /// <summary>
    /// Computes every output over the run's bars, pairing each with the second source's bars by time.
    /// </summary>
    internal double[][] CalculateHistory(IReadOnlyList<Bar> bars, IReadOnlyList<Bar> second)
    {
        var primaryKey = new SeriesKey(SecondSourceHistory.PrimarySymbolFor(SecondSource), SecondSourceHistory.Timeframe);
        var secondKey = new SeriesKey(SecondSource, SecondSourceHistory.Timeframe);
        var state = CreateState(primaryKey, secondKey);
        try
        {
            return SecondSourceHistory.Compute(state, primaryKey, secondKey, bars, second, Alignment, MaximumSecondSourceAge,
                OutputKeys, GetType().Name);
        }
        catch (Validation.IndicatorOutputException error)
        {
            // The state names its own type; the caller configured this indicator.
            throw new Validation.IndicatorOutputException(this, error.OutputSlot, error.BarIndex, error.Value, error.Policy);
        }
        finally
        {
            (state as IDisposable)?.Dispose();
        }
    }
}

/// <summary>
/// Drives a multi-series state over two finite bar series paired by time.
/// </summary>
internal static class SecondSourceHistory
{
    internal const string PrimarySymbol = "PRIMARY";

    /// <summary>
    /// The key the run's own bars go under: never the second source's, which series keys compare ignoring case,
    /// or the two series would be merged into one.
    /// </summary>
    internal static string PrimarySymbolFor(string secondSource) =>
        string.Equals(secondSource, PrimarySymbol, StringComparison.OrdinalIgnoreCase) ? PrimarySymbol + "_RUN" : PrimarySymbol;
    internal static readonly BarTimeframe Timeframe = BarTimeframe.Days(1);

    /// <summary>
    /// Every output of <paramref name="state"/> over <paramref name="bars"/>, one value per bar.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The two series are merged in time order the way a live multi-series feed delivers them: every
    /// second-source bar at or before a bar of the run is applied first, then that bar. Where the two share
    /// every timestamp this is the sequence the aligned batch calculation applies, so the values are identical
    /// to it; where they do not, <paramref name="alignment"/> decides what a bar is paired with.
    /// </para>
    /// <para>
    /// The whole pair - domain, order and pairing - is checked before the state sees a bar, so a problem late
    /// in either series cannot leave a partial answer or a half-advanced state behind.
    /// </para>
    /// </remarks>
    /// <exception cref="ArgumentException">Thrown when either series is out of order, or a bar has nothing to
    /// pair with.</exception>
    /// <exception cref="ArgumentOutOfRangeException">Thrown when a bar is outside the state's input domain.</exception>
    internal static double[][] Compute(IMultiSeriesIndicatorState state, SeriesKey primaryKey, SeriesKey secondKey,
        IReadOnlyList<Bar> bars, IReadOnlyList<Bar> second, SeriesAlignmentPolicy alignment, TimeSpan? maximumAge,
        IReadOnlyList<string> keys, string name)
    {
        var domains = state as Validation.IMultiSeriesInputDomainContract;
        ValidateSeries(bars, domains?.PrimaryInputDomain, nameof(bars));
        ValidateSeries(second, domains?.BenchmarkInputDomain, nameof(second));
        for (int i = 0, next = 0; i < bars.Count; i++)
        {
            while (next < second.Count && second[next].Time <= bars[i].Time) next++;
            RequirePairing(bars[i], i, next == 0 ? null : second[next - 1].Time, secondKey.Symbol, alignment, maximumAge);
        }

        var results = new double[keys.Count][];
        for (var slot = 0; slot < results.Length; slot++) results[slot] = new double[bars.Count];

        state.Reset();
        var store = new SeriesStore();
        var context = new MultiSeriesContext(store, alignment, maximumAge);
        for (int i = 0, next = 0; i < bars.Count; i++)
        {
            while (next < second.Count && second[next].Time <= bars[i].Time)
            {
                var secondBar = ToOhlcv(second[next], secondKey);
                store.Update(secondKey, secondBar);
                state.Update(context, secondKey, secondBar, isFinal: true, includeOutputs: false);
                next++;
            }

            var bar = ToOhlcv(bars[i], primaryKey);
            store.Update(primaryKey, bar);
            var result = state.Update(context, primaryKey, bar, isFinal: true, includeOutputs: keys.Count > 1);
            if (!result.HasValue)
                throw new InvalidOperationException(name + " published no value for paired bar " + i + ".");

            results[0][i] = result.Value;
            for (var slot = 1; slot < results.Length; slot++)
            {
                results[slot][i] = result.Outputs is not null && result.Outputs.TryGetValue(keys[slot], out var value)
                    ? value
                    : throw new InvalidOperationException(name + " did not publish its " + keys[slot] + " output.");
            }
        }

        return results;
    }

    // Every bar of the run publishes a finite value, so a bar with nothing to pair with is refused by name rather
    // than published as a gap: a series that silently skips the days one feed is missing answers a different
    // question from the one asked.
    private static void RequirePairing(in Bar bar, int index, DateTime? latestSecond, string secondName,
        SeriesAlignmentPolicy alignment, TimeSpan? maximumAge)
    {
        string? problem = null;
        if (latestSecond is not { } paired)
            problem = "has no bar of '" + secondName + "' at or before it";
        else if (alignment == SeriesAlignmentPolicy.Strict && (paired != bar.Time || paired.Kind != bar.Time.Kind))
            problem = "has no bar of '" + secondName + "' at the same time; pass SeriesAlignmentPolicy.LastKnown "
                + "to pair it with the latest earlier one";
        else if (paired.Kind != bar.Time.Kind)
            problem = "would be paired with a bar of '" + secondName + "' whose timestamp is of another kind";
        else if (maximumAge is { } age && bar.Time - paired > age)
            problem = "would be paired with a bar of '" + secondName + "' older than " + age;
        if (problem is not null)
            throw new ArgumentException("Bar " + index + " at "
                + bar.Time.ToString("o", System.Globalization.CultureInfo.InvariantCulture) + " " + problem + ".", "bars");
    }

    private static OhlcvBar ToOhlcv(in Bar bar, SeriesKey key) =>
        new(key.Symbol, key.Timeframe, bar.Time, bar.Time, bar.Open, bar.High, bar.Low, bar.Close, bar.Volume, isFinal: true);

    private static void ValidateSeries(IReadOnlyList<Bar> bars, Validation.IndicatorInputDomain? domain, string name)
    {
        for (var i = 0; i < bars.Count; i++)
        {
            var bar = bars[i];
            Validation.IndicatorInputDomain.Finite.Validate(bar);
            domain?.Validate(bar);
            if (i > 0 && (bar.Time <= bars[i - 1].Time || bar.Time.Kind != bars[i - 1].Time.Kind))
                throw new ArgumentException("Paired series must be strictly increasing in time with one timestamp kind "
                    + "(bar " + i + ").", name);
        }
    }
}

/// <summary>
/// Relative Strength (RSMK): the smoothed change in the log ratio of the run's close to the second
/// source's close over <see cref="Length"/> bars, times 100.
/// </summary>
public sealed class Rsmk : SecondSourceIndicatorBase, IMomentumIndicator
{
    /// <summary>Creates the indicator reading <paramref name="secondSource"/>.</summary>
    /// <exception cref="ArgumentException">Thrown when secondSource is empty.</exception>
    public Rsmk(string secondSource, int length = 90, int smoothLength = 3,
        MovingAvgType maType = MovingAvgType.ExponentialMovingAverage,
        SeriesAlignmentPolicy alignment = SeriesAlignmentPolicy.Strict, TimeSpan? maximumSecondSourceAge = null)
        : base(secondSource, 1, alignment, maximumSecondSourceAge)
    {
        Length = length;
        SmoothLength = smoothLength;
        MaType = RequireDefined(maType);
    }

    /// <summary>The look-back of the log-ratio change.</summary>
    public int Length { get; }

    /// <summary>The smoothing length.</summary>
    public int SmoothLength { get; }

    /// <summary>The smoothing average.</summary>
    public MovingAvgType MaType { get; }

    /// <inheritdoc/>
    public override int WarmupBars => Math.Max(1, Length) + Math.Max(1, SmoothLength);

    private protected override string[] OutputKeys => ["Rsmk"];

    internal override IReadOnlyDictionary<string, object?> FormulaParameters => new Dictionary<string, object?>
    {
        ["maType"] = MaType, ["length"] = Length, ["smoothLength"] = SmoothLength,
    };

    private protected override IMultiSeriesIndicatorState CreateState(SeriesKey primary, SeriesKey second) =>
        new RSMKIndicatorState(primary, second, MaType, Length, SmoothLength);
}

/// <summary>
/// Compare Price Momentum Oscillator: the run's price momentum oscillator less the second source's.
/// </summary>
public sealed class ComparePriceMomentumOscillator : SecondSourceIndicatorBase, IMomentumIndicator
{
    /// <summary>Creates the indicator reading <paramref name="secondSource"/>.</summary>
    /// <exception cref="ArgumentException">Thrown when secondSource is empty.</exception>
    public ComparePriceMomentumOscillator(string secondSource, int length1 = 20, int length2 = 35,
        SeriesAlignmentPolicy alignment = SeriesAlignmentPolicy.Strict, TimeSpan? maximumSecondSourceAge = null)
        : base(secondSource, 1, alignment, maximumSecondSourceAge)
    {
        Length1 = length1;
        Length2 = length2;
    }

    /// <summary>The first smoothing length.</summary>
    public int Length1 { get; }

    /// <summary>The second smoothing length.</summary>
    public int Length2 { get; }

    /// <inheritdoc/>
    public override int WarmupBars => Math.Max(1, Length1) + Math.Max(1, Length2);

    private protected override string[] OutputKeys => ["Cpmo"];

    internal override IReadOnlyDictionary<string, object?> FormulaParameters => new Dictionary<string, object?>
    {
        ["length1"] = Length1, ["length2"] = Length2,
    };

    private protected override IMultiSeriesIndicatorState CreateState(SeriesKey primary, SeriesKey second) =>
        new ComparePriceMomentumOscillatorState(primary, second, Length1, Length2);
}

/// <summary>
/// Kaufman Stress Indicator: how far the run's stochastic position departs from the second source's.
/// </summary>
public sealed class KaufmanStress : SecondSourceIndicatorBase, IMomentumIndicator
{
    /// <summary>Creates the indicator reading <paramref name="secondSource"/>.</summary>
    /// <exception cref="ArgumentException">Thrown when secondSource is empty.</exception>
    public KaufmanStress(string secondSource, int length = 60,
        SeriesAlignmentPolicy alignment = SeriesAlignmentPolicy.Strict, TimeSpan? maximumSecondSourceAge = null)
        : base(secondSource, 1, alignment, maximumSecondSourceAge)
    {
        Length = length;
    }

    /// <summary>The stochastic window.</summary>
    public int Length { get; }

    /// <inheritdoc/>
    public override int WarmupBars => 2 * Math.Max(1, Length);

    private protected override string[] OutputKeys => ["Ksi"];

    internal override IReadOnlyDictionary<string, object?> FormulaParameters => new Dictionary<string, object?>
    {
        ["length"] = Length,
    };

    private protected override IMultiSeriesIndicatorState CreateState(SeriesKey primary, SeriesKey second) =>
        new KaufmanStressIndicatorState(primary, second, Length);
}

/// <summary>
/// Relative Normalized Volatility: the run's normalized volatility relative to the second source's.
/// </summary>
public sealed class RelativeNormalizedVolatility : SecondSourceIndicatorBase, IVolatilityIndicator
{
    /// <summary>Creates the indicator reading <paramref name="secondSource"/>.</summary>
    /// <exception cref="ArgumentException">Thrown when secondSource is empty.</exception>
    public RelativeNormalizedVolatility(string secondSource, int length = 14,
        MovingAvgType maType = MovingAvgType.SimpleMovingAverage,
        SeriesAlignmentPolicy alignment = SeriesAlignmentPolicy.Strict, TimeSpan? maximumSecondSourceAge = null)
        : base(secondSource, 1, alignment, maximumSecondSourceAge)
    {
        Length = length;
        MaType = RequireDefined(maType);
    }

    /// <summary>The volatility window.</summary>
    public int Length { get; }

    /// <summary>The averaging method.</summary>
    public MovingAvgType MaType { get; }

    /// <inheritdoc/>
    public override int WarmupBars => Math.Max(1, Length);

    private protected override string[] OutputKeys => ["Rnv"];

    internal override IReadOnlyDictionary<string, object?> FormulaParameters => new Dictionary<string, object?>
    {
        ["maType"] = MaType, ["length"] = Length,
    };

    private protected override IMultiSeriesIndicatorState CreateState(SeriesKey primary, SeriesKey second) =>
        new RelativeNormalizedVolatilityState(primary, second, MaType, Length);
}

/// <summary>
/// Relative Strength 3D: the run's strength against the second source across five look-backs.
/// </summary>
public sealed class RelativeStrength3D : SecondSourceIndicatorBase, IMomentumIndicator
{
    /// <summary>Creates the indicator reading <paramref name="secondSource"/>.</summary>
    /// <exception cref="ArgumentException">Thrown when secondSource is empty.</exception>
    public RelativeStrength3D(string secondSource, int length1 = 4, int length2 = 7, int length3 = 10,
        int length4 = 15, int length5 = 30, MovingAvgType maType = MovingAvgType.ExponentialMovingAverage,
        SeriesAlignmentPolicy alignment = SeriesAlignmentPolicy.Strict, TimeSpan? maximumSecondSourceAge = null)
        : base(secondSource, 1, alignment, maximumSecondSourceAge)
    {
        Length1 = length1;
        Length2 = length2;
        Length3 = length3;
        Length4 = length4;
        Length5 = length5;
        MaType = RequireDefined(maType);
    }

    /// <summary>The first look-back.</summary>
    public int Length1 { get; }

    /// <summary>The second look-back.</summary>
    public int Length2 { get; }

    /// <summary>The third look-back.</summary>
    public int Length3 { get; }

    /// <summary>The fourth look-back.</summary>
    public int Length4 { get; }

    /// <summary>The fifth look-back.</summary>
    public int Length5 { get; }

    /// <summary>The smoothing average.</summary>
    public MovingAvgType MaType { get; }

    /// <inheritdoc/>
    public override int WarmupBars => Math.Max(Math.Max(Math.Max(Length1, Length2), Math.Max(Length3, Length4)),
        Math.Max(1, Length5));

    private protected override string[] OutputKeys => ["Rs3d"];

    internal override IReadOnlyDictionary<string, object?> FormulaParameters => new Dictionary<string, object?>
    {
        ["maType"] = MaType, ["length1"] = Length1, ["length2"] = Length2, ["length3"] = Length3,
        ["length4"] = Length4, ["length5"] = Length5,
    };

    private protected override IMultiSeriesIndicatorState CreateState(SeriesKey primary, SeriesKey second) =>
        new RelativeStrength3DIndicatorState(primary, second, MaType, Length1, Length2, Length3, Length4, Length5);
}

/// <summary>
/// Sector Rotation Model: the run's fast-over-slow momentum relative to the second source's, with its
/// signal line.
/// </summary>
public sealed class SectorRotationModel : SecondSourceIndicatorBase, ITrendIndicator
{
    /// <summary>Creates the indicator reading <paramref name="secondSource"/>.</summary>
    /// <exception cref="ArgumentException">Thrown when secondSource is empty.</exception>
    public SectorRotationModel(string secondSource, int length1 = 25, int length2 = 75,
        MovingAvgType maType = MovingAvgType.ExponentialMovingAverage,
        SeriesAlignmentPolicy alignment = SeriesAlignmentPolicy.Strict, TimeSpan? maximumSecondSourceAge = null)
        : base(secondSource, 2, alignment, maximumSecondSourceAge)
    {
        Length1 = length1;
        Length2 = length2;
        MaType = RequireDefined(maType);
        Value = Outputs[0];
        Signal = Outputs[1];
    }

    /// <summary>The fast length.</summary>
    public int Length1 { get; }

    /// <summary>The slow length.</summary>
    public int Length2 { get; }

    /// <summary>The smoothing average.</summary>
    public MovingAvgType MaType { get; }

    /// <summary>The Sector Rotation Model series.</summary>
    public IIndicatorOutput Value { get; }

    /// <summary>The signal line.</summary>
    public IIndicatorOutput Signal { get; }

    /// <inheritdoc/>
    public override int WarmupBars => Math.Max(Math.Max(1, Length1), Math.Max(1, Length2));

    private protected override string[] OutputKeys => ["Srm", "Signal"];

    internal override IReadOnlyDictionary<string, object?> FormulaParameters => new Dictionary<string, object?>
    {
        ["maType"] = MaType, ["length1"] = Length1, ["length2"] = Length2,
    };

    private protected override IMultiSeriesIndicatorState CreateState(SeriesKey primary, SeriesKey second) =>
        new SectorRotationModelState(primary, second, MaType, Length1, Length2);
}
