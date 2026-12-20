using OoplesFinance.StockIndicators.Indicators;
using OoplesFinance.StockIndicators.Streaming;

namespace OoplesFinance.StockIndicators.Builder;

/// <summary>
/// Streams a built-in whose averages are components, one bar at a time.
/// </summary>
/// <remarks>
/// <para>
/// Each component is a node with its own streaming state. The built-in's streaming state is constructed with
/// every average it asks for answered by the matching component, in the order it asks - the same order its
/// batch calculation asks in, which is how the finite source substitutes them. Each bar then advances the
/// built-in once, and the built-in advances each component once with whatever it is smoothing. Work per bar
/// is what the states themselves do, independent of how many bars have been seen.
/// </para>
/// <para>
/// A component reads the bar being processed with its close replaced by the value it smooths, which is what
/// the finite source hands it too, so an average that also reads highs or lows sees the same bar either way.
/// </para>
/// </remarks>
internal sealed class ComponentSubstitutionState : IStreamingIndicatorState, ICustomInputConsumer, IDisposable
{
    private readonly IStreamingIndicatorState _parent;
    private readonly ComponentSmoother[] _components;
    private readonly CurrentBar _current;
    private readonly bool _preserveRange;
    private CustomInputRange _range;
    private bool _chained;
    private long _bars;

    private ComponentSubstitutionState(IStreamingIndicatorState parent, ComponentSmoother[] components,
        CurrentBar current)
    {
        _parent = parent;
        _components = components;
        _current = current;
        _preserveRange = parent is ICustomInputRangePolicy policy && policy.PreserveOriginalRange;
    }

    /// <summary>
    /// Builds the state, or explains why the built-in cannot take these components a bar at a time.
    /// </summary>
    /// <param name="indicator">The built-in.</param>
    /// <param name="createComponentState">The scalar state of a component, or null when it has none.</param>
    /// <param name="createParent">The built-in's own streaming state, constructed while averages are answered.</param>
    /// <param name="refusal">Why no state was built.</param>
    internal static ComponentSubstitutionState? TryCreate(IIndicator indicator,
        Func<IIndicator, object?> createComponentState, Func<IStreamingIndicatorState?> createParent,
        out string refusal)
    {
        var current = new CurrentBar();
        var components = new List<ComponentSmoother>(indicator.Components.Count);
        IStreamingIndicatorState? parent = null;
        try
        {
            // Every component state exists before the parent is armed: a component built while armed would
            // take the parent's answers for its own internal averages.
            foreach (var component in indicator.Components)
            {
                var state = createComponentState(component);
                if (state is not IIndicatorState && state is not IStreamingIndicatorState)
                {
                    (state as IDisposable)?.Dispose();
                    refusal = component.GetType().Name + " cannot supply a scalar average state.";
                    DisposeAll(components);
                    return null;
                }

                // The value to smooth arrives as the bar's close; a state that reads another series by default
                // (a typical or median price, say) must read the close instead, as the finite path feeds it.
                if (state is ICustomInputConsumer consumer) consumer.ReadCloseAsInput();
                components.Add(new ComponentSmoother(component, state, current));
            }

            int unused;
            int unanswered;
            using (var scope = MovingAverageSmootherFactory.Override(components))
            {
                parent = createParent();
                unused = scope.Unused;
                unanswered = scope.Unanswered;
            }

            if (parent is null || unused != 0 || unanswered != 0)
            {
                (parent as IDisposable)?.Dispose();
                var asked = components.Count - unused + unanswered;
                refusal = parent is null
                    ? indicator.GetType().Name + " has no streaming state."
                    : indicator.GetType().Name + " asks for " + asked + " averages a bar at a time and was given "
                      + components.Count + ".";
                DisposeAll(components);
                return null;
            }

            // Asking for the averages is not using them: a state may keep a specialised window for one
            // MovingAvgType and never drive what it was handed. A throwaway copy over counting averages takes
            // one bar, so such a state is refused here rather than failing the live run on its first bar.
            if (!AdvancesEveryAverage(createParent, components.Count, out var ignored))
            {
                (parent as IDisposable)?.Dispose();
                refusal = indicator.GetType().Name + " does not advance " + ignored
                    + " of its averages each bar, so its components cannot stand in for them a bar at a time.";
                DisposeAll(components);
                return null;
            }

            refusal = string.Empty;
            return new ComponentSubstitutionState(parent, components.ToArray(), current);
        }
        catch (NotSupportedException ex)
        {
            (parent as IDisposable)?.Dispose();
            DisposeAll(components);
            refusal = ex.Message;
            return null;
        }
        catch
        {
            // Any other failure still owns the parent and the component states built so far.
            (parent as IDisposable)?.Dispose();
            DisposeAll(components);
            throw;
        }
    }

    public IndicatorName Name => _parent.Name;

    public void Reset()
    {
        // The parent resets the smoothers it holds; resetting them here as well keeps a state that skips
        // one from carrying a component's history across.
        _parent.Reset();
        foreach (var component in _components) component.Reset();
        _range.Reset();
        _bars = 0;
    }

    public StreamingIndicatorStateResult Update(OhlcvBar bar, bool isFinal, bool includeOutputs)
    {
        if (!isFinal)
        {
            throw new NotSupportedException(
                "A substituted component cannot preview a bar: its state has no way to take the bar back.");
        }

        _current.Bar = bar;
        // A chained parent reads a series that may lie outside the candle. The finite route then takes the
        // parent's high and low from that series (CalculationsHelper.GetCustomRangeLists), so the parent here
        // does too; the components still read the bar as given, as they do there.
        var parentBar = _chained ? _range.Next(bar, bar.Close, isFinal, _preserveRange) : bar;
        StreamingIndicatorStateResult result;
        try
        {
            result = _parent.Update(parentBar, isFinal, includeOutputs);
        }
        finally
        {
            // Only the parent's update may ask a component for an average.
            _current.Bar = null;
        }

        _bars++;

        // A state that asked for its averages but smooths some other way - a specialised window kept for
        // one MovingAvgType - would publish numbers that ignore the caller's components. Refuse instead.
        foreach (var component in _components)
        {
            if (component.Advanced != _bars)
            {
                throw new NotSupportedException(_parent.Name + " does not advance " + component.Name
                    + " once per bar, so its components cannot stand in for its averages a bar at a time.");
            }
        }

        return result;
    }

    public void ReadCloseAsInput()
    {
        // Only a chained run asks this, so from here on the close is a selected series, not the candle's.
        _chained = true;
        // The same as an unwrapped state: one that reads the close already sees the chained series in it, since
        // the run replaces the close with that series; only a state that chooses its input is told to switch.
        if (_parent is ICustomInputConsumer consumer) consumer.ReadCloseAsInput();
    }

    public void Dispose()
    {
        (_parent as IDisposable)?.Dispose();
        DisposeAll(_components);
    }

    /// <summary>Whether a fresh parent drives each of <paramref name="count"/> supplied averages on one bar.</summary>
    private static bool AdvancesEveryAverage(Func<IStreamingIndicatorState?> createParent, int count, out int ignored)
    {
        var probes = Enumerable.Range(0, count).Select(_ => new CountingSmoother()).ToArray();
        IStreamingIndicatorState? probe;
        using (MovingAverageSmootherFactory.Override(probes))
        {
            probe = createParent();
        }

        try
        {
            var start = new DateTime(2000, 1, 3, 0, 0, 0, DateTimeKind.Utc);
            probe?.Update(new OhlcvBar("probe", BarTimeframe.Minutes(1), start, start.AddMinutes(1), 1, 1, 1, 1, 1, true),
                isFinal: true, includeOutputs: false);
        }
        finally
        {
            (probe as IDisposable)?.Dispose();
        }

        ignored = probes.Count(smoother => smoother.Count != 1);
        return ignored == 0;
    }

    /// <summary>An average that only counts the values it is given.</summary>
    private sealed class CountingSmoother : IMovingAverageSmoother
    {
        internal int Count { get; private set; }

        public double Next(double value, bool isFinal)
        {
            if (isFinal) Count++;
            return value;
        }

        public void Reset() => Count = 0;

        public void Dispose()
        {
            // Nothing is held.
        }
    }

    private static void DisposeAll(IEnumerable<ComponentSmoother> components)
    {
        foreach (var component in components) component.Dispose();
    }

    /// <summary>The bar the parent is processing, shared by its components.</summary>
    private sealed class CurrentBar
    {
        internal OhlcvBar? Bar { get; set; }
    }

    /// <summary>A component's own state, standing where the parent expected an average of a kind.</summary>
    private sealed class ComponentSmoother : IMovingAverageSmoother
    {
        private readonly IIndicator _component;
        private readonly object _state;
        private readonly CurrentBar _current;
        private long _seen;
        private bool _disposed;

        /// <summary>Values this component has taken since the last reset.</summary>
        internal long Advanced => _seen;

        internal string Name => _component.GetType().Name;

        internal ComponentSmoother(IIndicator component, object state, CurrentBar current)
        {
            _component = component;
            _state = state;
            _current = current;
        }

        public double Next(double value, bool isFinal)
        {
            if (!isFinal)
            {
                throw new NotSupportedException(
                    _component.GetType().Name + " cannot preview a value: its state has no way to take it back.");
            }

            var source = _current.Bar ?? throw new InvalidOperationException(
                _component.GetType().Name + " was asked for an average outside a bar.");
            var input = new Bar(source.StartTime, source.Open, source.High, source.Low, value, source.Volume);
            Validation.IndicatorInputDomain.For(_component).Validate(input);
            var result = _state switch
            {
                IIndicatorState simple => simple.Update(in input),
                IStreamingIndicatorState streaming => streaming.Update(
                    new OhlcvBar(source.Symbol, source.Timeframe, source.StartTime, source.EndTime,
                        source.Open, source.High, source.Low, value, source.Volume, true),
                    isFinal: true, includeOutputs: false).Value,
                _ => throw new InvalidOperationException(_component.GetType().Name + " has no scalar state."),
            };
            Validation.IndicatorOutputPolicy.Validate(_component, 0, (int)Math.Min(_seen, int.MaxValue), result);
            _seen++;
            return result;
        }

        public void Reset()
        {
            _seen = 0;
            switch (_state)
            {
                case IIndicatorState simple:
                    simple.Reset();
                    break;
                case IStreamingIndicatorState streaming:
                    streaming.Reset();
                    break;
            }
        }

        public void Dispose()
        {
            // The parent disposes the smoothers it holds, and the substitution disposes them again when it
            // never got that far. A pooled state must not go back to its pool twice.
            if (_disposed) return;
            _disposed = true;
            (_state as IDisposable)?.Dispose();
        }
    }
}
