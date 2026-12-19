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
    /// Builds <typeparamref name="T"/> through the hidden error-obsolete constructor whose parameters take each
    /// argument list, and requires every output to keep the bits of <paramref name="current"/>. Argument lists
    /// of different lengths reach the different removed signatures.
    /// </summary>
    public static async Task LegacyArgumentsMatchCurrent<T>(T current, Bar[] bars, params object?[][] arguments)
        where T : IIndicator
    {
        Assert.NotEmpty(arguments);
        foreach (var group in arguments.GroupBy(a => a.Length))
        {
            var constructor = typeof(T).GetConstructors().Where(c =>
                    c.GetCustomAttributes(typeof(ObsoleteAttribute), false).OfType<ObsoleteAttribute>().Any(o => o.IsError)
                    && c.GetParameters().Length == group.Key
                    && group.All(a => c.GetParameters().Select((p, i) => a[i] is null
                        ? !p.ParameterType.IsValueType || Nullable.GetUnderlyingType(p.ParameterType) is not null
                        : p.ParameterType.IsInstanceOfType(a[i])).All(ok => ok)))
                .ToArray();
            Assert.True(constructor.Length == 1,
                $"{typeof(T).Name} needs exactly one removed signature of {group.Key} parameter(s) for these arguments; found {constructor.Length}");
            await RemovedSignatureMatchesCurrent(current, constructor[0].GetParameters().Select(p => p.ParameterType).ToArray(),
                group, bars);
        }
    }

    /// <summary>
    /// Runs each options value through both the fast path and the stateful route, and requires every one to keep
    /// the bits of the first. The options differ only in the option that has no effect.
    /// </summary>
    public static void OptionsAgree(IndicatorName name, IReadOnlyList<IIndicatorSpecOptions> options, Bar[] bars,
        Action<StockData>? prepare = null, bool stateful = true)
    {
        Assert.True(options.Count > 1);
        var data = new StockData(bars.Select(b => b.Open), bars.Select(b => b.High), bars.Select(b => b.Low),
            bars.Select(b => b.Close), bars.Select(b => b.Volume), bars.Select(b => b.Time));
        prepare?.Invoke(data);
        long[]? expectedState = null;
        long[]? expectedFast = null;
        foreach (var option in options)
        {
            var spec = IndicatorSpecs.Create(name, option);
            long[] viaState = Array.Empty<long>();
            if (stateful)
            {
                var state = StatefulIndicatorFactory.Create(spec);
                using (state as IDisposable)
                {
                    viaState = Bits(BatchCompute.ComputeAll(data, state, spec.OutputKey));
                }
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

            // With no stateful route, the fast path is the only one a spec runs, so it must run.
            Assert.True(stateful || viaFast is not null, name + " has neither a stateful route nor a fast path");
            expectedState ??= viaState;
            expectedFast ??= viaFast;
            Assert.Equal(expectedState, viaState);
            Assert.Equal(expectedFast, viaFast);
        }
    }

    private static long[] Bits(double[] values) => values.Select(BitConverter.DoubleToInt64Bits).ToArray();
}
