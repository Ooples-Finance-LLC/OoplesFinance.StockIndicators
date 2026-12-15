using OoplesFinance.StockIndicators.Builder.Compute;
using OoplesFinance.StockIndicators.Builder.Specs;
using OoplesFinance.StockIndicators.Models;

namespace OoplesFinance.StockIndicators.Builder;

/// <summary>
/// Computes a built-in indicator's batch series over a run's own bars.
/// </summary>
/// <remarks>
/// <para>
/// The typed run's evaluator for a built-in that reads the bars and nothing else. It answers with the batch
/// calculation's fast arm when there is one and the indicator's streaming state otherwise, the two routes the
/// v1 surface has always used, so a typed run publishes the numbers the batch publishes.
/// </para>
/// <para>
/// The columns are assembled from the bars the first time a built-in is asked for, and validated then, once.
/// A run of custom indicators never pays for them.
/// </para>
/// </remarks>
internal sealed class BuiltInBatchExecutor : IDisposable
{
    private readonly Lazy<StockData> _batch;
    private readonly ComputeContext _context = new();
    private bool _validated;

    internal BuiltInBatchExecutor(Lazy<StockData> batch)
    {
        _batch = batch ?? throw new ArgumentNullException(nameof(batch));
    }

    /// <summary>The series <paramref name="spec"/> names, in an array the caller owns.</summary>
    /// <exception cref="ArgumentOutOfRangeException">Thrown when a column holds a non-finite value.</exception>
    internal double[] Compute(IndicatorSpec spec)
    {
        if (spec is null) throw new ArgumentNullException(nameof(spec));
        var data = _batch.Value;
        if (!_validated)
        {
            Validation.BatchInputValidation.Validate(data);
            _validated = true;
        }

        if (IndicatorCompute.TryComputeFast(data, spec, _context) is { } buffer)
        {
            // The buffer is rented from this executor's pool; the run keeps a copy that outlives it.
            using (buffer)
                return buffer.Span.ToArray();
        }

        var state = StatefulIndicatorFactory.Create(spec);
        try
        {
            return BatchCompute.ComputeAll(data, state, spec.Output);
        }
        finally
        {
            (state as IDisposable)?.Dispose();
        }
    }

    public void Dispose() => _context.Dispose();
}
