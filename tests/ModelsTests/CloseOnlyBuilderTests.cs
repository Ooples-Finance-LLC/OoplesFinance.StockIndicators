using OoplesFinance.StockIndicators.Builder;
using OoplesFinance.StockIndicators.Core;
using OoplesFinance.StockIndicators.Indicators;

namespace OoplesFinance.StockIndicators.Tests.Unit.ModelsTests;

public sealed class CloseOnlyBuilderTests
{
    [Fact]
    public async Task TypedSmaAvoidsLegacyColumnAllocationAndKeepsIndependentRuns()
    {
        var bars = Enumerable.Range(0, 10000).Select(i => new Bar(default, i, i, i, i, 0)).ToArray();
        var sma = new Sma(14);
        var builder = new StockIndicatorBuilder().ConfigureSource(Bars.From(bars)).ConfigureIndicators(sma);
        using (await builder.BuildAsync()) { }
        var before = GC.GetAllocatedBytesForCurrentThread();
        using var first = await builder.BuildAsync();
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.True(allocated < 850000, $"Allocated {allocated:N0} bytes");
        var saved = first[sma].ToArray();
        bars[^1] = new Bar(default, 0, 0, 0, 0, 0);
        using var second = await builder.BuildAsync();
        Assert.NotEqual(saved[^1], second[sma][^1]);
        Assert.Equal(saved, first[sma].ToArray());
    }
}
