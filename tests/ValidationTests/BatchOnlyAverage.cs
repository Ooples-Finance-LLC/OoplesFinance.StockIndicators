using OoplesFinance.StockIndicators.Streaming;

namespace OoplesFinance.StockIndicators.Tests.Unit.ValidationTests;

/// <summary>
/// The average the batch-fallback tests select. A window that skipped its fallback would try to stream this kind and
/// throw, so it must be one with no streaming form; Hull's stopped being that when several averages could stream.
/// </summary>
public sealed class BatchOnlyAverage
{
    internal const MovingAvgType Kind = MovingAvgType.LeoMovingAverage;

    [Fact]
    public void TheFallbackAverageHasNoStreamingForm()
        => Assert.Throws<NotSupportedException>(() => MovingAverageSmootherFactory.Create(Kind, 3));
}
