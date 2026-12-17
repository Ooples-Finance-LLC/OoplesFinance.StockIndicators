using OoplesFinance.StockIndicators.Builder;
using OoplesFinance.StockIndicators.Builder.Compute;
using OoplesFinance.StockIndicators.Builder.Specs;
using OoplesFinance.StockIndicators.Enums;
using OoplesFinance.StockIndicators.Indicators;
using OoplesFinance.StockIndicators.Models;

namespace OoplesFinance.StockIndicators.Tests.Unit.ModelsTests;

/// <summary>
/// Checks that an option found to have no effect still has none where it can still be given: through the removed
/// constructor an old binary calls, and through the options type a spec is built from.
/// </summary>
internal static class InertOptionCheck
{
    /// <summary>
    /// Builds <typeparamref name="T"/> through its removed signature with each argument list, and requires every
    /// output to keep the bits of <paramref name="current"/>.
    /// </summary>
    public static async Task RemovedSignatureMatchesCurrent<T>(T current, Type[] signature,
        IEnumerable<object?[]> arguments, Bar[] bars) where T : IIndicator
    {
        var constructor = typeof(T).GetConstructor(signature)
            ?? throw new InvalidOperationException(typeof(T).Name + " no longer has the removed signature");
        var legacy = arguments.Select(a => (IIndicator)constructor.Invoke(a)).ToArray();
        Assert.NotEmpty(legacy);
        using var run = await new StockIndicatorBuilder().ConfigureSource(Bars.From(bars))
            .ConfigureIndicators(new IIndicator[] { current }.Concat(legacy).ToArray()).BuildAsync();
        foreach (var indicator in legacy)
        {
            for (var i = 0; i < current.Outputs.Count; i++)
            {
                Assert.Equal(Bits(run[current.Outputs[i]].ToArray()), Bits(run[indicator.Outputs[i]].ToArray()));
            }
        }
    }

    /// <summary>
    /// Runs each options value through both the fast path and the stateful route, and requires every one to keep
    /// the bits of the first. The options differ only in the option that has no effect.
    /// </summary>
    public static void OptionsAgree(IndicatorName name, IReadOnlyList<IIndicatorSpecOptions> options, Bar[] bars)
    {
        Assert.True(options.Count > 1);
        var data = new StockData(bars.Select(b => b.Open), bars.Select(b => b.High), bars.Select(b => b.Low),
            bars.Select(b => b.Close), bars.Select(b => b.Volume), bars.Select(b => b.Time));
        long[]? expectedState = null;
        long[]? expectedFast = null;
        foreach (var option in options)
        {
            var spec = IndicatorSpecs.Create(name, option);
            var state = StatefulIndicatorFactory.Create(spec);
            long[] viaState;
            using (state as IDisposable)
            {
                viaState = Bits(BatchCompute.ComputeAll(data, state, spec.OutputKey));
            }

            using var context = new ComputeContext();
            var buffer = IndicatorCompute.TryComputeFast(data, spec, context);
            long[]? viaFast = null;
            if (buffer is not null)
            {
                using (buffer.Value)
                {
                    viaFast = Bits(buffer.Value.Span.ToArray());
                }
            }

            expectedState ??= viaState;
            expectedFast ??= viaFast;
            Assert.Equal(expectedState, viaState);
            Assert.Equal(expectedFast, viaFast);
        }
    }

    private static long[] Bits(double[] values) => values.Select(BitConverter.DoubleToInt64Bits).ToArray();
}
