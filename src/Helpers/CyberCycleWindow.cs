namespace OoplesFinance.StockIndicators.Helpers;
/// <summary>
/// Ehlers' Cyber Cycle (Cybernetic Analysis for Stocks and Futures, 2004, Fig. 4.2), one bar at a time.
/// </summary>
/// <remarks>
/// Ehlers seeds the filter with <c>If CurrentBar &lt; 7 Then Cycle = (Price - 2*Price[1] + Price[2]) / 4</c>.
/// TradeStation numbers CurrentBar from 1 at the first bar after MaxBarsBack (TradeStation EasyLanguage
/// reference, CurrentBar: "if your MaxBarsBack is set to 10, the 11th bar is CurrentBar number 1"), and this code
/// reads Price[3], so it never runs on the first three data bars and its seed covers data bars MaxBarsBack to
/// MaxBarsBack + 5. A port that starts at bar 0 over zero history has no MaxBarsBack, so no reading of the source
/// gives a unique index. The library uses i &lt; 7 (0-based) for this and for every other Ehlers
/// <c>CurrentBar &lt; 7</c> seed: Cyber Sine, Adaptive Cyber Cycle, Instantaneous Trend, Simple Cycle, Spectrum, the
/// Ehlers high-pass state and their references. The choice only shifts a startup transient that the filter decays.
/// </remarks>
internal sealed class CyberCycleWindow
{
    private readonly RocBankValue _lead, _retention, _square; private int _startup;
    private RocBankValue _price1, _price2, _price3, _smooth1, _smooth2, _cycle1, _cycle2;
    internal CyberCycleWindow(double alpha)
    {
        if (double.IsNaN(alpha) || double.IsInfinity(alpha)) throw new ArgumentOutOfRangeException(nameof(alpha));
        var lead = 1 - .5 * alpha; var retention = 1 - alpha; _lead = new RocBankValue(lead).Multiply(lead); _retention = new RocBankValue(retention).Multiply(2); _square = new RocBankValue(retention).Multiply(retention);
    }
    private static RocBankValue Add(RocBankValue a, RocBankValue b, int sign = 1)
    { var sum = new ExactMeanAccumulator(); a.AddTo(ref sum); b.AddTo(ref sum, sign); return RocBankValue.Round(sum); }
    private static RocBankValue Product(RocBankValue a, RocBankValue b)
    { var product = new ExactMeanAccumulator(); product.AddProduct(a.Mantissa, b.Mantissa); product.ScaleByPowerOfTwo(a.UpperShift + b.UpperShift); return RocBankValue.Round(product); }
    private static RocBankValue Difference(RocBankValue value, RocBankValue previous1, RocBankValue previous2) => Add(Add(value, previous1.Multiply(2), -1), previous2);
    internal double Next(double price, bool commit) => NextExtended(price, commit).Publish();
    internal RocBankValue NextExtended(double price, bool commit)
    {
        var current = new RocBankValue(price); var total = Add(Add(Add(current, _price1.Multiply(2)), _price2.Multiply(2)), _price3);
        var sum = new ExactMeanAccumulator(); total.AddTo(ref sum); var smooth = RocBankValue.Round(sum, count: 6);
        var cycle = Add(Add(Product(_lead, Difference(smooth, _smooth1, _smooth2)), Product(_retention, _cycle1)), Product(_square, _cycle2), -1);
        if (_startup < 7) cycle = Difference(current, _price1, _price2).Multiply(.25);
        var result = cycle;
        if (commit) { _price3 = _price2; _price2 = _price1; _price1 = current; _smooth2 = _smooth1; _smooth1 = smooth; _cycle2 = _cycle1; _cycle1 = cycle; if (_startup < 7) _startup++; }
        return result;
    }
    internal void Reset() { _price1 = _price2 = _price3 = _smooth1 = _smooth2 = _cycle1 = _cycle2 = default; _startup = 0; }
}
