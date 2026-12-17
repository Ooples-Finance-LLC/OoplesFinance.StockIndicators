using OoplesFinance.StockIndicators.Builder;
using OoplesFinance.StockIndicators.Indicators;
using OoplesFinance.StockIndicators.Validation;

namespace OoplesFinance.StockIndicators.Tests.Unit.ValidationTests;

/// <summary>
/// An independent reference has to compute the indicator as configured. These references carried their own default
/// alpha, gamma, fast and slow lengths or RMS window, so a customised indicator failed validation against the default
/// formula - double smoothing at alpha 1 and gamma 0 expected 0.5 where the indicator rightly returned 50.
/// </summary>
public sealed class CustomisedReferenceTests
{
    private static Bar[] Bars()
    {
        var random = AiDotNet.Tensors.Helpers.RandomHelper.CreateSeededRandom(312);
        var close = 50d;
        return Enumerable.Range(0, 80).Select(i =>
        {
            var open = close;
            close = Math.Round(close + ((random.NextDouble() - .5) * 3), 2);
            return new Bar(new DateTime(2024, 1, 1).AddDays(i), open, Math.Max(open, close) + .5, Math.Min(open, close) - .5, close, 1000);
        }).ToArray();
    }

    public static TheoryData<string> Cases() => new()
    {
        "double smoothing alpha 1 gamma 0",
        "double smoothing alpha .2 gamma .5",
        "leading .6 .2",
        "laguerre gamma .3",
        "ama fast 3 slow 30",
        "deviation super smoother rms 20",
    };

    private static IIndicator Create(string name) => name switch
    {
        "double smoothing alpha 1 gamma 0" => new DoubleExponentialSmoothing(14, alpha: 1, gamma: 0),
        "double smoothing alpha .2 gamma .5" => new DoubleExponentialSmoothing(14, alpha: .2, gamma: .5),
        "leading .6 .2" => new EhlersLeadingIndicator(14, alpha1: .6, alpha2: .2),
        "laguerre gamma .3" => new EhlersLaguerreRsi(14, gamma: .3),
        "ama fast 3 slow 30" => new Ama(10, fastLength: 3, slowLength: 30),
        "deviation super smoother rms 20" => new EhlersDeviationScaledSuperSmoother(12, 2, new Ema(), length2: 20),
        _ => throw new ArgumentOutOfRangeException(nameof(name)),
    };

    [Theory]
    [MemberData(nameof(Cases))]
    public async Task TheReferenceComputesTheConfiguredIndicator(string name)
    {
        var bars = Bars();
        var indicator = Create(name);
        using var run = await new StockIndicatorBuilder().ConfigureSource(OoplesFinance.StockIndicators.Indicators.Bars.From(bars))
            .ConfigureIndicators(indicator).BuildAsync();

        var outputs = new IReadOnlyList<double>[] { run[indicator].ToArray() };
        var rules = BuiltInFormulaReferences.For(indicator).Where(rule => rule.ReferenceOutputSlot == 0).ToArray();
        Assert.NotEmpty(rules);
        foreach (var rule in rules)
            rule.Check(new IndicatorValidationContext(name, bars, outputs, 0));
    }
}
