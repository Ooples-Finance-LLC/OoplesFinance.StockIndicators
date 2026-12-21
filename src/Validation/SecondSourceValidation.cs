using OoplesFinance.StockIndicators.Builder;
using OoplesFinance.StockIndicators.Indicators;
using OoplesFinance.StockIndicators.Streaming;

namespace OoplesFinance.StockIndicators.Validation;

/// <summary>
/// The second source the shared validation pairs with a <see cref="SecondSourceIndicatorBase"/>, and the
/// independent references it checks one against.
/// </summary>
/// <remarks>
/// <para>
/// A second-source indicator cannot run on one series, so the validation registers a second source under the
/// name its cases give and runs the indicator end to end through the builder: the pairing, the state and the
/// published series are all checked, not only the state.
/// </para>
/// <para>
/// The second series is derived bar by bar from the fixture: the same timestamps, so every bar pairs under the
/// strict alignment, and every price scaled by a positive factor that cycles with the bar's index. Each bar
/// depends only on the fixture bar at the same index, so a prefix of a fixture gets a prefix of its second
/// series. The factors lie in [13/16, 1]: no price can overflow, the sign of every price is kept, and even the
/// smallest positive subnormal stays positive, so a bar inside a positive-close domain stays inside it. The ratio
/// of the two series varies from bar to bar, so relative indicators see real, nonzero spreads.
/// </para>
/// </remarks>
internal static class SecondSourceValidation
{
    /// <summary>The name the discovered cases register their second source under.</summary>
    internal const string SourceName = "VALIDATION_BENCHMARK";

    private static readonly SeriesKey PrimaryKey = new("VALIDATION_PRIMARY", BarTimeframe.Days(1));
    private static readonly SeriesKey SecondKey = new(SourceName, BarTimeframe.Days(1));

    /// <summary>The second series paired with <paramref name="bars"/>.</summary>
    /// <summary>
    /// Registers the validation second series under every second-source name the graphs reach, through components
    /// and sources at any depth, so a paired indicator nested under another (Sma(2).Of(new Rsmk("bench"))) runs too.
    /// </summary>
    internal static StockIndicatorBuilder AddSecondSources(this StockIndicatorBuilder builder, IEnumerable<IIndicator> roots, IReadOnlyList<Bar> bars)
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var visited = new HashSet<IIndicator>(IndicatorIdentity.Comparer);
        var pending = new Stack<IIndicator>(roots);
        while (pending.Count > 0)
        {
            var indicator = pending.Pop();
            if (!visited.Add(indicator)) continue;
            if (indicator is SecondSourceIndicatorBase paired && names.Add(paired.SecondSource))
                builder.AddDataSource(paired.SecondSource, Bars.From(SecondSeries(bars)));
            foreach (var component in indicator.Components) pending.Push(component);
            if (indicator.Source is { } source) pending.Push(source);
        }
        return builder;
    }

    internal static Bar[] SecondSeries(IReadOnlyList<Bar> bars)
    {
        if (bars is null) throw new ArgumentNullException(nameof(bars));
        var result = new Bar[bars.Count];
        for (var i = 0; i < result.Length; i++)
        {
            var bar = bars[i];
            var factor = 1 - ((i % 4) / 16d);
            result[i] = new Bar(bar.Time, bar.Open * factor, bar.High * factor, bar.Low * factor, bar.Close * factor,
                bar.Volume);
        }

        return result;
    }

    /// <summary>The input domain of the indicator's own bars, as its state declares it.</summary>
    internal static IndicatorInputDomain PrimaryDomain(SecondSourceIndicatorBase indicator)
    {
        var state = indicator.CreateValidationState(PrimaryKey, SecondKey);
        try
        {
            return state is IMultiSeriesInputDomainContract domains ? domains.PrimaryInputDomain : IndicatorInputDomain.Finite;
        }
        finally
        {
            (state as IDisposable)?.Dispose();
        }
    }

    /// <summary>
    /// One independent reference per output: the multi-series formula over the fixture and its second series.
    /// </summary>
    internal static IEnumerable<IndicatorValidationRule> References(SecondSourceIndicatorBase indicator)
    {
        var state = indicator.CreateValidationState(PrimaryKey, SecondKey);
        IndicatorName name;
        try
        {
            name = state.Name;
        }
        finally
        {
            (state as IDisposable)?.Dispose();
        }

        var formula = BuiltInFormulaReferences.MultiSeriesFormula(name, indicator.FormulaParameters);
        if (formula is null) yield break;

        var cache = new System.Runtime.CompilerServices.ConditionalWeakTable<IReadOnlyList<Bar>,
            IReadOnlyDictionary<string, IReadOnlyList<double>>>();
        var keys = indicator.ValidationOutputKeys;
        for (var slot = 0; slot < keys.Count; slot++)
        {
            var key = keys[slot];
            // Differences of returns can exceed binary64 on extreme prices; the run must then reject that bar.
            yield return IndicatorValidationRule.ReferenceWithOverflowRejection(slot,
                bars => cache.GetValue(bars, b => formula(b, SecondSeries(b)))[key], new IndicatorErrorBudget(1e-9, 1e-9));
        }
    }
}
