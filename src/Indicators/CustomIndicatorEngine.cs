//     Ooples Finance Stock Indicator Library
//     https://ooples.github.io/OoplesFinance.StockIndicators/
//
//     Copyright © Franklin Moormann, 2020-2022
//     cheatcountry@gmail.com
//
//     This library is free software and it uses the Apache 2.0 license
//     so if you are going to re-use or modify my code then I just ask
//     that you include my copyright info and my contact info in a comment

using OoplesFinance.StockIndicators.Compatibility;
using OoplesFinance.StockIndicators.Streaming;

namespace OoplesFinance.StockIndicators.Indicators;

/// <summary>
/// Compares indicators by identity.
/// </summary>
/// <remarks>
/// Explicit rather than the BCL's ReferenceEqualityComparer, which is .NET 5+ and is shadowed on the older
/// targets by an inaccessible polyfill - the resulting CS0122 depends on which framework is building, which
/// is a poor thing to leave to chance in a library targeting three.
/// </remarks>
internal sealed class IndicatorIdentity : IEqualityComparer<IIndicator>
{
    internal static readonly IndicatorIdentity Comparer = new();

    public bool Equals(IIndicator? x, IIndicator? y) => ReferenceEquals(x, y);

    public int GetHashCode(IIndicator obj) => System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(obj);
}

/// <summary>
/// Drives the arithmetic a caller wrote, over the same bars the built-in indicators saw.
/// </summary>
/// <remarks>
/// <para>
/// A custom indicator supplies only <c>Update</c>, called once per bar in order, and this feeds it. The same
/// state is driven over a finite source and over a live one, which is what makes it impossible for a custom
/// indicator's batch and streaming forms to disagree - there is only one form.
/// </para>
/// <para>
/// Components and chained sources are computed first. An indicator reached through <c>Uses</c> or <c>Of</c> is
/// a node like any other, so it is computed once for the run however many indicators asked for it.
/// </para>
/// </remarks>
internal sealed class CustomIndicatorEngine
{
    private readonly Dictionary<IIndicator, double[][]> _computed = new(IndicatorIdentity.Comparer);

    // Of() refuses a cycle it can see in the Source chain, which is not every cycle: a component reached
    // through Uses(), or a mix of the two, closes a loop Of() never looks at. Compute recurses before it
    // records anything in _computed, so such a graph recurses until the stack ends. This is what is
    // currently being visited, and reaching one of them again is the cycle.
    private readonly HashSet<IIndicator> _visiting = new(IndicatorIdentity.Comparer);
    private readonly IReadOnlyList<Bar> _bars;
    private readonly bool _finiteInputValidated;
    private static readonly BarTimeframe Timeframe = BarTimeframe.Minutes(1);

    private readonly Func<IIndicator, double[][]?> _resolveBuiltIn;

    // The bars of a second named source, for an indicator that pairs the run's bars with them by time.
    private readonly Func<ISecondSourceIndicator, IReadOnlyList<Bar>?>? _resolveSecondSource;

    // A built-in the evaluator could not be asked for - because it reads another indicator's series, or
    // takes a component the evaluator has no handle for - is driven here instead, through the same
    // streaming state the live run drives it with. Component substitution needs no path of its own: a
    // component is another node in this graph, which is what the graph was for.
    private readonly Func<IIndicator, (object? State, IReadOnlyList<IndicatorOutput>? Keys)>? _createBuiltInState;

    // Runs a built-in's own calculation with the one average it asks for answered by a caller's series,
    // and reports how many averages it asked for - one means the substitution was unambiguous.
    // The third argument is the series the indicator reads through Of(), or null when it reads the bars.
    private readonly Func<IIndicator, IReadOnlyList<Func<IReadOnlyList<double>, int, IReadOnlyList<double>>>,
        double[]?, (double[][]? Values, int Requests)>? _computeWithAverage;

    /// <summary>Runs an indicator over a series of values rather than over the bars' own closes.</summary>
    /// <remarks>
    /// The same rewriting <c>Of()</c> does: the bar keeps its high, low and volume, and its close becomes
    /// the value being smoothed. That is what lets a caller's average apply to a true range or an
    /// oscillator and not only to price.
    /// </remarks>
    internal IReadOnlyList<double> RunOver(IIndicator indicator, IReadOnlyList<double> series)
    {
        var state = indicator switch
        {
            IndicatorBase single => single.CreateState(),
            MultiOutputIndicatorBase multi => multi.CreateState(),
            _ => null
        };

        if (state is null && indicator is IBuiltInIndicator && _createBuiltInState is not null)
            (state, _) = _createBuiltInState(indicator);
        if (state is not IIndicatorState && state is not IStreamingIndicatorState)
            throw new NotSupportedException(indicator.GetType().Name + " cannot supply a scalar average state.");
        // The series arrives as each bar's close; a state that reads another series by default must read it.
        // The live route's ComponentSmoother does the same, so the two agree.
        if (state is Streaming.ICustomInputConsumer consumer) consumer.ReadCloseAsInput();

        var values = new double[series.Count];
        try
        {
            for (var i = 0; i < series.Count && i < _bars.Count; i++)
            {
                var bar = WithClose(_bars[i], series[i]);
                Validation.IndicatorInputDomain.For(indicator).Validate(bar);
                values[i] = state is IIndicatorState simple ? simple.Update(bar)
                    : ((IStreamingIndicatorState)state).Update(ToOhlcv(bar), isFinal: true, includeOutputs: false).Value;
                Validation.IndicatorOutputPolicy.Validate(indicator, 0, i, values[i]);
            }
            return values;
        }
        finally
        {
            (state as IDisposable)?.Dispose();
        }
    }

    /// <summary>
    /// Whether a built-in's components say more than its options type can: several separately configured
    /// stages, or a caller's own average that no MovingAvgType names.
    /// </summary>
    internal static bool NeedsComponentSubstitution(IIndicator indicator) =>
        indicator.Components.Count > 1
        || indicator.Components.Any(component => component is not IBuiltInMovingAverage);

    internal CustomIndicatorEngine(IReadOnlyList<Bar> bars, Func<IIndicator, double[][]?> resolveBuiltIn,
        Func<IIndicator, (object? State, IReadOnlyList<IndicatorOutput>? Keys)>? createBuiltInState = null,
        Func<IIndicator, IReadOnlyList<Func<IReadOnlyList<double>, int, IReadOnlyList<double>>>,
            double[]?, (double[][]? Values, int Requests)>? computeWithAverage = null,
        bool finiteInputValidated = false, Func<ISecondSourceIndicator, IReadOnlyList<Bar>?>? resolveSecondSource = null)
    {
        _bars = bars;
        _resolveSecondSource = resolveSecondSource;
        _finiteInputValidated = finiteInputValidated;
        _resolveBuiltIn = resolveBuiltIn;
        _createBuiltInState = createBuiltInState;
        _computeWithAverage = computeWithAverage;
    }

    private static OhlcvBar ToOhlcv(in Bar bar) =>
        new("history", Timeframe, bar.Time, bar.Time, bar.Open, bar.High, bar.Low, bar.Close, bar.Volume, true);

    /// <summary>Computes an indicator and everything it depends on, once each.</summary>
    /// <exception cref="InvalidOperationException">Thrown when the graph cannot be computed.</exception>
    internal double[][] Compute(IIndicator indicator)
    {
        if (_computed.TryGetValue(indicator, out var already))
        {
            return already;
        }

        if (!_visiting.Add(indicator))
        {
            throw new InvalidOperationException(
                indicator.GetType().Name + " depends on itself through its components or its source. "
                + "An indicator cannot be part of what it reads.");
        }

        try
        {

        // A built-in was computed by the evaluator, which is the whole point of routing them there: the
        // custom engine never re-implements a calculation the library already has.
        var domain = Validation.IndicatorInputDomain.StableFor(indicator);
        var rawFinite = _finiteInputValidated && ReferenceEquals(domain, Validation.IndicatorInputDomain.Finite);
        if (indicator.Source is null && !rawFinite)
            foreach (var bar in _bars) (domain ?? Validation.IndicatorInputDomain.For(indicator)).Validate(bar);
        var builtIn = _resolveBuiltIn(indicator);
        if (builtIn is not null)
        {
            return Remember(indicator, builtIn);
        }

        if (indicator is SecondSourceIndicatorBase paired)
        {
            var second = _resolveSecondSource?.Invoke(paired) ?? throw new InvalidOperationException(
                paired.GetType().Name + " reads the second source '" + paired.SecondSource + "', and this run has none.");
            return Remember(indicator, paired.CalculateHistory(_bars, second));
        }

        if (indicator is IHistoricalIndicator historical)
        {
            var selected = _bars;
            if (indicator.Source is not null)
            {
                var source = Compute(indicator.Source)[IndicatorContract.PrimaryOutput(indicator.Source).Slot];
                selected = _bars.Select((bar, i) => WithClose(bar, source[i])).ToArray();
                foreach (var bar in selected) Validation.IndicatorInputDomain.For(indicator).Validate(bar);
            }
            return Remember(indicator, historical.CalculateHistory(selected));
        }

        // ZigZag redraws prior legs and therefore requires the complete selected
        // series. A streaming state cannot represent its published path.
        if (indicator is IBuiltInIndicator wholeSeries && wholeSeries.BatchName == IndicatorName.ZigZag
            && wholeSeries.CreateOptions() is Builder.Specs.ZigZagSpecOptions zigZagOptions)
        {
            var data = new StockData(_bars.Select(b => b.Open), _bars.Select(b => b.High),
                _bars.Select(b => b.Low), _bars.Select(b => b.Close), _bars.Select(b => b.Volume), _bars.Select(b => b.Time));
            if (indicator.Source is not null)
                data.SetCustomValues(Compute(indicator.Source)[IndicatorContract.PrimaryOutput(indicator.Source).Slot].ToList());
            using var context = new Builder.Compute.ComputeContext();
            using var path = Builder.Compute.IndicatorCompute.ComputeZigZagFast(data, context, zigZagOptions.Deviation);
            return Remember(indicator, new[] { path.Span.ToArray() });
        }

        // The indicator's own arithmetic first, even for a built-in. A built-in that was handed a
        // component the options type cannot name supplies a composed state that reads that component, and
        // that is the whole answer; only one with nothing of its own falls through to the streaming state
        // the batch calculation is held to.
        IReadOnlyList<IndicatorOutput>? streamingKeys = null;
        var state = indicator switch
        {
            IndicatorBase single => single.CreateState(),
            MultiOutputIndicatorBase multi => multi.CreateState(),
            _ => null
        };

        if (state is null && indicator is IBuiltInIndicator && _createBuiltInState is not null)
        {
            // Options carry one average kind. Preserve every supplied stage when that cannot
            // describe the composition, including built-ins before or after custom averages.
            var needsSubstitution = NeedsComponentSubstitution(indicator);
            var substitutes = needsSubstitution ? indicator.Components.ToList() : new List<IIndicator>();

            var substitute = substitutes.Count > 0 ? substitutes[0] : null;
            // A substituted component smooths the series it is handed, so a source given to it with Of() would
            // be silently ignored. Refuse it by name instead.
            var sourced = substitutes.FirstOrDefault(component => component.Source is not null);
            if (sourced is not null)
                throw new NotSupportedException(sourced.GetType().Name + " is a component and smooths the series "
                    + indicator.GetType().Name + " hands it; it cannot also read the source given with Of().");

            if (substitute is not null && _computeWithAverage is not null)
            {
                // The indicator's own calculation, with the single average it asks for answered by the
                // caller's series. Nothing is re-implemented, so the substitution is exact - and if it
                // asked for more than one average, which of them was meant is ambiguous and it refuses
                // rather than swapping the wrong one.
                var factories = substitutes
                    .Select<IIndicator, Func<IReadOnlyList<double>, int, IReadOnlyList<double>>>(
                        component => (series, _) => RunOver(component, series))
                    .ToList();
                // Of() hands the indicator another series in place of the close; the batch calculation has to
                // be given that series too, or it computes over the bars and ignores the chain.
                var chainedInput = indicator.Source is null
                    ? null
                    : Compute(indicator.Source)[IndicatorContract.PrimaryOutput(indicator.Source).Slot];
                var (substituted, requests) = _computeWithAverage(indicator, factories, chainedInput);
                if (substituted is not null)
                {
                    return Remember(indicator, substituted);
                }

                throw new NotSupportedException(
                    indicator.GetType().Name + " cannot take " + substitute.GetType().Name
                    + " that way: it asks for " + requests + " averages and was given "
                    + substitutes.Count + ". Supply one per average it smooths with, or name a "
                    + "MovingAvgType, which applies to all of them.");
            }

            (state, streamingKeys) = _createBuiltInState(indicator);
        }

        if (state is null)
        {
            throw new InvalidOperationException(
                indicator.GetType().Name + " supplies no arithmetic and is not a built-in indicator.");
        }

        // Depth first, so a component is ready before the indicator that reads it. Recursion terminates
        // because _visiting refuses a graph that comes back to something already on the stack.
        using var stateLifetime = state as IDisposable;
        var components = new double[indicator.Components.Count][];
        for (var i = 0; i < indicator.Components.Count; i++)
        {
            components[i] = Compute(indicator.Components[i])[IndicatorContract.PrimaryOutput(indicator.Components[i]).Slot];
        }

        var chained = indicator.Source is null ? null : Compute(indicator.Source)[IndicatorContract.PrimaryOutput(indicator.Source).Slot];

        var outputCount = indicator.Outputs.Count;
        var results = new double[outputCount][];
        for (var i = 0; i < outputCount; i++)
        {
            results[i] = new double[_bars.Count];
        }

        if (rawFinite && chained is null && _bars is OwnedBarHistory owned
            && state is IOwnedHistoryBatchState batchState && batchState.TryComputeBatch(owned, results))
        {
            // This sealed indicator has no startup callback. Its batch loop writes
            // asin only for [-1,1], and otherwise leaves zero; presence is 0 or 1.
            // Both columns are therefore finite by construction.
            if (indicator is PriceCircularTransform { Operation: PriceCircularOperation.ArcSine })
            {
                _computed[indicator] = results;
                return results;
            }
            return Remember(indicator, results);
        }

        var componentValues = new double[components.Length];
        var outputValues = new double[outputCount];

        for (var bar = 0; bar < _bars.Count; bar++)
        {
            // A chained indicator reads the series it was given rather than the close, which is what Of()
            // means. The rest of the bar is left alone: an indicator reading highs and lows still gets them.
            if (chained is not null && state is ICustomInputConsumer consumer) consumer.ReadCloseAsInput();
            var input = chained is null ? _bars[bar] : WithClose(_bars[bar], chained[bar]);
            if (chained is not null || !rawFinite)
                (domain ?? Validation.IndicatorInputDomain.For(indicator)).Validate(input);

            for (var i = 0; i < components.Length; i++)
            {
                componentValues[i] = components[i][bar];
            }

            switch (state)
            {
                // The same adaptation LiveIndicatorRun makes, so a built-in reached through Of() or given a
                // component computes here exactly what it computes there.
                case IStreamingIndicatorState streaming:
                    {
                        var streamed = streaming.Update(ToOhlcv(input), isFinal: true, includeOutputs: true);
                        results[0][bar] = IndicatorContract.NativePrimary(indicator, streamed);

                        if (outputCount > 1 && streamed.Outputs is not null && streamingKeys is not null)
                        {
                            for (var i = 0; i < outputCount && i < streamingKeys.Count; i++)
                            {
                                results[i][bar] = streamed.Outputs.TryGetValue(streamingKeys[i].ToKey(), out var v)
                                    ? v
                                    : streamed.Value;
                            }
                        }

                        break;
                    }

                case IIndicatorState single:
                    results[0][bar] = single.Update(in input);
                    break;

                case IComposedIndicatorState composed:
                    results[0][bar] = composed.Update(in input, componentValues);
                    break;

                case IMultiOutputState multi:
                    Array.Clear(outputValues, 0, outputValues.Length);
                    multi.Update(in input, outputValues);
                    for (var i = 0; i < outputCount; i++)
                    {
                        results[i][bar] = outputValues[i];
                    }

                    break;

                case IComposedMultiOutputState composedMulti:
                    Array.Clear(outputValues, 0, outputValues.Length);
                    composedMulti.Update(in input, componentValues, outputValues);
                    for (var i = 0; i < outputCount; i++)
                    {
                        results[i][bar] = outputValues[i];
                    }

                    break;

                default:
                    throw new InvalidOperationException(
                        indicator.GetType().Name + " returned a " + state.GetType().Name
                        + ", which is not a state this engine can drive.");
            }
        }

        return Remember(indicator, results);
        }
        finally
        {
            _visiting.Remove(indicator);
        }
    }

    private static Bar WithClose(in Bar bar, double close) =>
        new(bar.Time, bar.Open, bar.High, bar.Low, close, bar.Volume);

    private double[][] Remember(IIndicator indicator, double[][] values)
    {
        for (var slot = 0; slot < values.Length; slot++)
            for (var i = 0; i < values[slot].Length; i++)
                Validation.IndicatorOutputPolicy.Validate(indicator, slot, i, values[slot][i]);
        _computed[indicator] = values;
        return values;
    }
}
