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
        public double Add(double value)
        {
            _window.Add(value);

            // Two passes over the window: exact enough that a flat window reads exactly 0.
            double sum = 0;
            for (var i = 0; i < _window.Count; i++) sum += _window[i];
            var mean = sum / _window.Count;
            double squares = 0;
            for (var i = 0; i < _window.Count; i++)
            {
                var deviation = _window[i] - mean;
                squares += deviation * deviation;
            }

            return Math.Sqrt(squares / _window.Count);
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
        public Ema(int length) => _inner = MovingAverageSmootherFactory.Create(MovingAvgType.ExponentialMovingAverage, length);

        /// <summary>Adds a value and returns the average.</summary>
        public double Add(double value) => _inner.Next(value, isFinal: true);

        /// <summary>Returns the smoother to its start.</summary>
        public void Reset() => _inner.Reset();

        /// <inheritdoc/>
        public void Dispose() => _inner.Dispose();
    }

    /// <summary>The library's Wilder smoothing, one value at a time.</summary>
    public sealed class Wilder : IDisposable
    {
        private readonly IMovingAverageSmoother _inner;

        /// <summary>Creates a Wilder smoothing over <paramref name="length"/> values.</summary>
        public Wilder(int length) => _inner = MovingAverageSmootherFactory.Create(MovingAvgType.WildersSmoothingMethod, length);

        /// <summary>Adds a value and returns the average.</summary>
        public double Add(double value) => _inner.Next(value, isFinal: true);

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
internal sealed class AuthoringCore
{
    private static readonly ConcurrentDictionary<Type, FieldInfo[]> FieldsByType = new();
    private static readonly ConcurrentDictionary<Type, PropertyInfo[]> WarmupByType = new();

    private readonly List<(object Instance, Func<object> Factory)> _tracked;
    private readonly Bar[] _history;
    private int _historyCount;
    private int _historyNext;

    internal AuthoringCore() : this(new List<(object, Func<object>)>(), 0)
    {
    }

    private AuthoringCore(List<(object Instance, Func<object> Factory)> tracked, int lookback)
    {
        _tracked = tracked;
        _history = new Bar[lookback];
    }

    /// <summary>The run's components by declaration order; empty outside a run.</summary>
    internal Component[] Components { get; private set; } = [];

    internal T Track<T>(Func<T> factory) where T : class
    {
        if (factory is null) throw new ArgumentNullException(nameof(factory));
        var instance = factory() ?? throw new InvalidOperationException("A Track factory returned null.");
        _tracked.Add((instance, () => factory() ?? throw new InvalidOperationException("A Track factory returned null.")));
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
    /// <returns>The copy's core.</returns>
    internal AuthoringCore ForRun(object copy, int lookback, int componentCount, Type stopAt)
    {
        if (lookback < 1) throw new InvalidOperationException("Lookback must be at least 1.");
        var core = new AuthoringCore(_tracked, lookback);
        var components = new Component[componentCount];
        foreach (var field in FieldsOf(copy.GetType(), stopAt))
        {
            var value = field.GetValue(copy);
            if (value is null) continue;
            foreach (var (instance, factory) in _tracked)
            {
                if (!ReferenceEquals(value, instance)) continue;
                var fresh = factory();
                field.SetValue(copy, fresh);
                if (fresh is Component component && component.Index < components.Length) components[component.Index] = component;
                break;
            }
        }

        // A component the indicator never kept in a field cannot be read by it, but still needs a slot.
        for (var i = 0; i < components.Length; i++) components[i] ??= new Component(i);
        core.Components = components;
        return core;
    }

    internal static int DeclaredWarmup(object indicator)
    {
        var properties = WarmupByType.GetOrAdd(indicator.GetType(), type => type
            .GetProperties(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
            .Where(p => p.GetIndexParameters().Length == 0 && p.IsDefined(typeof(WarmupAttribute), inherit: true))
            .ToArray());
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

    internal static bool Overrides(Type type, Type declaring, Type[] parameters) =>
        type.GetMethod("Compute", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, null, parameters, null)
            is { } method && method.DeclaringType != declaring;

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
