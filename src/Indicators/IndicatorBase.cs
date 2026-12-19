//     Ooples Finance Stock Indicator Library
//     https://ooples.github.io/OoplesFinance.StockIndicators/
//
//     Copyright © Franklin Moormann, 2020-2022
//     cheatcountry@gmail.com
//
//     This library is free software and it uses the Apache 2.0 license
//     so if you are going to re-use or modify my code then I just ask
//     that you include my copyright info and my contact info in a comment

using OoplesFinance.StockIndicators.Builder.Specs;

namespace OoplesFinance.StockIndicators.Indicators;

/// <summary>
/// One series an indicator publishes.
/// </summary>
/// <remarks>
/// Constructed only by <see cref="IndicatorBase"/> and <see cref="MultiOutputIndicatorBase"/>, so the only way a
/// caller obtains one is through a typed member of the indicator that publishes it.
/// </remarks>
internal sealed class IndicatorOutputHandle : IIndicatorOutput
{
    internal IndicatorOutputHandle(IIndicator indicator, int slot)
    {
        Indicator = indicator;
        Slot = slot;
    }

    /// <inheritdoc/>
    public IIndicator Indicator { get; }

    /// <inheritdoc/>
    public int Slot { get; }
}

/// <summary>
/// What a built-in indicator additionally knows: the batch indicator it stands for, and how to build the
/// options the compute layer dispatches on.
/// </summary>
/// <remarks>
/// Internal on purpose, and deliberately NOT part of <see cref="IIndicator"/>. <see cref="IndicatorName"/> is
/// a closed enum of this library's own indicators, so requiring it publicly would make a caller's own
/// indicator impossible to write - which is exactly what <c>IStreamingIndicatorState.Name</c> does today.
/// </remarks>
internal interface IBuiltInIndicator
{
    /// <summary>The batch indicator this stands for.</summary>
    IndicatorName BatchName { get; }

    /// <summary>The single output this stands for, when it stands for one of several.</summary>
    IndicatorOutput? BatchOutput { get; }

    /// <summary>Builds the options the compute layer dispatches on.</summary>
    IIndicatorSpecOptions CreateOptions();
}

/// <summary>
/// An indicator publishing one series.
/// </summary>
/// <remarks>
/// <para>
/// Derive from this, return a state from <see cref="CreateState"/>, and everything else - taking part in
/// chaining, being someone else's component, having components of its own, running over history and over a
/// live feed - comes from here. The library's own generated indicators derive from this same class on the
/// same terms.
/// </para>
/// </remarks>
public abstract class IndicatorBase : IIndicator
{
    private static readonly Type[] ComputeSignature = [typeof(Bar).MakeByRefType()];
    private readonly IIndicatorOutput[] _outputs;
    private IIndicator[] _components = [];
    private AuthoringCore _authoring = new();

    /// <summary>Creates an indicator publishing a single series, which is the indicator itself.</summary>
    protected IndicatorBase()
    {
        // A single-output indicator is its own output. That is what lets run[rsi] work without naming one,
        // and it is why "no primary declared" is not a mistake this shape can make.
        _outputs = [new IndicatorOutputHandle(this, 0)];
    }

    /// <inheritdoc/>
    public IIndicator? Source { get; private set; }

    /// <inheritdoc/>
    public IReadOnlyList<IIndicatorOutput> Outputs => _outputs;

    /// <inheritdoc/>
    public IReadOnlyList<IIndicator> Components => _components;

    /// <inheritdoc/>
    /// <remarks>
    /// The largest property marked <see cref="WarmupAttribute"/>, or 0. Override when the number has to be
    /// derived rather than stated.
    /// </remarks>
    public virtual int WarmupBars => AuthoringCore.DeclaredWarmup(this);

    /// <summary>The single series this indicator publishes.</summary>
    public IIndicatorOutput Value => _outputs[0];

    /// <summary>How many previous bars <see cref="PreviousAt"/> can reach. One unless overridden.</summary>
    protected virtual int Lookback => 1;

    /// <summary>The previous bar; a zeroed bar before the first one has passed.</summary>
    protected Bar Previous => _authoring.PreviousAt(1);

    /// <summary>The bar <paramref name="n"/> bars back; a zeroed bar before that many have passed.</summary>
    /// <exception cref="ArgumentOutOfRangeException">Thrown when n is below 1 or above <see cref="Lookback"/>.</exception>
    protected Bar PreviousAt(int n) => _authoring.PreviousAt(n);

    /// <summary>
    /// The indicator's arithmetic: this bar's value. Override this, and the base does everything else.
    /// </summary>
    /// <remarks>
    /// Runs on a per-run copy of the indicator, so fields declared with <see cref="Track{T}"/> belong to the run.
    /// When the indicator reads another indicator's series through <c>Of</c>, the bar's close is that series.
    /// </remarks>
    /// <exception cref="NotSupportedException">Thrown when not overridden.</exception>
    protected virtual double Compute(in Bar bar) =>
        throw new NotSupportedException(GetType().Name + " does not override Compute.");

    /// <summary>
    /// Declares a primitive the arithmetic keeps between bars, such as a <see cref="Rolling.Max"/>. Assign the
    /// result to a field: each run gets its own instance, built from <paramref name="factory"/>.
    /// </summary>
    /// <exception cref="ArgumentNullException">Thrown when factory is null.</exception>
    protected T Track<T>(Func<T> factory) where T : class => _authoring.Track(factory);

    /// <summary>
    /// Uses a whole indicator inside this one. It joins the run's graph, is computed once however many
    /// indicators use it, and its value for each bar is in the returned component's <see cref="Component.Value"/>.
    /// </summary>
    /// <exception cref="ArgumentNullException">Thrown when component is null.</exception>
    protected Component Use(IIndicator component)
    {
        if (component is null) throw new ArgumentNullException(nameof(component));
        if (IndicatorGraph.Reads(component, this))
        {
            throw new InvalidOperationException(
                "An indicator cannot use a series that is computed from itself.");
        }

        var index = _components.Length;
        _components = [.. _components, component];
        return Track(() => new Component(index));
    }

    /// <summary>
    /// Reads <paramref name="source"/>'s series instead of the bars.
    /// </summary>
    /// <exception cref="ArgumentNullException">Thrown when source is null.</exception>
    /// <exception cref="InvalidOperationException">Thrown when the chain would read itself.</exception>
    public IndicatorBase Of(IIndicator source)
    {
        if (source is null) throw new ArgumentNullException(nameof(source));

        // Caught here rather than as a stack overflow inside the evaluator, or a cycle error naming handles
        // the caller never saw.
        // Components close loops too, through Use or a pair's inputs.
        if (IndicatorGraph.Reads(source, this))
        {
            throw new InvalidOperationException(
                "An indicator cannot read a series that is computed from itself.");
        }

        Source = source;
        return this;
    }

    /// <summary>
    /// Declares the indicators this one is built from, in the order its state receives them.
    /// </summary>
    /// <remarks>
    /// A component is a node in the same graph as anything else, so one component shared by several
    /// indicators is computed once for the run rather than once per consumer.
    /// </remarks>
    /// <exception cref="ArgumentNullException">Thrown when components, or any of them, is null.</exception>
    protected void Uses(params IIndicator[] components)
    {
        if (components is null) throw new ArgumentNullException(nameof(components));

        foreach (var component in components)
        {
            if (component is null)
            {
                throw new ArgumentNullException(nameof(components), "A component cannot be null.");
            }
        }

        _components = components;
    }

    /// <summary>
    /// Creates the arithmetic. Return an <see cref="IIndicatorState"/>, or an
    /// <see cref="IComposedIndicatorState"/> when the indicator declared components.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Called once per run, never shared between runs, so a state is free to hold whatever it needs without
    /// worrying about another run's bars arriving in it.
    /// </para>
    /// <para>
    /// Virtual rather than abstract, and returning <see langword="null"/> by default, because a generated
    /// indicator is not its own arithmetic: it names a batch indicator through <see cref="IBuiltInIndicator"/>
    /// and the compute layer supplies the calculation. Exactly one of the two has to be true of any
    /// indicator, which is what <c>RequireComputable</c> checks.
    /// </para>
    /// </remarks>
    protected internal virtual object? CreateState() =>
        AuthoringCore.Overrides(GetType(), typeof(IndicatorBase), ComputeSignature)
            ? _components.Length == 0 ? new AuthoredState(this) : new AuthoredComposedState(this)
            : null;

    private IndicatorBase ForRun()
    {
        var copy = (IndicatorBase)MemberwiseClone();
        copy._authoring = _authoring.ForRun(copy, Lookback, _components.Length, typeof(IndicatorBase));
        return copy;
    }

    private double Step(in Bar bar)
    {
        var value = Compute(in bar);
        _authoring.Remember(in bar);
        return value;
    }

    // Each run's tracked primitives are its own, so the state disposes them when it is reset or disposed.
    private sealed class AuthoredState(IndicatorBase owner) : IIndicatorState, IDisposable
    {
        private IndicatorBase _run = owner.ForRun();

        public void Reset()
        {
            // The fresh run first: if it cannot be made, this state keeps the run it had, still usable.
            var next = owner.ForRun();
            _run._authoring.Dispose();
            _run = next;
        }

        public double Update(in Bar bar) => _run.Step(in bar);

        public void Dispose() => _run._authoring.Dispose();
    }

    private sealed class AuthoredComposedState(IndicatorBase owner) : IComposedIndicatorState, IDisposable
    {
        private IndicatorBase _run = owner.ForRun();

        public void Reset()
        {
            // The fresh run first: if it cannot be made, this state keeps the run it had, still usable.
            var next = owner.ForRun();
            _run._authoring.Dispose();
            _run = next;
        }

        public void Dispose() => _run._authoring.Dispose();

        public double Update(in Bar bar, ReadOnlySpan<double> components)
        {
            _run._authoring.SetComponents(components);
            return _run.Step(in bar);
        }
    }
}

/// <summary>
/// An indicator publishing several series.
/// </summary>
public abstract class MultiOutputIndicatorBase : IMultiOutputIndicator, IPrimaryOutputIndicator
{
    private static readonly Type[] ComputeSignature = [typeof(Bar).MakeByRefType(), typeof(Span<double>)];
    private readonly IIndicatorOutput[] _outputs;
    private IIndicator[] _components = [];
    private AuthoringCore _authoring = new();

    /// <summary>Creates an indicator publishing <paramref name="outputCount"/> series.</summary>
    /// <exception cref="ArgumentOutOfRangeException">Thrown when fewer than two outputs are declared.</exception>
    protected MultiOutputIndicatorBase(int outputCount)
    {
        if (outputCount < 2)
        {
            throw new ArgumentOutOfRangeException(nameof(outputCount),
                "A multi-output indicator publishes at least two series; derive from IndicatorBase for one.");
        }

        _outputs = new IIndicatorOutput[outputCount];
        for (var i = 0; i < outputCount; i++)
        {
            _outputs[i] = new IndicatorOutputHandle(this, i);
        }
    }

    /// <inheritdoc/>
    public IIndicator? Source { get; private set; }

    /// <inheritdoc/>
    public IReadOnlyList<IIndicatorOutput> Outputs => _outputs;

    /// <inheritdoc/>
    public IReadOnlyList<IIndicator> Components => _components;

    /// <inheritdoc/>
    /// <remarks>The largest property marked <see cref="WarmupAttribute"/>, or 0.</remarks>
    public virtual int WarmupBars => AuthoringCore.DeclaredWarmup(this);

    /// <summary>How many previous bars <see cref="PreviousAt"/> can reach. One unless overridden.</summary>
    protected virtual int Lookback => 1;

    /// <summary>The previous bar; a zeroed bar before the first one has passed.</summary>
    protected Bar Previous => _authoring.PreviousAt(1);

    /// <summary>The bar <paramref name="n"/> bars back; a zeroed bar before that many have passed.</summary>
    /// <exception cref="ArgumentOutOfRangeException">Thrown when n is below 1 or above <see cref="Lookback"/>.</exception>
    protected Bar PreviousAt(int n) => _authoring.PreviousAt(n);

    /// <summary>
    /// The indicator's arithmetic: writes this bar's value of each declared output, in declaration order.
    /// </summary>
    /// <exception cref="NotSupportedException">Thrown when not overridden.</exception>
    protected virtual void Compute(in Bar bar, Span<double> outputs) =>
        throw new NotSupportedException(GetType().Name + " does not override Compute.");

    /// <summary>Declares a primitive the arithmetic keeps between bars; each run gets its own instance.</summary>
    /// <exception cref="ArgumentNullException">Thrown when factory is null.</exception>
    protected T Track<T>(Func<T> factory) where T : class => _authoring.Track(factory);

    /// <summary>Uses a whole indicator inside this one, computed once per run.</summary>
    /// <exception cref="ArgumentNullException">Thrown when component is null.</exception>
    protected Component Use(IIndicator component)
    {
        if (component is null) throw new ArgumentNullException(nameof(component));
        if (IndicatorGraph.Reads(component, this))
        {
            throw new InvalidOperationException(
                "An indicator cannot use a series that is computed from itself.");
        }

        var index = _components.Length;
        _components = [.. _components, component];
        return Track(() => new Component(index));
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Declaration order by default; the generated types override this with the member the indicator is
    /// named for, which is not always the first series the batch publishes.
    /// </remarks>
    public virtual IIndicatorOutput PrimaryOutput => _outputs[0];

    /// <summary>The outputs declared by this indicator, for assigning to its typed members.</summary>
    protected OutputSet DeclaredOutputs => new(_outputs);

    /// <summary>Reads <paramref name="source"/>'s series instead of the bars.</summary>
    /// <exception cref="ArgumentNullException">Thrown when source is null.</exception>
    /// <exception cref="InvalidOperationException">Thrown when the chain would read itself.</exception>
    public MultiOutputIndicatorBase Of(IIndicator source)
    {
        if (source is null) throw new ArgumentNullException(nameof(source));

        // Components close loops too, through Use or a pair's inputs.
        if (IndicatorGraph.Reads(source, this))
        {
            throw new InvalidOperationException(
                "An indicator cannot read a series that is computed from itself.");
        }

        Source = source;
        return this;
    }

    /// <summary>Declares the indicators this one is built from.</summary>
    /// <exception cref="ArgumentNullException">Thrown when components, or any of them, is null.</exception>
    protected void Uses(params IIndicator[] components)
    {
        if (components is null) throw new ArgumentNullException(nameof(components));

        foreach (var component in components)
        {
            if (component is null)
            {
                throw new ArgumentNullException(nameof(components), "A component cannot be null.");
            }
        }

        _components = components;
    }

    /// <summary>
    /// Creates the arithmetic. Return an <see cref="IMultiOutputState"/>, or an
    /// <see cref="IComposedMultiOutputState"/> when the indicator declared components.
    /// </summary>
    /// <remarks>
    /// Virtual for the same reason as <see cref="IndicatorBase.CreateState"/>: a generated indicator routes to the
    /// compute layer instead of carrying its own arithmetic.
    /// </remarks>
    protected internal virtual object? CreateState() =>
        AuthoringCore.Overrides(GetType(), typeof(MultiOutputIndicatorBase), ComputeSignature)
            ? _components.Length == 0 ? new AuthoredState(this) : new AuthoredComposedState(this)
            : null;

    private MultiOutputIndicatorBase ForRun()
    {
        var copy = (MultiOutputIndicatorBase)MemberwiseClone();
        copy._authoring = _authoring.ForRun(copy, Lookback, _components.Length, typeof(MultiOutputIndicatorBase));
        return copy;
    }

    private void Step(in Bar bar, Span<double> outputs)
    {
        Compute(in bar, outputs);
        _authoring.Remember(in bar);
    }

    private sealed class AuthoredState(MultiOutputIndicatorBase owner) : IMultiOutputState, IDisposable
    {
        private MultiOutputIndicatorBase _run = owner.ForRun();

        public void Reset()
        {
            // The fresh run first: if it cannot be made, this state keeps the run it had, still usable.
            var next = owner.ForRun();
            _run._authoring.Dispose();
            _run = next;
        }

        public void Update(in Bar bar, Span<double> outputs) => _run.Step(in bar, outputs);

        public void Dispose() => _run._authoring.Dispose();
    }

    private sealed class AuthoredComposedState(MultiOutputIndicatorBase owner) : IComposedMultiOutputState, IDisposable
    {
        private MultiOutputIndicatorBase _run = owner.ForRun();

        public void Reset()
        {
            // The fresh run first: if it cannot be made, this state keeps the run it had, still usable.
            var next = owner.ForRun();
            _run._authoring.Dispose();
            _run = next;
        }

        public void Dispose() => _run._authoring.Dispose();

        public void Update(in Bar bar, ReadOnlySpan<double> components, Span<double> outputs)
        {
            _run._authoring.SetComponents(components);
            _run.Step(in bar, outputs);
        }
    }
}

/// <summary>
/// The outputs a multi-output indicator declared, ready to be deconstructed into its typed members.
/// </summary>
/// <remarks>
/// Deconstruction rather than indexing, so <c>(Upper, Middle, Lower) = DeclaredOutputs;</c> fails to compile
/// when the count and the members disagree - a mismatch that an indexer would turn into a runtime surprise
/// somewhere far from the constructor that caused it.
/// </remarks>
public readonly struct OutputSet
{
    private readonly IIndicatorOutput[] _outputs;

    internal OutputSet(IIndicatorOutput[] outputs) => _outputs = outputs;

    /// <summary>Deconstructs two declared outputs.</summary>
    /// <exception cref="InvalidOperationException">Thrown when a different number was declared.</exception>
    public void Deconstruct(out IIndicatorOutput first, out IIndicatorOutput second)
    {
        Require(2);
        first = _outputs[0];
        second = _outputs[1];
    }

    /// <summary>Deconstructs three declared outputs.</summary>
    /// <exception cref="InvalidOperationException">Thrown when a different number was declared.</exception>
    public void Deconstruct(out IIndicatorOutput first, out IIndicatorOutput second, out IIndicatorOutput third)
    {
        Require(3);
        first = _outputs[0];
        second = _outputs[1];
        third = _outputs[2];
    }

    /// <summary>Deconstructs four declared outputs.</summary>
    /// <exception cref="InvalidOperationException">Thrown when a different number was declared.</exception>
    public void Deconstruct(out IIndicatorOutput first, out IIndicatorOutput second, out IIndicatorOutput third,
        out IIndicatorOutput fourth)
    {
        Require(4);
        first = _outputs[0];
        second = _outputs[1];
        third = _outputs[2];
        fourth = _outputs[3];
    }

    /// <summary>Deconstructs five declared outputs.</summary>
    /// <exception cref="InvalidOperationException">Thrown when a different number was declared.</exception>
    public void Deconstruct(out IIndicatorOutput first, out IIndicatorOutput second, out IIndicatorOutput third,
        out IIndicatorOutput fourth, out IIndicatorOutput fifth)
    {
        Require(5);
        first = _outputs[0];
        second = _outputs[1];
        third = _outputs[2];
        fourth = _outputs[3];
        fifth = _outputs[4];
    }

    private void Require(int count)
    {
        var declared = _outputs?.Length ?? 0;
        if (declared != count)
        {
            throw new InvalidOperationException(
                "This indicator declared " + declared + " outputs but is assigning " + count + ".");
        }
    }
}

/// <summary>Walks what an indicator reads.</summary>
internal static class IndicatorGraph
{
    /// <summary>Whether <paramref name="candidate"/> is <paramref name="target"/> or is computed from it.</summary>
    /// <remarks>Walks both the Source chain and the components, since either can close a loop.</remarks>
    internal static bool Reads(IIndicator candidate, IIndicator target)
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
            // A caller's own IIndicator may hand back no component list, or a null entry in one.
            if (next.Components is not { } components) continue;
            foreach (var component in components)
            {
                if (component is not null) pending.Push(component);
            }
        }

        return false;
    }
}
