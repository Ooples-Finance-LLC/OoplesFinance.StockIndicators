using System.ComponentModel;
using System.Reflection;
using FluentAssertions;
using OoplesFinance.StockIndicators.Builder.Specs;
using OoplesFinance.StockIndicators.Enums;
using OoplesFinance.StockIndicators.Indicators;

namespace OoplesFinance.StockIndicators.Tests.Unit.ModelsTests;

/// <summary>
/// Adding optional parameters to a constructor removes the CLR signature code was compiled against, which then
/// fails with MissingMethodException after an upgrade. Every signature the options types had before is kept,
/// and the generated indicator types keep the matching ones.
/// </summary>
public sealed class CompiledSignatureCompatibilityTests
{
    private static readonly string[] Before =
    {
        "MassIndexSpecOptions(int,int)",
        "MassIndexSpecOptions(int,int,MovingAvgType)",
        "TrueRangeSpecOptions(int)",
        "AmaSpecOptions(int)",
        "JmaSpecOptions(int)",
        "SpecialKSpecOptions(int)",
        "VwapSpecOptions(int)",
        "GatorOscillatorSpecOptions(int)",
        "TypicalPriceSpecOptions(int)",
        "MedianPriceSpecOptions(int)",
        "WeightedCloseSpecOptions(int)",
        "AveragePriceSpecOptions(int)",
        "DerivativeOscillatorSpecOptions(int)",
        "DerivativeOscillatorSpecOptions(int,MovingAvgType)",
        "FractalChaosOscillatorSpecOptions(int)",
        "DynamicMomentumIndexSpecOptions(int)",
        "DynamicMomentumIndexSpecOptions(int,MovingAvgType)",
        "NetVolumeSpecOptions(int)",
        "DoubleSmoothedStochasticSpecOptions(int)",
        "DoubleSmoothedStochasticSpecOptions(int,MovingAvgType)",
        "VpciSpecOptions(int)",
        "TrendDetectionSpecOptions(int)",
        "PivotPointSpecOptions(int)",
        "RangeSpecOptions(int)",
        "DemandIndexSpecOptions(int)",
        "ErgodicCandlestickOscillatorSpecOptions(int)",
        "ErgodicCandlestickOscillatorSpecOptions(int,MovingAvgType)",
        "WilliamsADSpecOptions(int)",
        "CumulativeVolumeIndexSpecOptions(int)",
        "ChandeCompositeMomentumIndexSpecOptions(int,int)",
        "BayesianOscillatorSpecOptions(int)",
        "BayesianOscillatorSpecOptions(int,MovingAvgType)",
        "AnchoredMomentumSpecOptions(int)",
        "AnchoredMomentumSpecOptions(int,MovingAvgType)",
        "AdaptiveStochasticSpecOptions(int,int)",
        "ChandeTrendScoreSpecOptions(int)",
        "AtrTrailingStopsSpecOptions(int,double)",
        "AtrTrailingStopsSpecOptions(int,double,MovingAvgType)",
        "CommoditySelectionIndexSpecOptions(int)",
        "CommoditySelectionIndexSpecOptions(int,MovingAvgType)",
        "AlphaDecreasingEmaSpecOptions(int)",
        "MarketFacilitationIndexSpecOptions(int)",
        "TrendScoreSpecOptions(int)",
        "ChandeMomentumOscillatorAbsoluteAverageSpecOptions(int)",
        "ChandeMomentumOscillatorAverageSpecOptions(int)",
        "DTOscillatorSpecOptions(int)",
        "DTOscillatorSpecOptions(int,MovingAvgType)",
        "DemandOscillatorSpecOptions(int)",
        "DemandOscillatorSpecOptions(int,MovingAvgType)",
        "DoubleSmoothedRelativeStrengthIndexSpecOptions(int)",
        "DMIStochasticSpecOptions(int)",
        "DMIStochasticSpecOptions(int,MovingAvgType)",
        "CCTStochRelativeStrengthIndexSpecOptions(int)",
        "BilateralStochasticOscillatorSpecOptions(int)",
        "BilateralStochasticOscillatorSpecOptions(int,MovingAvgType)",
        "ChandeMomentumOscillatorAverageDisparityIndexSpecOptions(int)",
        "DiNapoliPercentagePriceOscillatorSpecOptions(int)",
        "ErgodicPercentagePriceOscillatorSpecOptions(int)",
        "ErgodicPercentagePriceOscillatorSpecOptions(int,MovingAvgType)",
        "FastSlowRsiOscillatorSpecOptions(int)",
        "FastSlowStochasticOscillatorSpecOptions(int)",
        "MobilityOscillatorSpecOptions(int)",
        "MobilityOscillatorSpecOptions(int,MovingAvgType)",
        "PriceVolumeOscillatorSpecOptions(int)",
        "KasePeakOscillatorV2SpecOptions(int)",
        "KasePeakOscillatorV2SpecOptions(int,MovingAvgType)",
        "SupportAndResistanceOscillatorSpecOptions(int)",
        "OscOscillatorSpecOptions(int)",
        "OscOscillatorSpecOptions(int,MovingAvgType)",
        "StochasticMacdOscillatorSpecOptions(int)",
        "McClellanOscillatorSpecOptions(int)",
        "McClellanOscillatorSpecOptions(int,MovingAvgType)",
        "DecisionPointPriceMomentumOscillatorSpecOptions(int)",
        "Spencer15PointMovingAverageSpecOptions(int)",
        "Spencer21PointMovingAverageSpecOptions(int)",
        "EhlersDeviationScaledMovingAverageSpecOptions(int)",
        "HoltExponentialMovingAverageSpecOptions(int)",
        "IchimokuChikouSpanSpecOptions(int)",
        "EhlersLaguerreRsiSpecOptions(int)",
        "EhlersStochasticSpecOptions(int)",
        "EhlersStochasticSpecOptions(int,MovingAvgType)",
        "EhlersLeadingIndicatorSpecOptions(int)",
        "EhlersFirFilterSpecOptions(int)",
        "DoubleExponentialSmoothingSpecOptions(int)",
        "BelkhayateTimingSpecOptions(int)",
        "MoveTrackerSpecOptions(int)",
        "FullTypicalPriceSpecOptions(int)",
        "KurtosisIndicatorSpecOptions(int)",
        "BollingerBandsWidthSpecOptions(int)",
        "RahulMohindarOscillatorSpecOptions(int)",
        "EhlersFiniteImpulseResponseFilterSpecOptions(int)",
        "EhlersModifiedOptimumEllipticFilterSpecOptions(int)",
        "EhlersOptimumEllipticFilterSpecOptions(int)",
        "EhlersVariableIndexDynamicAverageSpecOptions(int)",
        "EhlersVariableIndexDynamicAverageSpecOptions(int,MovingAvgType)",
        "FollowingAdaptiveMovingAverageSpecOptions(int)",
        "InverseFisherTransformCoreSpecOptions(int)",
        "SettingLessTrendStepFilteringSpecOptions(int)",
        "EhlersDeviationScaledSuperSmootherSpecOptions(int,int)",
        "EhlersDeviationScaledSuperSmootherSpecOptions(int,int,MovingAvgType)",
        "TurboTriggerSpecOptions(int,double)",
        "TurboTriggerSpecOptions(int,double,MovingAvgType)",
        "TurboScalerSpecOptions(int,double)",
        "TurboScalerSpecOptions(int,double,MovingAvgType)",
        "AverageTrueRangeTrailingStopsSpecOptions(int,double)",
        "AverageTrueRangeTrailingStopsSpecOptions(int,double,MovingAvgType)",
        "ElderSafeZoneStopsSpecOptions(int,double)",
        "ElderSafeZoneStopsSpecOptions(int,double,MovingAvgType)",
        "ModifiedGannHiloActivatorSpecOptions(int,int)",
        "ModifiedGannHiloActivatorSpecOptions(int,int,MovingAvgType)",
        "NarrowSidewaysChannelSpecOptions(int,double)",
        "NarrowSidewaysChannelSpecOptions(int,double,MovingAvgType)",
    };

    private static readonly Assembly Library = typeof(IndicatorBase).Assembly;

    private static Type Parse(string name) => name switch
    {
        "int" => typeof(int),
        "double" => typeof(double),
        "MovingAvgType" => typeof(MovingAvgType),
        _ => throw new ArgumentOutOfRangeException(nameof(name), name, "Add the type to the parser."),
    };

    [Fact]
    public void EveryOptionsSignatureCompiledAgainstStillExists()
    {
        var missing = new List<string>();
        foreach (var signature in Before)
        {
            var open = signature.IndexOf('(');
            var type = Library.GetTypes().Single(t => t.Name == signature.Substring(0, open));
            var inner = signature.Substring(open + 1, signature.Length - open - 2);
            var parameters = inner.Length == 0 ? Type.EmptyTypes : inner.Split(',').Select(Parse).ToArray();
            if (type.GetConstructor(parameters) is null) missing.Add(signature);
        }

        missing.Should().BeEmpty();
    }

    [Fact]
    public void EachKeptOptionsSignatureHasItsGeneratedTypeSignature()
    {
        var missing = new List<string>();
        var checkedCount = 0;
        foreach (var options in Library.GetTypes().Where(t => t.Name.EndsWith("SpecOptions", StringComparison.Ordinal)))
        {
            var indicator = Library.GetType("OoplesFinance.StockIndicators.Indicators."
                + options.Name.Substring(0, options.Name.Length - "SpecOptions".Length));
            if (indicator is null || !typeof(IBuiltInIndicator).IsAssignableFrom(indicator)) continue;
            foreach (var kept in options.GetConstructors().Where(c =>
                c.GetCustomAttribute<EditorBrowsableAttribute>()?.State == EditorBrowsableState.Never
                && c.GetCustomAttribute<ObsoleteAttribute>() is null))
            {
                checkedCount++;
                var names = kept.GetParameters().Select(p => p.Name).ToArray();
                var found = indicator.GetConstructors().Any(c =>
                {
                    var parameters = c.GetParameters();
                    return parameters.Length >= names.Length
                        && names.Select((n, i) => parameters[i].Name == n).All(match => match)
                        && c.GetCustomAttribute<EditorBrowsableAttribute>()?.State == EditorBrowsableState.Never;
                });
                if (!found) missing.Add(indicator.Name + "(" + string.Join(", ", names) + ")");
            }
        }

        checkedCount.Should().BeGreaterThan(0);
        missing.Should().BeEmpty();
    }

    [Fact]
    public void TheKeptSignaturesMeanWhatTheyMeantBefore()
    {
        var keptAma = typeof(Ama).GetConstructor(new[] { typeof(int) });
        var keptJma = typeof(Jma).GetConstructor(new[] { typeof(int) });
        keptAma.Should().NotBeNull();
        keptJma.Should().NotBeNull();
        var ama = (Ama?)keptAma?.Invoke(new object[] { 14 });
        var jma = (Jma?)keptJma?.Invoke(new object[] { 14 });
        ama?.Length.Should().Be(new Ama(14).Length);
        ama?.WarmupBars.Should().Be(new Ama(14).WarmupBars);
        jma?.WarmupBars.Should().Be(new Jma(14).WarmupBars);
        new AmaSpecOptions(14).FastLength.Should().Be(2);
    }
}
