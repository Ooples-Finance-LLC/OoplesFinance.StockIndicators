//     Ooples Finance Stock Indicator Library
//     https://ooples.github.io/OoplesFinance.StockIndicators/
//
//     Copyright © Franklin Moormann, 2020-2022
//     cheatcountry@gmail.com
//
//     This library is free software and it uses the Apache 2.0 license
//     so if you are going to re-use or modify my code then I just ask
//     that you include my copyright info and my contact info in a comment

using System.Collections.Concurrent;
using System.Reflection;
using OoplesFinance.StockIndicators.Enums;
using OoplesFinance.StockIndicators.Helpers;
using OoplesFinance.StockIndicators.Streaming;

namespace OoplesFinance.StockIndicators.Indicators;

/// <summary>
/// Marks the property that states how many bars an indicator needs before its values mean anything.
/// </summary>
/// <remarks>
/// <see cref="IIndicator.WarmupBars"/> reads it, so the number is stated once. With several marked
/// properties the largest wins.
/// </remarks>
[AttributeUsage(AttributeTargets.Property, AllowMultiple = false, Inherited = true)]
public sealed class WarmupAttribute : Attribute
{
}

/// <summary>
/// A whole indicator used inside another one, declared with <c>Use(...)</c>.
/// </summary>
/// <remarks>
/// The component is a node in the run's graph like any other, so it is computed once however many
/// indicators use it, and <see cref="Value"/> holds its value for the bar being computed.
/// </remarks>
public sealed class Component
{
    internal Component(int index) => Index = index;

    internal int Index { get; }

    /// <summary>The component's value for the bar being computed.</summary>
    public double Value { get; internal set; }
}

/// <summary>
/// Fixed windows, so no indicator hand-rolls a queue. Declare one with <c>Track(() =&gt; new Rolling.Max(n))</c>.
/// </summary>
public static class Rolling
{
    /// <summary>The raw window, newest value at index 0.</summary>
    public sealed class Window
    {
        private readonly double[] _values;
        private int _next;

        /// <summary>Creates a window over the last <paramref name="length"/> values.</summary>
        /// <exception cref="ArgumentOutOfRangeException">Thrown when length is below 1.</exception>
        public Window(int length)
        {
            if (length < 1) throw new ArgumentOutOfRangeException(nameof(length));
            _values = new double[length];
        }

        /// <summary>How many values the window holds when full.</summary>
        public int Length => _values.Length;

        /// <summary>How many values the window holds now.</summary>
        public int Count { get; private set; }

        /// <summary>Whether the window holds <see cref="Length"/> values.</summary>
        public bool IsFull => Count == _values.Length;

        /// <summary>The value <paramref name="ago"/> additions back; 0 is the newest.</summary>
        /// <exception cref="ArgumentOutOfRangeException">Thrown when ago is outside the values held.</exception>
        public double this[int ago]
        {
            get
            {
                if (ago < 0 || ago >= Count) throw new ArgumentOutOfRangeException(nameof(ago));
                var index = _next - 1 - ago;
                return _values[index < 0 ? index + _values.Length : index];
            }
        }

        /// <summary>Adds a value, evicting the oldest once full.</summary>
        public void Add(double value)
        {
            _values[_next] = value;
            _next = _next + 1 == _values.Length ? 0 : _next + 1;
            if (Count < _values.Length) Count++;
        }

        /// <summary>Empties the window.</summary>
        public void Reset()
        {
            Array.Clear(_values, 0, _values.Length);
            _next = 0;
            Count = 0;
        }
    }

    /// <summary>The sum of the window, held exactly and rounded once, so it never drifts.</summary>
    public sealed class Sum
    {
        private readonly Window _window;
        private ExactMeanAccumulator _sum;

        /// <summary>Creates a sum over the last <paramref name="length"/> values.</summary>
        public Sum(int length) => _window = new Window(length);

        /// <summary>How many values the window holds now.</summary>
        public int Count => _window.Count;

        /// <summary>Whether the window is full.</summary>
        public bool IsFull => _window.IsFull;

        /// <summary>Adds a value and returns the sum of the window.</summary>
        /// <exception cref="ArgumentOutOfRangeException">Thrown when value is not finite.</exception>
        public double Add(double value)
        {
            Push(value);
            return _sum.Mean(1);
        }

        /// <summary>Adds a value and returns the mean of the window, rounded once from the exact sum.</summary>
        internal double AddForMean(double value)
        {
            Push(value);
            return _sum.Mean(_window.Count);
        }

        /// <summary>Empties the window.</summary>
        public void Reset()
        {
            _window.Reset();
            _sum = default;
        }

        private void Push(double value)
        {
            if (double.IsNaN(value) || double.IsInfinity(value))
                throw new ArgumentOutOfRangeException(nameof(value), "A rolling sum takes finite values.");
            if (_window.IsFull) _sum.Add(_window[_window.Length - 1], -1);
            _window.Add(value);
            _sum.Add(value);
        }
    }

    /// <summary>The mean of the window, rounded once from the exact sum; over the values seen so far until full.</summary>
    public sealed class Average
    {
        private readonly Sum _sum;

        /// <summary>Creates a mean over the last <paramref name="length"/> values.</summary>
        public Average(int length) => _sum = new Sum(length);

        /// <summary>Whether the window is full.</summary>
        public bool IsFull => _sum.IsFull;

        /// <summary>Adds a value and returns the mean of the window.</summary>
        /// <exception cref="ArgumentOutOfRangeException">Thrown when value is not finite.</exception>
        public double Add(double value) => _sum.AddForMean(value);

        /// <summary>Empties the window.</summary>
        public void Reset() => _sum.Reset();
    }

    /// <summary>The population standard deviation of the window.</summary>
    public sealed class StdDev
    {
        private readonly Window _window;

        /// <summary>Creates a standard deviation over the last <paramref name="length"/> values.</summary>
        public StdDev(int length) => _window = new Window(length);

        /// <summary>Adds a value and returns the standard deviation of the window.</summary>
        /// <exception cref="ArgumentOutOfRangeException">Thrown when value is not finite.</exception>
        public double Add(double value)
        {
            if (double.IsNaN(value) || double.IsInfinity(value))
                throw new ArgumentOutOfRangeException(nameof(value), "A rolling deviation takes finite values.");
            _window.Add(value);

            // From the exact moments of the window, rounded once: a flat window reads exactly 0, and values
            // whose squares would overflow or cancel still give the representable answer.
            var exact = new ExactPopulationDeviation();
            for (var i = 0; i < _window.Count; i++) exact.Add(_window[i]);
            return exact.Value();
        }

        /// <summary>Empties the window.</summary>
        public void Reset() => _window.Reset();
    }

    /// <summary>The largest value in the window.</summary>
    public sealed class Max
    {
        private readonly Extreme _extreme;

        /// <summary>Creates a maximum over the last <paramref name="length"/> values.</summary>
        public Max(int length) => _extreme = new Extreme(length, largest: true);

        /// <summary>Adds a value and returns the largest value in the window.</summary>
        public double Add(double value) => _extreme.Add(value);

        /// <summary>Empties the window.</summary>
        public void Reset() => _extreme.Reset();
    }

    /// <summary>The smallest value in the window.</summary>
    public sealed class Min
    {
        private readonly Extreme _extreme;

        /// <summary>Creates a minimum over the last <paramref name="length"/> values.</summary>
        public Min(int length) => _extreme = new Extreme(length, largest: false);

        /// <summary>Adds a value and returns the smallest value in the window.</summary>
        public double Add(double value) => _extreme.Add(value);

        /// <summary>Empties the window.</summary>
        public void Reset() => _extreme.Reset();
    }

    // A monotonic deque over a ring: amortised O(1) per value.
    private sealed class Extreme
    {
        private readonly int _length;
        private readonly bool _largest;
        private readonly long[] _positions;
        private readonly double[] _values;
        private int _head;
        private int _count;
        private long _position;

        internal Extreme(int length, bool largest)
        {
            if (length < 1) throw new ArgumentOutOfRangeException(nameof(length));
            _length = length;
            _largest = largest;
            _positions = new long[length];
            _values = new double[length];
        }

        internal double Add(double value)
        {
            // A NaN compares false against everything and would empty the deque of values still in the window.
            if (double.IsNaN(value) || double.IsInfinity(value))
                throw new ArgumentOutOfRangeException(nameof(value), "A rolling extreme takes finite values.");

            // Drop what this value dominates from the back, then what has left the window from the front.
            while (_count > 0)
            {
                var back = (_head + _count - 1) % _length;
                if (_largest ? _values[back] > value : _values[back] < value) break;
                _count--;
            }

            if (_count > 0 && _positions[_head] <= _position - _length)
            {
                _head = (_head + 1) % _length;
                _count--;
            }

            var tail = (_head + _count) % _length;
            _positions[tail] = _position;
            _values[tail] = value;
            _count++;
            _position++;
            return _values[_head];
        }

        internal void Reset()
        {
            _head = 0;
            _count = 0;
            _position = 0;
        }
    }
}

/// <summary>
/// Running smoothers, seeded exactly as the library's own averages are. Declare one with
/// <c>Track(() =&gt; new Smooth.Ema(n))</c>.
/// </summary>
public static class Smooth
{
    // The factory treats a length below 1 as 1; here it is refused, as Smooth.Sma refuses it.
    private static IMovingAverageSmoother Create(MovingAvgType kind, int length)
    {
        if (length < 1) throw new ArgumentOutOfRangeException(nameof(length), "A smoothing length is at least 1.");
        return MovingAverageSmootherFactory.Create(kind, length);
    }

    /// <summary>
    /// The library's simple moving average, one value at a time: 0 until the window is full, then the window
    /// mean rounded once from the exact sum, which is what the built-in <c>Sma</c> publishes.
    /// </summary>
    public sealed class Sma
    {
        private readonly Rolling.Average _average;

        /// <summary>Creates a simple moving average over <paramref name="length"/> values.</summary>
        public Sma(int length) => _average = new Rolling.Average(length);

        /// <summary>Adds a value and returns the average.</summary>
        public double Add(double value)
        {
            var mean = _average.Add(value);
            return _average.IsFull ? mean : 0;
        }

        /// <summary>Returns the smoother to its start.</summary>
        public void Reset() => _average.Reset();
    }

    /// <summary>The library's exponential moving average, one value at a time.</summary>
    public sealed class Ema : IDisposable
    {
        private readonly IMovingAverageSmoother _inner;

        /// <summary>Creates an exponential moving average over <paramref name="length"/> values.</summary>
        /// <exception cref="ArgumentOutOfRangeException">Thrown when length is below 1.</exception>
        public Ema(int length) => _inner = Create(MovingAvgType.ExponentialMovingAverage, length);

        /// <summary>Adds a value and returns the average.</summary>
        /// <exception cref="ArgumentOutOfRangeException">Thrown when value is not finite, as Smooth.Sma refuses it.</exception>
        public double Add(double value)
        {
            if (double.IsNaN(value) || double.IsInfinity(value))
                throw new ArgumentOutOfRangeException(nameof(value), "A smoother takes finite values.");
            return _inner.Next(value, isFinal: true);
        }

        /// <summary>Returns the smoother to its start.</summary>
        public void Reset() => _inner.Reset();

        /// <inheritdoc/>
        public void Dispose() => _inner.Dispose();
    }

    /// <summary>
    /// The library's Wilder smoothing, one value at a time: <see cref="MovingAvgType.WildersSmoothingMethod"/>, the
    /// recurrence RSI and ATR smooth with, which starts from zero. For Wilder's published seed, the mean of the
    /// first window, use the <c>WilderMovingAverage</c> indicator.
    /// </summary>
    public sealed class Wilder : IDisposable
    {
        private readonly IMovingAverageSmoother _inner;

        /// <summary>Creates a Wilder smoothing over <paramref name="length"/> values.</summary>
        /// <exception cref="ArgumentOutOfRangeException">Thrown when length is below 1.</exception>
        public Wilder(int length) => _inner = Create(MovingAvgType.WildersSmoothingMethod, length);

        /// <summary>Adds a value and returns the average.</summary>
        /// <exception cref="ArgumentOutOfRangeException">Thrown when value is not finite, as Smooth.Sma refuses it.</exception>
        public double Add(double value)
        {
            if (double.IsNaN(value) || double.IsInfinity(value))
                throw new ArgumentOutOfRangeException(nameof(value), "A smoother takes finite values.");
            return _inner.Next(value, isFinal: true);
        }

        /// <summary>Returns the smoother to its start.</summary>
        public void Reset() => _inner.Reset();

        /// <inheritdoc/>
        public void Dispose() => _inner.Dispose();
    }
}

/// <summary>
/// What an authored indicator - one that overrides <c>Compute</c> - carries per run: the previous bars, the
/// tracked primitives and the components.
/// </summary>
/// <remarks>
/// The indicator is configured once and may run in several places at once, so every run works on a shallow
/// copy of it. The copy re-runs each <c>Track</c> factory and puts the fresh primitive in the field that held
/// the original, so two runs never write one window. A mutable field that is not tracked is shared between
/// runs; the reset and determinism checks catch that.
/// </remarks>
internal sealed class AuthoringCore : IDisposable
{
    private static readonly ConcurrentDictionary<Type, FieldInfo[]> FieldsByType = new();
    private static readonly ConcurrentDictionary<Type, PropertyInfo[]> WarmupByType = new();

    // Declarations made while the indicator is configured. Shared read-only by every run's core: a run's core
    // never adds to it, so concurrent runs only read it.
    private readonly List<(object Instance, Func<object> Factory)> _tracked;
    private readonly bool _isRun;
    private readonly List<object> _owned = new();
    private readonly Bar[] _history;
    private int _historyCount;
    private int _historyNext;

    internal AuthoringCore() : this(new List<(object, Func<object>)>(), 0, isRun: false)
    {
    }

    private AuthoringCore(List<(object Instance, Func<object> Factory)> tracked, int lookback, bool isRun)
    {
        _tracked = tracked;
        _history = new Bar[lookback];
        _isRun = isRun;
    }

    /// <summary>The run's components by declaration order; empty outside a run.</summary>
    internal Component[] Components { get; private set; } = [];

    internal T Track<T>(Func<T> factory) where T : class
    {
        if (factory is null) throw new ArgumentNullException(nameof(factory));
        if (_isRun)
        {
            // Inside Compute this would add to the declarations every run shares, while other runs read them,
            // and the primitive would be rebuilt from nothing on the next run anyway.
            throw new InvalidOperationException(
                "Track declares state while the indicator is configured, in its constructor or a field initialiser, not inside Compute.");
        }

        var instance = factory() ?? throw new InvalidOperationException("A Track factory returned null.");
        lock (_tracked)
        {
            _tracked.Add((instance, () => factory() ?? throw new InvalidOperationException("A Track factory returned null.")));
        }

        return instance;
    }

    internal Bar PreviousAt(int n)
    {
        if (n < 1 || n > _history.Length)
        {
            throw new ArgumentOutOfRangeException(nameof(n),
                "PreviousAt reaches back between 1 and Lookback bars; override Lookback to remember more.");
        }

        if (n > _historyCount) return default;
        var index = _historyNext - n;
        return _history[index < 0 ? index + _history.Length : index];
    }

    internal void Remember(in Bar bar)
    {
        if (_history.Length == 0) return;
        _history[_historyNext] = bar;
        _historyNext = _historyNext + 1 == _history.Length ? 0 : _historyNext + 1;
        if (_historyCount < _history.Length) _historyCount++;
    }

    internal void SetComponents(ReadOnlySpan<double> values)
    {
        for (var i = 0; i < Components.Length && i < values.Length; i++) Components[i].Value = values[i];
    }

    /// <summary>Gives <paramref name="copy"/>, a shallow copy of the indicator, its own per-run state.</summary>
    /// <remarks>
    /// A tracked primitive is found in a field, or as an element of an array held in a field, and every place
    /// that held one original gets the same fresh instance, so fields that shared a primitive still share it.
    /// A primitive kept anywhere else, such as inside a list, would be shared between runs, so the run is refused
    /// with an <see cref="InvalidOperationException"/> instead.
    /// </remarks>
    /// <exception cref="InvalidOperationException">
    /// Thrown when the lookback is less than one, or a tracked primitive is not held in a field or an array in one.
    /// </exception>
    /// <returns>The copy's core.</returns>
    internal AuthoringCore ForRun(object copy, int lookback, int componentCount, Type stopAt)
    {
        if (lookback < 1) throw new InvalidOperationException("Lookback must be at least 1.");
        (object Instance, Func<object> Factory)[] declared;
        lock (_tracked)
        {
            declared = _tracked.ToArray();
        }

        var core = new AuthoringCore(_tracked, lookback, isRun: true);
        var fresh = new Dictionary<object, object>(SameInstance.Comparer);
        var components = new Component[componentCount];

        object? Replace(object value)
        {
            if (fresh.TryGetValue(value, out var made)) return made;
            foreach (var (instance, factory) in declared)
            {
                if (!ReferenceEquals(value, instance)) continue;
                made = factory();
                fresh[value] = made;
                core._owned.Add(made);
                if (made is Component component && component.Index < components.Length) components[component.Index] = component;
                return made;
            }

            return null;
        }

        try
        {
            foreach (var field in FieldsOf(copy.GetType(), stopAt))
            {
                var value = field.GetValue(copy);
                if (value is null) continue;
                if (Replace(value) is { } replaced)
                {
                    field.SetValue(copy, replaced);
                }
                else if (value is object?[] array)
                {
                    // An array of primitives, such as one window per period: the copy gets its own array.
                    Array? own = null;
                    for (var i = 0; i < array.Length; i++)
                    {
                        if (array[i] is not { } element || Replace(element) is not { } made) continue;
                        own ??= (Array)array.Clone();
                        own.SetValue(made, i);
                    }

                    if (own is not null) field.SetValue(copy, own);
                }
            }

            // A primitive kept anywhere the copy cannot be given its own - inside a list, a dictionary or a
            // helper object - would be one window written by every run at once. Refuse it rather than share it.
            // A component is exempt: one never kept in a field still gets its slot below.
            foreach (var (instance, _) in declared)
            {
                if (instance is Component || fresh.ContainsKey(instance)) continue;
                throw new InvalidOperationException(
                    copy.GetType().Name + " tracks a " + instance.GetType().Name + " that is not held in one of its fields "
                    + "or in an array in one, so a run cannot be given its own; keep each Track result in a field.");
            }
        }
        catch
        {
            core.Dispose();
            throw;
        }

        // A component the indicator never kept in a field cannot be read by it, but still needs a slot.
        for (var i = 0; i < components.Length; i++) components[i] ??= new Component(i);
        core.Components = components;
        return core;
    }

    /// <summary>Disposes the primitives this run was given.</summary>
    public void Dispose()
    {
        foreach (var owned in _owned) (owned as IDisposable)?.Dispose();
        _owned.Clear();
    }

    internal static int DeclaredWarmup(object indicator)
    {
        var properties = WarmupByType.GetOrAdd(indicator.GetType(), WarmupProperties);
        var warmup = 0;
        foreach (var property in properties)
        {
            if (property.GetValue(indicator) is not int value)
            {
                throw new InvalidOperationException(
                    "[Warmup] marks " + indicator.GetType().Name + "." + property.Name + ", which is not an int.");
            }

            warmup = Math.Max(warmup, value);
        }

        return warmup;
    }

    // Every level of the hierarchy, since a base's private property is not visible from the derived type, and
    // Attribute.IsDefined because PropertyInfo.IsDefined ignores inherit, so an override of a marked property
    // that does not repeat [Warmup] still counts.
    private static PropertyInfo[] WarmupProperties(Type type)
    {
        var found = new List<PropertyInfo>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (var current = type; current is not null && current != typeof(object); current = current.BaseType)
        {
            foreach (var property in current.GetProperties(BindingFlags.Instance | BindingFlags.Public
                                                           | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
            {
                if (property.GetIndexParameters().Length != 0
                    || !Attribute.IsDefined(property, typeof(WarmupAttribute), inherit: true)) continue;
                if (property.GetGetMethod(nonPublic: true) is null)
                {
                    throw new InvalidOperationException(
                        "[Warmup] marks " + type.Name + "." + property.Name + ", which has no getter to read.");
                }

                // An override and the property it overrides read the same value; ask once.
                var getter = property.GetGetMethod(nonPublic: true);
                var key = getter is not null && getter.IsVirtual && !getter.IsPrivate
                    ? getter.GetBaseDefinition().DeclaringType + "." + property.Name
                    : current + "." + property.Name;
                if (seen.Add(key)) found.Add(property);
            }
        }

        return found.ToArray();
    }

    // Whether the type overrides the base's virtual Compute. A method that only hides it with new is not
    // reached by the base's virtual call, so it does not count.
    internal static bool Overrides(Type type, Type declaring, Type[] parameters)
    {
        foreach (var method in type.GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
        {
            if (method.Name != "Compute" || method.DeclaringType == declaring) continue;
            var methodParameters = method.GetParameters();
            if (methodParameters.Length != parameters.Length) continue;
            var same = true;
            for (var i = 0; i < parameters.Length && same; i++) same = methodParameters[i].ParameterType == parameters[i];
            if (same && method.GetBaseDefinition().DeclaringType == declaring) return true;
        }

        return false;
    }

    private sealed class SameInstance : IEqualityComparer<object>
    {
        internal static readonly SameInstance Comparer = new();

        public new bool Equals(object? x, object? y) => ReferenceEquals(x, y);

        public int GetHashCode(object obj) => System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(obj);
    }

    private static FieldInfo[] FieldsOf(Type type, Type stopAt) => FieldsByType.GetOrAdd(type, t =>
    {
        var fields = new List<FieldInfo>();
        for (var current = t; current is not null && current != stopAt; current = current.BaseType)
        {
            fields.AddRange(current.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic
                                              | BindingFlags.DeclaredOnly));
        }

        return fields.ToArray();
    });
}
