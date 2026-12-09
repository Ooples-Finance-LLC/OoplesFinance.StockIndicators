using OoplesFinance.StockIndicators.Indicators;

namespace OoplesFinance.StockIndicators.Builder;

/// <summary>
/// Drives a built-in with substituted average components one bar at a time, for a source that has not
/// run out.
/// </summary>
/// <remarks>
/// <para>
/// A built-in's streaming state picks its averages from the single MovingAvgType in its options, so it
/// cannot be handed several separately configured stages or a caller's own average. The finite path
/// answers those by running the indicator's own batch calculation with each average it asks for answered
/// by the matching component, and each component is a node driven by its own state over the series it
/// smooths. This state runs that same graph over every bar seen so far and publishes the newest bar.
/// </para>
/// <para>
/// Nothing is re-implemented, so each published value is the value the finite source computes for the same
/// bars. The cost is a pass over the bars seen so far per bar, which is the price of exactness for an
/// arbitrary composition: the parent's arithmetic exists only as a batch calculation.
/// </para>
/// </remarks>
internal sealed class ComponentSubstitutionState : IMultiOutputState
{
    private readonly Func<IReadOnlyList<Bar>, double[][]> _compute;
    private readonly List<Bar> _bars = [];

    /// <param name="compute">What the finite source computes for the indicator over the given bars.</param>
    internal ComponentSubstitutionState(Func<IReadOnlyList<Bar>, double[][]> compute)
    {
        _compute = compute;
    }

    public void Reset() => _bars.Clear();

    public void Update(in Bar bar, Span<double> outputs)
    {
        _bars.Add(bar);
        try
        {
            var values = _compute(_bars);
            var last = _bars.Count - 1;
            for (var slot = 0; slot < outputs.Length && slot < values.Length; slot++)
            {
                outputs[slot] = values[slot][last];
            }
        }
        catch
        {
            // A rejected bar is not part of the history the next one is computed over.
            _bars.RemoveAt(_bars.Count - 1);
            throw;
        }
    }
}
