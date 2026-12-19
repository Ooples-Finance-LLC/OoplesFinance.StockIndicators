namespace OoplesFinance.StockIndicators.Helpers;

internal sealed class PriceRsiWindow : IDisposable
{
    private readonly StrengthAverage _gains, _losses;
    private readonly bool _preserveFlat, _wilder;
    private double _previous, _line;
    private bool _hasPrevious;
    internal PriceRsiWindow(MovingAvgType kind, int length, int capacityHint = int.MaxValue)
    {
        // Wilder's RSI averages the first length changes - which take length + 1 closes - and smooths from that
        // mean. The first close has no change, so it does not enter his averages as a zero one.
        _wilder = kind == MovingAvgType.WildersSmoothingMethod;
        _gains = new(kind, length, capacityHint, wilderMeanSeed: true); _losses = new(kind, length, capacityHint, wilderMeanSeed: true);
        _preserveFlat = length > 1 && kind is MovingAvgType.ExponentialMovingAverage or MovingAvgType.WildersSmoothingMethod;
    }
    internal double Next(double price, bool final)
    {
        var change = _hasPrevious ? GainLossShare.Change(price, _previous) : default;
        var counted = _hasPrevious || !_wilder;
        var gain = counted ? _gains.Next(change.Mantissa > 0 ? change : default, final) : default;
        var loss = counted ? _losses.Next(change.Mantissa < 0 ? change.Absolute : default, final) : default;
        var numerator = new ExactMeanAccumulator(); gain.AddTo(ref numerator, 100);
        var total = new ExactMeanAccumulator(); gain.AddTo(ref total); loss.AddTo(ref total);
#pragma warning disable S1244 // The flat-price carry rule applies only to exactly unchanged prices.
        var value = _preserveFlat && _hasPrevious && price == _previous ? _line : GainLossShare.Of(numerator, total, 100);
#pragma warning restore S1244
        if (final) { _previous = price; _line = value; _hasPrevious = true; }
        return value;
    }
    internal void Reset() { _gains.Reset(); _losses.Reset(); _previous = _line = 0; _hasPrevious = false; }
    public void Dispose() { _gains.Dispose(); _losses.Dispose(); }
}
