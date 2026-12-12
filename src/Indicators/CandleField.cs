using OoplesFinance.StockIndicators.Validation;

namespace OoplesFinance.StockIndicators.Indicators;

/// <summary>One untransformed price field of each candle, as a series.</summary>
/// <remarks>
/// <para>
/// The way to hand a raw field to an indicator that reads other series:
/// <c>new Correlation(20).Of(new CandleField(CandlePriceField.Close), new CandleField(CandlePriceField.Open))</c>.
/// It copies the field without arithmetic, keeps no history and is defined from the first bar.
/// </para>
/// </remarks>
public sealed class CandleField : IndicatorBase, IIndicatorValidationContract
{
    /// <summary>Creates the series of <paramref name="field"/>.</summary>
    /// <exception cref="ArgumentOutOfRangeException">Thrown when the field is not a defined member.</exception>
    public CandleField(CandlePriceField field = CandlePriceField.Close)
    {
        if (!Enum.IsDefined(typeof(CandlePriceField), field))
            throw new ArgumentOutOfRangeException(nameof(field), "Choose a defined candle price field.");
        Field = field;
    }

    /// <summary>The field this series copies.</summary>
    public CandlePriceField Field { get; }

    /// <inheritdoc/>
    protected internal override object? CreateState() => new State(Field);

    /// <inheritdoc/>
    public IEnumerable<IndicatorValidationRule> ValidationRules =>
        new[]
        {
            IndicatorValidationRule.Reference(0, bars => bars.Select(bar => Field switch
            {
                CandlePriceField.Open => bar.Open,
                CandlePriceField.High => bar.High,
                CandlePriceField.Low => bar.Low,
                _ => bar.Close,
            }).ToArray(), IndicatorErrorBudget.Exact),
        };

    private sealed class State(CandlePriceField field) : IIndicatorState
    {
        public void Reset() { }

        public double Update(in Bar bar) => field switch
        {
            CandlePriceField.Open => bar.Open,
            CandlePriceField.High => bar.High,
            CandlePriceField.Low => bar.Low,
            _ => bar.Close,
        };
    }
}
