using OoplesFinance.StockIndicators.Indicators;

namespace OoplesFinance.StockIndicators.Builder.Signals;

/// <summary>
/// A condition over indicator series that the run evaluates on every bar.
/// </summary>
/// <remarks>
/// <para>
/// A signal is a node on the run, the way an indicator is: it is configured as an object with
/// <see cref="StockIndicatorBuilder.ConfigureSignals(ISignal[])"/>, and the object is its identity when the
/// run is read - <c>bar[oversold]</c>, <c>run.Signals</c>. The series it reads are computed for it whether or
/// not they were configured separately.
/// </para>
/// <para>
/// A signal <em>fires</em> on the bar its condition becomes true, not on every bar it stays true. A cross is
/// true only on the bar it happens, so it fires there; a level such as <c>IsAbove(70)</c> fires once on the
/// bar it is first met and again only after it has stopped holding. History and a live feed evaluate it the
/// same way, over the same warmed-up bars, so a backtest fires exactly where the live run would have.
/// </para>
/// <para>
/// Built-in conditions come from <see cref="Condition"/>. A caller's own implements this interface; the run
/// asks it for a fresh <see cref="ISignalState"/> per run, so one signal object can be configured on many
/// runs at once without them sharing memory.
/// </para>
/// </remarks>
public interface ISignal
{
    /// <summary>What notifications, trades and the backtest call this signal.</summary>
    string Name { get; }

    /// <summary>Every series the condition reads, so the run can compute them before it is evaluated.</summary>
    IReadOnlyList<IIndicatorOutput> Inputs { get; }

    /// <summary>Creates the per-run memory the condition needs, such as the previous bar's value for a cross.</summary>
    ISignalState CreateState();
}

/// <summary>
/// One run's evaluation of a signal, bar by bar.
/// </summary>
public interface ISignalState
{
    /// <summary>Whether the condition holds on this bar.</summary>
    /// <param name="bar">This bar and every computed series' value on it.</param>
    /// <param name="value">The reading reported with the event when the signal fires, usually the first input's value.</param>
    /// <returns>True when the condition holds; the run fires the signal when this turns from false to true.</returns>
    bool Evaluate(IBarSnapshot bar, out double value);
}

/// <summary>
/// One firing of a signal, on one bar.
/// </summary>
public sealed class SignalEvent
{
    private readonly object _failuresGate = new();
    private List<Exception>? _dispatchFailures;

    internal SignalEvent(ISignal signal, int index, DateTime time, double value)
    {
        Signal = signal;
        Index = index;
        Time = time;
        Value = value;
    }

    /// <summary>The signal that fired.</summary>
    public ISignal Signal { get; }

    /// <summary>The signal's name.</summary>
    public string Name => Signal.Name;

    /// <summary>The bar it fired on, counting from zero in the run.</summary>
    public int Index { get; }

    /// <summary>The time of the bar it fired on.</summary>
    public DateTime Time { get; }

    /// <summary>The reading the signal reported, usually its first input's value on that bar.</summary>
    public double Value { get; }

    /// <summary>
    /// Notification channels and trade adapters that threw while this event was being dispatched.
    /// </summary>
    /// <remarks>
    /// A failing channel does not stop the run or the other channels, so its exception is kept here for the
    /// caller to log rather than lost. Empty when every dispatch succeeded or nothing was dispatched. Dispatch
    /// runs after the event is published, so this is a snapshot taken under a lock.
    /// </remarks>
    public IReadOnlyList<Exception> DispatchFailures
    {
        get
        {
            lock (_failuresGate)
            {
                return _dispatchFailures is null ? Array.Empty<Exception>() : _dispatchFailures.ToArray();
            }
        }
    }

    // A reader can enumerate the event while its dispatch is still adding failures on another thread.
    internal void AddDispatchFailure(Exception failure)
    {
        lock (_failuresGate)
        {
            (_dispatchFailures ??= new List<Exception>()).Add(failure);
        }
    }
}

/// <summary>
/// The built-in signal conditions.
/// </summary>
/// <example>
/// <code>
/// var rsi = new Rsi(14);
/// var macd = new Macd();
/// var oversold = Condition.When(rsi).CrossesBelow(30).Named("RSI oversold");
/// var trend = Condition.When(macd.Value).CrossesAbove(macd.Signal);
/// var both = Condition.All(oversold, trend);
/// var held = Condition.All(Condition.When(rsi).IsBelow(30), Condition.When(macd.Value).IsAbove(0)).ForBars(2);
/// </code>
/// </example>
public static class Condition
{
    /// <summary>Starts a condition on an indicator's primary series.</summary>
    /// <exception cref="ArgumentNullException">Thrown when indicator is null.</exception>
    public static SignalSeries When(IIndicator indicator)
    {
        if (indicator is null) throw new ArgumentNullException(nameof(indicator));
        return new SignalSeries(IndicatorContract.PrimaryOutput(indicator));
    }

    /// <summary>Starts a condition on one of an indicator's series.</summary>
    /// <exception cref="ArgumentNullException">Thrown when output is null.</exception>
    public static SignalSeries When(IIndicatorOutput output)
    {
        if (output is null) throw new ArgumentNullException(nameof(output));
        return new SignalSeries(output);
    }

    /// <summary>Holds when every one of <paramref name="signals"/> holds on the same bar.</summary>
    /// <exception cref="ArgumentException">Thrown when signals is empty or contains null.</exception>
    public static ISignal All(params ISignal[] signals) =>
        new CompositeSignal(Require(signals), signals.Length, "all of");

    /// <summary>Holds when any one of <paramref name="signals"/> holds.</summary>
    /// <exception cref="ArgumentException">Thrown when signals is empty or contains null.</exception>
    public static ISignal Any(params ISignal[] signals) =>
        new CompositeSignal(Require(signals), 1, "any of");

    /// <summary>Holds when at least <paramref name="count"/> of <paramref name="signals"/> hold on the same bar.</summary>
    /// <exception cref="ArgumentOutOfRangeException">Thrown when count is not between 1 and the number of signals.</exception>
    /// <exception cref="ArgumentException">Thrown when signals is empty or contains null.</exception>
    public static ISignal AtLeast(int count, params ISignal[] signals)
    {
        var required = Require(signals);
        if (count < 1 || count > required.Length)
            throw new ArgumentOutOfRangeException(nameof(count), count, "Count must be between 1 and the number of signals.");
        return new CompositeSignal(required, count, "at least " + count + " of");
    }

    /// <summary>The same condition under another name.</summary>
    /// <exception cref="ArgumentNullException">Thrown when signal is null.</exception>
    /// <exception cref="ArgumentException">Thrown when name is empty.</exception>
    public static ISignal Named(this ISignal signal, string name)
    {
        if (signal is null) throw new ArgumentNullException(nameof(signal));
        if (string.IsNullOrWhiteSpace(name)) throw new ArgumentException("A signal name cannot be empty.", nameof(name));
        return new NamedSignal(signal, name);
    }

    /// <summary>Holds once the condition has held for <paramref name="bars"/> bars in a row.</summary>
    /// <remarks>
    /// A cross holds only on the bar it happens: on the next bar the series is already past the line, so a cross
    /// never holds two bars in a row. A condition that can only hold through crosses (a cross, or an
    /// <c>All</c>/<c>AtLeast</c> that needs one) is refused for two bars or more rather than built to never fire.
    /// </remarks>
    /// <exception cref="ArgumentNullException">Thrown when signal is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException">Thrown when bars is less than one.</exception>
    /// <exception cref="ArgumentException">
    /// Thrown when bars is two or more and the condition can only hold through a cross.
    /// </exception>
    public static ISignal ForBars(this ISignal signal, int bars)
    {
        if (signal is null) throw new ArgumentNullException(nameof(signal));
        if (bars < 1) throw new ArgumentOutOfRangeException(nameof(bars), bars, "A signal must hold for at least one bar.");
        if (bars == 1) return signal;
        if (!CanHoldOnConsecutiveBars(signal))
            throw new ArgumentException(
                "'" + signal.Name + "' can only hold through a cross, which holds on one bar at a time, so it can never " +
                "hold for " + bars + " bars in a row. Hold the level instead (IsAbove/IsBelow), or leave out ForBars.",
                nameof(signal));
        return new PersistentSignal(signal, bars);
    }

    /// <summary>Whether a signal can hold on two bars in a row; false only when every way it holds is a cross.</summary>
    private static bool CanHoldOnConsecutiveBars(ISignal signal) => signal switch
    {
        CrossSignal => false,
        NamedSignal named => CanHoldOnConsecutiveBars(named.Inner),
        CompositeSignal composite => composite.Children.Count(CanHoldOnConsecutiveBars) >= composite.Required,
        _ => true
    };

    private static ISignal[] Require(ISignal[] signals)
    {
        if (signals is null || signals.Length == 0)
            throw new ArgumentException("At least one signal is required.", nameof(signals));
        foreach (var signal in signals)
            if (signal is null) throw new ArgumentException("A signal cannot be null.", nameof(signals));
        return (ISignal[])signals.Clone();
    }

    internal static string Describe(IIndicatorOutput output)
    {
        var indicator = output.Indicator;
        // With its parameters: "Sma(20) crosses above Sma(50)", not "Sma crosses above Sma", so two signals on
        // differently configured indicators never share a default name.
        var name = indicator.GetType().Name + Parameters(indicator);
        return indicator.Outputs.Count > 1 && !ReferenceEquals(IndicatorContract.PrimaryOutput(indicator), output)
            ? name + "[" + output.Slot + "]"
            : name;
    }

    // A built-in's options, in declaration order, the obsolete ones that have no effect left out. A custom
    // indicator has no options type to read, and is named by its type alone.
    private static string Parameters(IIndicator indicator)
    {
        if (indicator is not IBuiltInIndicator builtIn) return string.Empty;
        var options = builtIn.CreateOptions();
        var values = options.GetType()
            .GetProperties(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance)
            .Where(property => property.GetIndexParameters().Length == 0
                && !property.IsDefined(typeof(ObsoleteAttribute), false))
            .OrderBy(property => property.MetadataToken)
            .Select(property => property.GetValue(options) switch
            {
                double number => number.ToString(System.Globalization.CultureInfo.InvariantCulture),
                float number => number.ToString(System.Globalization.CultureInfo.InvariantCulture),
                IFormattable formattable => formattable.ToString(null, System.Globalization.CultureInfo.InvariantCulture),
                { } other => other.ToString(),
                null => "null",
            })
            .ToList();
        return values.Count == 0 ? string.Empty : "(" + string.Join(", ", values) + ")";
    }
}

/// <summary>Whether a level or a range bound itself satisfies a condition.</summary>
public enum ThresholdMode
{
    /// <summary>The level counts: at or above, at or below, from low to high.</summary>
    Inclusive = 0,

    /// <summary>The level does not count: strictly above, strictly below, strictly between.</summary>
    Strict = 1,
}

/// <summary>Which bar a cross is reported on.</summary>
public enum CrossMode
{
    /// <summary>The bar the series reaches the line from the other side (previous below, now at or above). The
    /// definition this library has always used.</summary>
    Reach = 0,

    /// <summary>The bar the series moves past the line from at or on the other side of it (previous at or below,
    /// now above), as TradingView's <c>ta.crossover</c> defines it.</summary>
    Leave = 1,
}

/// <summary>
/// A series a condition is being written about: the second word of <c>Condition.When(rsi).IsBelow(30)</c>.
/// </summary>
public readonly struct SignalSeries
{
    private readonly IIndicatorOutput _output;

    internal SignalSeries(IIndicatorOutput output) => _output = output;

    private IIndicatorOutput Output => _output ?? throw new InvalidOperationException(
        "Start a condition with Condition.When(indicator).");

    /// <summary>Holds while the series is at or above <paramref name="threshold"/>, or strictly above it.</summary>
    /// <param name="threshold">The level.</param>
    /// <param name="mode">Whether the level itself counts: it does by default, as it always has.</param>
    public ISignal IsAbove(double threshold, ThresholdMode mode = ThresholdMode.Inclusive)
    {
        RequireLevel(threshold, nameof(threshold));
        return mode == ThresholdMode.Strict
            ? new LevelSignal(Output, value => value > threshold, Condition.Describe(Output) + " above " + Format(threshold))
            : new LevelSignal(Output, value => value >= threshold, Condition.Describe(Output) + " at or above " + Format(threshold));
    }

    /// <summary>Holds while the series is at or below <paramref name="threshold"/>, or strictly below it.</summary>
    /// <param name="threshold">The level.</param>
    /// <param name="mode">Whether the level itself counts: it does by default, as it always has.</param>
    public ISignal IsBelow(double threshold, ThresholdMode mode = ThresholdMode.Inclusive)
    {
        RequireLevel(threshold, nameof(threshold));
        return mode == ThresholdMode.Strict
            ? new LevelSignal(Output, value => value < threshold, Condition.Describe(Output) + " below " + Format(threshold))
            : new LevelSignal(Output, value => value <= threshold, Condition.Describe(Output) + " at or below " + Format(threshold));
    }

    /// <summary>Holds while the series is strictly between <paramref name="low"/> and <paramref name="high"/>, or
    /// between them including the bounds.</summary>
    /// <param name="low">The low bound.</param>
    /// <param name="high">The high bound.</param>
    /// <param name="mode">Whether the bounds count: they do not by default, as they never have.</param>
    /// <exception cref="ArgumentException">Thrown when low is greater than high.</exception>
    public ISignal IsBetween(double low, double high, ThresholdMode mode = ThresholdMode.Strict)
    {
        RequireRange(low, high);
        return mode == ThresholdMode.Inclusive
            ? new LevelSignal(Output, value => value >= low && value <= high,
                Condition.Describe(Output) + " from " + Format(low) + " to " + Format(high))
            : new LevelSignal(Output, value => value > low && value < high,
                Condition.Describe(Output) + " between " + Format(low) + " and " + Format(high));
    }

    /// <summary>Holds while the series is below <paramref name="low"/> or above <paramref name="high"/>.</summary>
    /// <exception cref="ArgumentException">Thrown when low is greater than high.</exception>
    public ISignal IsOutside(double low, double high)
    {
        RequireRange(low, high);
        return new LevelSignal(Output, value => value < low || value > high,
            Condition.Describe(Output) + " outside " + Format(low) + " and " + Format(high));
    }

    /// <summary>Holds on the bar the series crosses up through <paramref name="threshold"/>.</summary>
    /// <param name="threshold">The level.</param>
    /// <param name="mode">By default the cross is the bar the series reaches the level from below, as it always
    /// has been; <see cref="CrossMode.Leave"/> is the bar it moves above the level from at or below it.</param>
    public ISignal CrossesAbove(double threshold, CrossMode mode = CrossMode.Reach)
    {
        RequireLevel(threshold, nameof(threshold));
        return new CrossSignal(Output, null, threshold, above: true, mode,
            Condition.Describe(Output) + " crosses above " + Format(threshold));
    }

    /// <summary>Holds on the bar the series crosses down through <paramref name="threshold"/>.</summary>
    /// <param name="threshold">The level.</param>
    /// <param name="mode">By default the cross is the bar the series reaches the level from above, as it always
    /// has been; <see cref="CrossMode.Leave"/> is the bar it moves below the level from at or above it.</param>
    public ISignal CrossesBelow(double threshold, CrossMode mode = CrossMode.Reach)
    {
        RequireLevel(threshold, nameof(threshold));
        return new CrossSignal(Output, null, threshold, above: false, mode,
            Condition.Describe(Output) + " crosses below " + Format(threshold));
    }

    /// <summary>Holds on the bar the series crosses up through <paramref name="other"/>'s primary series.</summary>
    /// <exception cref="ArgumentNullException">Thrown when other is null.</exception>
    public ISignal CrossesAbove(IIndicator other, CrossMode mode = CrossMode.Reach) =>
        CrossesAbove(IndicatorContract.PrimaryOutput(other ?? throw new ArgumentNullException(nameof(other))), mode);

    /// <summary>Holds on the bar the series crosses down through <paramref name="other"/>'s primary series.</summary>
    /// <exception cref="ArgumentNullException">Thrown when other is null.</exception>
    public ISignal CrossesBelow(IIndicator other, CrossMode mode = CrossMode.Reach) =>
        CrossesBelow(IndicatorContract.PrimaryOutput(other ?? throw new ArgumentNullException(nameof(other))), mode);

    /// <summary>Holds on the bar the series crosses up through <paramref name="other"/>.</summary>
    /// <exception cref="ArgumentNullException">Thrown when other is null.</exception>
    public ISignal CrossesAbove(IIndicatorOutput other, CrossMode mode = CrossMode.Reach)
    {
        if (other is null) throw new ArgumentNullException(nameof(other));
        return new CrossSignal(Output, other, 0, above: true, mode,
            Condition.Describe(Output) + " crosses above " + Condition.Describe(other));
    }

    /// <summary>Holds on the bar the series crosses down through <paramref name="other"/>.</summary>
    /// <exception cref="ArgumentNullException">Thrown when other is null.</exception>
    public ISignal CrossesBelow(IIndicatorOutput other, CrossMode mode = CrossMode.Reach)
    {
        if (other is null) throw new ArgumentNullException(nameof(other));
        return new CrossSignal(Output, other, 0, above: false, mode,
            Condition.Describe(Output) + " crosses below " + Condition.Describe(other));
    }

    /// <summary>Holds while the series is higher than on the bar before.</summary>
    public ISignal IsRising() => new SlopeSignal(Output, rising: true, Condition.Describe(Output) + " rising");

    /// <summary>Holds while the series is lower than on the bar before.</summary>
    public ISignal IsFalling() => new SlopeSignal(Output, rising: false, Condition.Describe(Output) + " falling");

    /// <summary>Refuses a NaN level, which no value is above, below or across, so the signal could never fire.</summary>
    private static void RequireLevel(double level, string name)
    {
        if (double.IsNaN(level)) throw new ArgumentException("A level cannot be NaN: no value compares with it.", name);
    }

    private static void RequireRange(double low, double high)
    {
        RequireLevel(low, nameof(low));
        RequireLevel(high, nameof(high));
        if (low > high) throw new ArgumentException("The low bound cannot exceed the high bound.", nameof(low));
    }

    private static string Format(double value) => value.ToString(System.Globalization.CultureInfo.InvariantCulture);
}

/// <summary>A threshold test on one series' current value.</summary>
internal sealed class LevelSignal : ISignal
{
    private readonly IIndicatorOutput _output;
    private readonly Func<double, bool> _test;

    internal LevelSignal(IIndicatorOutput output, Func<double, bool> test, string name)
    {
        _output = output;
        _test = test;
        Name = name;
        Inputs = new[] { output };
    }

    public string Name { get; }

    public IReadOnlyList<IIndicatorOutput> Inputs { get; }

    public ISignalState CreateState() => new State(this);

    private sealed class State(LevelSignal signal) : ISignalState
    {
        public bool Evaluate(IBarSnapshot bar, out double value)
        {
            value = bar[signal._output];
            return !double.IsNaN(value) && signal._test(value);
        }
    }
}

/// <summary>One series crossing a constant or another series between the previous bar and this one.</summary>
internal sealed class CrossSignal : ISignal
{
    private readonly IIndicatorOutput _output;
    private readonly IIndicatorOutput? _other;
    private readonly double _threshold;
    private readonly bool _above;
    private readonly CrossMode _mode;

    internal CrossSignal(IIndicatorOutput output, IIndicatorOutput? other, double threshold, bool above, CrossMode mode,
        string name)
    {
        _output = output;
        _other = other;
        _threshold = threshold;
        _above = above;
        _mode = mode;
        Name = name;
        Inputs = other is null ? new[] { output } : new[] { output, other };
    }

    public string Name { get; }

    public IReadOnlyList<IIndicatorOutput> Inputs { get; }

    public ISignalState CreateState() => new State(this);

    private sealed class State(CrossSignal signal) : ISignalState
    {
        // The difference from the line on the last bar both sides were readable. A bar with a missing side
        // leaves it alone, so a gap is bridged rather than read as a cross out of nothing.
        private double _previous = double.NaN;

        public bool Evaluate(IBarSnapshot bar, out double value)
        {
            value = bar[signal._output];
            var line = signal._other is { } other ? bar[other] : signal._threshold;
            if (double.IsNaN(value) || double.IsNaN(line)) return false;

            var difference = value - line;
            var previous = _previous;
            _previous = difference;
            if (double.IsNaN(previous)) return false;
            return signal._mode == CrossMode.Leave
                ? signal._above ? previous <= 0 && difference > 0 : previous >= 0 && difference < 0
                : signal._above ? previous < 0 && difference >= 0 : previous > 0 && difference <= 0;
        }
    }
}

/// <summary>A series compared with its own previous value.</summary>
internal sealed class SlopeSignal : ISignal
{
    private readonly IIndicatorOutput _output;
    private readonly bool _rising;

    internal SlopeSignal(IIndicatorOutput output, bool rising, string name)
    {
        _output = output;
        _rising = rising;
        Name = name;
        Inputs = new[] { output };
    }

    public string Name { get; }

    public IReadOnlyList<IIndicatorOutput> Inputs { get; }

    public ISignalState CreateState() => new State(this);

    private sealed class State(SlopeSignal signal) : ISignalState
    {
        private double _previous = double.NaN;

        public bool Evaluate(IBarSnapshot bar, out double value)
        {
            value = bar[signal._output];
            if (double.IsNaN(value)) return false;
            var previous = _previous;
            _previous = value;
            if (double.IsNaN(previous)) return false;
            return signal._rising ? value > previous : value < previous;
        }
    }
}

/// <summary>Several signals counted on the same bar.</summary>
internal sealed class CompositeSignal : ISignal
{
    private readonly ISignal[] _signals;
    private readonly int _required;

    internal CompositeSignal(ISignal[] signals, int required, string verb)
    {
        _signals = signals;
        _required = required;
        Name = verb + " (" + string.Join(", ", signals.Select(signal => signal.Name)) + ")";
        var inputs = new List<IIndicatorOutput>();
        foreach (var signal in signals)
            foreach (var input in signal.Inputs)
                if (!inputs.Contains(input)) inputs.Add(input);
        Inputs = inputs;
    }

    public string Name { get; }

    public IReadOnlyList<IIndicatorOutput> Inputs { get; }

    /// <summary>The conditions it combines.</summary>
    internal IReadOnlyList<ISignal> Children => _signals;

    /// <summary>How many of them must hold.</summary>
    internal int Required => _required;

    public ISignalState CreateState() => new State(this, _signals.Select(signal => signal.CreateState()).ToArray());

    private sealed class State(CompositeSignal signal, ISignalState[] states) : ISignalState
    {
        public bool Evaluate(IBarSnapshot bar, out double value)
        {
            value = double.NaN;
            var holding = 0;
            // Every child is evaluated on every bar, even once the answer is known: a cross remembers the
            // previous bar, and skipping it would make the next bar's cross read against a stale value.
            for (var i = 0; i < states.Length; i++)
            {
                if (!states[i].Evaluate(bar, out var childValue)) continue;
                holding++;
                if (double.IsNaN(value)) value = childValue;
            }

            return holding >= signal._required;
        }
    }
}

/// <summary>A signal that must hold for several bars in a row.</summary>
internal sealed class PersistentSignal : ISignal
{
    private readonly ISignal _signal;
    private readonly int _bars;

    internal PersistentSignal(ISignal signal, int bars)
    {
        _signal = signal;
        _bars = bars;
        Name = signal.Name + " for " + bars + " bars";
    }

    public string Name { get; }

    public IReadOnlyList<IIndicatorOutput> Inputs => _signal.Inputs;

    public ISignalState CreateState() => new State(this, _signal.CreateState());

    private sealed class State(PersistentSignal signal, ISignalState inner) : ISignalState
    {
        private int _held;

        public bool Evaluate(IBarSnapshot bar, out double value)
        {
            _held = inner.Evaluate(bar, out value) ? _held + 1 : 0;
            return _held >= signal._bars;
        }
    }
}

/// <summary>A signal under a name of the caller's choosing.</summary>
internal sealed class NamedSignal(ISignal signal, string name) : ISignal
{
    public string Name { get; } = name;

    /// <summary>The condition it renames.</summary>
    internal ISignal Inner => signal;

    public IReadOnlyList<IIndicatorOutput> Inputs => signal.Inputs;

    public ISignalState CreateState() => signal.CreateState();
}
