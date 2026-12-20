using OoplesFinance.StockIndicators.Models;
using OoplesFinance.StockIndicators.Streaming;

namespace OoplesFinance.StockIndicators.Builder;

/// <summary>
/// V2-native batch computation using StatefulIndicators.
/// Processes all bars through a streaming indicator to produce batch results.
/// </summary>
internal static class BatchCompute
{
    private static readonly string DefaultSymbol = "DEFAULT";
    private static readonly BarTimeframe DefaultTimeframe = BarTimeframe.Days(1);

    /// <summary>
    /// Computes an indicator for all bars in the stock data.
    /// </summary>
    /// <param name="data">The stock data to compute on.</param>
    /// <param name="state">The stateful indicator to use.</param>
    /// <returns>Array of indicator values for each bar.</returns>
    /// <param name="output">
    /// The named output to read, or null for the indicator's primary value. Passing null for an
    /// indicator with several outputs is what made every band of a multi-output result come back as the
    /// same series: the slot the caller asked for was simply not consulted.
    /// </param>
    public static double[] ComputeAll(StockData data, IStreamingIndicatorState state, IndicatorOutput? output = null)
    {
        // A state publishes its outputs under their keys, so the lookup below is by key.
        var outputKey = output?.ToKey();
        var customInput = data.ActiveCustomInput;
        var hasCustomInput = customInput is { Count: > 0 };
        var preserveRange = false;
        CustomInputRange range = default;
        if (hasCustomInput)
        {
            if (state is ICustomInputConsumer consumer)
            {
                consumer.ReadCloseAsInput();
            }

            preserveRange = state is ICustomInputRangePolicy policy && policy.PreserveOriginalRange;
        }

        var count = hasCustomInput ? Math.Min(data.Count, customInput!.Count) : data.Count;
        var results = new double[count];
        state.Reset();
        if (hasCustomInput)
        {
            range.Reset();
        }

        for (var i = 0; i < count; i++)
        {
            var bar = CreateBar(data, i);
            if (hasCustomInput)
            {
                bar = range.Next(bar, customInput![i], isFinal: true, preserveRange);
            }

            var result = state.Update(bar, isFinal: true, includeOutputs: outputKey is not null);

            // Tested directly rather than through a flag, so the compiler narrows it: after this branch
            // outputKey is known non-null, and the lookup below needs neither a null-forgiving operator
            // nor a coalesce whose fallback could never run.
            if (outputKey is null)
            {
                results[i] = result.Value;
                continue;
            }

            if (result.Outputs is null || !result.Outputs.TryGetValue(outputKey, out var value))
            {
                var available = result.Outputs is null || result.Outputs.Count == 0
                    ? "none"
                    : string.Join(", ", result.Outputs.Keys);

                throw new CalculationException(
                    $"{state.Name} does not publish an output named '{outputKey}'. Available outputs: {available}.");
            }

            results[i] = value;
        }

        return results;
    }

    /// <summary>
    /// Creates an OhlcvBar from stock data at the specified index.
    /// </summary>
    private static OhlcvBar CreateBar(StockData data, int index)
    {
        var dates = data.DateSpan;
        var date = index < dates.Length ? dates[index] : default;
        return new OhlcvBar(
            DefaultSymbol,
            DefaultTimeframe,
            date,
            date,
            data.OpenSpan[index],
            data.HighSpan[index],
            data.LowSpan[index],
            data.CloseSpan[index],
            data.VolumeSpan[index],
            isFinal: true);
    }

}
