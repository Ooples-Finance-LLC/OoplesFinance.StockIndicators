using OoplesFinance.StockIndicators.Builder;
using OoplesFinance.StockIndicators.Indicators;
using OoplesFinance.StockIndicators.Validation;

namespace OoplesFinance.StockIndicators.Tests.Unit.ModelsTests;

public sealed class SharedGeneratedBreadthMidpointTests
{
    public static IEnumerable<object[]> NumericalCases => IndicatorValidationDiscovery.Discover([typeof(IIndicator).Assembly])
        .Where(c => c.IndicatorType == typeof(McClellanBreadthProxy) || c.IndicatorType == typeof(MidpointOscillator)).Select(c => new object[] { c });
    [Theory, MemberData(nameof(NumericalCases))]
    public Task IndependentNumericalContracts(IndicatorValidationCase testCase) =>
        new OoplesFinance.StockIndicators.Tests.Unit.ValidationTests.OrdinalFamilyNumericalTests().PublicConfigurationsPassEveryNumericalClass(testCase);
    private static IIndicator Create(int kind, int length) => kind == 0 ? new McClellanBreadthProxy(length) : new MidpointOscillator(length);
    public static IEnumerable<object[]> Cases => from kind in new[] { 0, 1 } from length in new[] { int.MinValue, 1, 2, 3, 14, 65, int.MaxValue } select new object[] { kind, length == int.MaxValue ? 1024 : length };

    [Theory, MemberData(nameof(Cases))]
    public async Task AliasPeriodsRetainAllOutputBits(int kind, int length)
    {
        var root = Create(kind, length); Assert.True(ValuesBarExecution.SupportsOwned([root]));
        foreach (var prices in new double[][] { [], [1], [-0d, 0, double.Epsilon, -double.Epsilon],
            [-double.MaxValue, double.MaxValue, 0, 2, -3, 7, 2, 0, -1],
            [1, Math.BitIncrement(1), Math.BitDecrement(1), 0, -1, 2, 3, -2, 0],
            Enumerable.Repeat(0d, 31).Concat(Enumerable.Repeat(1d, 31)).ToArray(),
            Enumerable.Range(0, 65).Select(i => Math.Sin(i * .7)).ToArray() })
            await Compare([root], ToBars(prices));
    }

    [Theory] [InlineData(0)] [InlineData(1)]
    public async Task CustomAverageKeepsFallback(int kind)
    { IIndicator root = kind == 0 ? new McClellanBreadthProxy(14, maType: new Sma(2)) : new MidpointOscillator(3, new Sma(2)); Assert.False(ValuesBarExecution.SupportsOwned([root])); await Compare([root], ToBars([1, 3, -2, 4, 0, 2, -1])); }
    [Fact]
    public async Task BreadthProxyLeavesTheFirstBarUncountedAndKeeps19BarCounts()
    {
        // The first bar has no earlier close, so it is neither an advance nor a decline; every later bar of a
        // rising series is an advance, and the fast window holds the last 19 of them.
        var root = new McClellanBreadthProxy(); var bars = ToBars(Enumerable.Range(1, 42).Select(i => (double)i).ToArray()); await Compare([root], bars);
        using var run = await new StockIndicatorBuilder().ConfigureSource(Bars.From(bars)).ConfigureIndicators(root).BuildAsync();
        Bits(Enumerable.Range(0, 42).Select(i => (double)Math.Min(i, 19)).ToArray(), run[root.AdvSum].ToArray());
        // Nothing ever falls, so no bar is a decline.
        Bits(new double[bars.Length], run[root.DecSum].ToArray());

        // The net ratio is 0 at bar 0 (no advance or decline) and +1000 from bar 1. Each average is the mean of
        // what it has seen until it holds its length, then the exponential recurrence (2 x + (n - 1) prev) / (n + 1),
        // each step correctly rounded; Mo is the 19 less the 39, Signal its 9, Histogram their difference.
        // Both means are 1000 i / (i + 1) until bar 19, so Mo is exactly 0 there; after it the 19 turns
        // exponential and pulls towards 1000 faster than the 39's mean, so Mo is positive and decays.
        static double[] Ema(double[] values, int n)
        {
            var result = new double[values.Length];
            var sum = new ReferenceFraction(0);
            for (var i = 0; i < values.Length; i++)
            {
                if (i < n) { sum += ReferenceFraction.FromDouble(values[i]); result[i] = (sum / new ReferenceFraction(i + 1)).ToDouble(); continue; }
                var previous = result[i - 1];
                result[i] = values[i] == previous ? previous
                    : ((new ReferenceFraction(2) * ReferenceFraction.FromDouble(values[i]) + new ReferenceFraction(n - 1) * ReferenceFraction.FromDouble(previous))
                        / new ReferenceFraction(n + 1)).ToDouble();
            }

            return result;
        }

        var net = Enumerable.Range(0, bars.Length).Select(i => i == 0 ? 0d : 1000d).ToArray();
        var fast = Ema(net, 19); var slow = Ema(net, 39);
        var mo = fast.Select((v, i) => v - slow[i]).ToArray();
        var signal = Ema(mo, 9);
        Bits(mo, run[root.Mo].ToArray());
        Bits(signal, run[root.Signal].ToArray());
        Bits(mo.Select((v, i) => v - signal[i]).ToArray(), run[root.Histogram].ToArray());
        Assert.All(mo.Take(19), v => Assert.Equal(0, v));
        Assert.True(mo[19] > 0);
    }
    [Fact]
    public async Task ObsoleteBreadthLengthKeepsEveryOutputUnchanged()
    {
        // The length had no effect and left the constructor; the hidden legacy one must still forward to the same oscillator.
        var legacy = typeof(McClellanOscillator).GetConstructor(new[] { typeof(int) }) ?? throw new InvalidOperationException("The legacy McClellanOscillator(int) constructor is gone.");
        var roots = new[] { (IIndicator)new McClellanOscillator().Of(new Sma(1)) }.Concat(new[] { int.MinValue, 1, 7, int.MaxValue }.Select(p => (IIndicator)((McClellanOscillator)legacy.Invoke(new object[] { p })).Of(new Sma(1)))).ToArray(); var bars = ToBars(Enumerable.Range(0, 65).Select(i => Math.Sin(i * .7)).ToArray()); await Compare(roots, bars);
        using var run = await new StockIndicatorBuilder().ConfigureSource(Bars.From(bars)).ConfigureIndicators(roots).BuildAsync(); foreach (var root in roots) for (var i = 0; i < root.Outputs.Count; i++) Bits(run[roots[0].Outputs[i]].ToArray(), run[root.Outputs[i]].ToArray());
    }
    [Fact]
    public async Task MidpointKeepsOriginalRangeAndSignalStartup()
    {
        var root = new MidpointOscillator(1); Bar[] bars = [new(default, 0, 2, 0, 0, 1), new(default, 1, 2, 0, 1, 1), new(default, 2, 2, 0, 2, 1)]; await Compare([root], bars);
        using var run = await new StockIndicatorBuilder().ConfigureSource(Bars.From(bars)).ConfigureIndicators(root).BuildAsync(); Bits([-100, 0, 100], run[root.Value].ToArray()); Bits([-100, -50, 0], run[root.Signal].ToArray());
    }
    [Theory] [InlineData(0)] [InlineData(1)] [InlineData(2)] [InlineData(7)]
    public async Task MaximumMidpointPeriodNeedsOnlyRunCountStorage(int count)
    {
        var root = new MidpointOscillator(int.MaxValue); var bars = Enumerable.Range(0, count).Select(i => new Bar(default, 1, 2 * (count - i), 0, 1, 1)).ToArray(); Assert.True(ValuesBarExecution.SupportsOwned([root]));
        using var run = await new StockIndicatorBuilder().ConfigureSource(Bars.From(bars)).ConfigureIndicators(root).BuildAsync(); Assert.False(((IndicatorRun)run).HasLegacyRuntime); foreach (var output in root.Outputs) Bits(Enumerable.Repeat(count == 0 ? 0 : (200d - 200d * count) / (2 * count), count).ToArray(), run[output].ToArray());
    }
    [Fact]
    public void OutputOrderAndPrimaryRemainStable()
    {
        var breadth = new McClellanBreadthProxy(); Assert.Equal(new[] { breadth.AdvSum, breadth.DecSum, breadth.Mo, breadth.Signal, breadth.Histogram }, breadth.Outputs); Assert.Same(breadth.AdvSum, breadth.PrimaryOutput);
        var oscillator = new McClellanOscillator(); Assert.Equal(new[] { oscillator.Value, oscillator.Signal, oscillator.Histogram }, oscillator.Outputs); Assert.Same(oscillator.Value, oscillator.PrimaryOutput);
        var midpoint = new MidpointOscillator(); Assert.Equal(new[] { midpoint.Value, midpoint.Signal }, midpoint.Outputs); Assert.Same(midpoint.Value, midpoint.PrimaryOutput);
    }
    [Theory] [InlineData(0)] [InlineData(1)]
    public async Task RollingExpiryKeepsLongHistory(int kind)
    { await Compare([Create(kind, 11)], ToBars(Enumerable.Range(0, 257).Select(i => 2 + Math.Sin(i * .7)).ToArray())); }
    [Theory] [InlineData(0)] [InlineData(1)]
    public async Task SourcesRepeatedRootsErrorsAndCancellationKeepContracts(int kind)
    {
        var bars = ToBars([1, 3, -2, 4, 0, 2, 5, -1, 7, 2, 3, -1, 0]);
        var selected = Create(kind, 3) switch { IndicatorBase scalar => (IIndicator)scalar.Of(new Sma(2)), MultiOutputIndicatorBase multi => multi.Of(new Sma(2)), _ => throw new InvalidOperationException() }; Assert.False(ValuesBarExecution.SupportsOwned([selected])); await Compare([selected], bars);
        var repeated = Create(kind, 3); IIndicator[] roots = [repeated, new EhlersAdaptiveRelativeStrengthIndexV1(), repeated];
        await Compare(roots, bars); bars[^1] = new(default, 1, 2, 0, 1, double.NaN); await Compare(roots, bars);
        var builder = new StockIndicatorBuilder().ConfigureSource(Bars.From(bars)).ConfigureIndicators(roots);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => builder.BuildAsync(new CancellationToken(true))); Assert.Null(builder.LastExecution);
    }
    [Theory] [InlineData(0)] [InlineData(1)]
    public void BothKernelsReplayAfterReset(int kind)
    {
        var bars = ToBars(Enumerable.Range(0, 65).Select(i => Math.Sin(i * .7)).ToArray());
        var type = typeof(ValuesBarExecution).GetNestedType(kind == 0 ? "GeneratedMcClellanState" : "GeneratedMidpointOscillatorState", System.Reflection.BindingFlags.NonPublic)!;
        var state = Activator.CreateInstance(type, System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic, null, kind == 0 ? new object[] { 19, 39, 9, 1000d } : new object[] { 3, bars.Length }, null)!;
        double[] Run() { var values = new List<double>(); foreach (var bar in bars) { if (state is IIndicatorState scalar) values.Add(scalar.Update(in bar)); else { var output = new double[kind == 0 ? 5 : 2]; ((IMultiOutputState)state).Update(in bar, output); values.AddRange(output); } } return values.ToArray(); }
        try { var expected = Run(); if (state is IIndicatorState scalar) scalar.Reset(); else ((IMultiOutputState)state).Reset(); Bits(expected, Run()); } finally { ((IDisposable)state).Dispose(); }
    }
    private static Bar[] ToBars(double[] prices) => prices.Select((v, i) => new Bar(default,
        i % 5 == 0 ? 0 : v / 4, Math.Abs(v), i % 7 == 0 ? 0 : Math.Abs(v) / 2, v, 1)).ToArray();

    private static async Task Compare(IIndicator[] roots, Bar[] bars)
    {
        foreach (var history in Enum.GetValues<IndicatorHistoryMode>())
        {
            StockIndicatorBuilder Builder() => new StockIndicatorBuilder().ConfigureSource(Bars.From(bars)).ConfigureIndicators(roots).ConfigureHistory(history);
            IIndicatorRun? expected = null;
            try
            {
                var expectedError = await Record.ExceptionAsync(async () => expected = await Builder().ConfigureBehavior(_ => { }).BuildAsync());
                var builder = Builder();
                for (var repeat = 0; repeat < 2; repeat++)
                {
                    IIndicatorRun? actual = null;
                    try
                    {
                        var actualError = await Record.ExceptionAsync(async () => actual = await builder.BuildAsync());
                        Assert.Equal(expectedError?.GetType(), actualError?.GetType());
                        Assert.Equal(expectedError?.Message, actualError?.Message);
                        if (expectedError is not null) { Assert.Null(builder.LastExecution); continue; }
                        Assert.NotNull(expected); Assert.NotNull(actual);
                        if (history == IndicatorHistoryMode.Full && ValuesBarExecution.SupportsOwned(roots))
                            Assert.False(((IndicatorRun)actual).HasLegacyRuntime);
                        foreach (var root in roots) foreach (var output in root.Outputs)
                            Bits(expected[output].ToArray(), actual[output].ToArray());
                        if (bars.Length > 0) { Assert.Equal(expected.Latest.Bar, actual.Latest.Bar); Assert.Equal(expected.Latest.IsWarmedUp, actual.Latest.IsWarmedUp); }
                        actual.Dispose();
                        foreach (var root in roots) foreach (var output in root.Outputs)
                            Bits(expected[output].ToArray(), actual[output].ToArray());
                    }
                    finally { actual?.Dispose(); }
                }
            }
            finally { expected?.Dispose(); }
        }
    }

    private static void Bits(double[] expected, double[] actual) =>
        Assert.Equal(expected.Select(BitConverter.DoubleToInt64Bits), actual.Select(BitConverter.DoubleToInt64Bits));
}
