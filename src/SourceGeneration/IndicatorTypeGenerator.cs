using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace OoplesFinance.StockIndicators.SourceGeneration;

/// <summary>
/// Emits one <c>IIndicator</c> type per options type, so a caller writes <c>new Rsi(14)</c> rather than
/// naming an indicator with a string.
/// </summary>
/// <remarks>
/// <para>
/// Read from the <c>*SpecOptions</c> constructors rather than from the <c>IndicatorName</c> enum, because the
/// enum knows only that an indicator exists: read from it, a type could only ever offer a single
/// <c>int? length</c>. The options constructors carry the real parameter lists -
/// <c>BollingerBandsSpecOptions(int, double, MovingAvgType)</c>, <c>MacdSpecOptions(int, int, int)</c> - which
/// is what makes a faithful typed surface possible at all.
/// </para>
/// <para>
/// Three readings feed one emit: the options constructors for parameters, <c>BuilderArmTargets</c> for which
/// batch indicator and output each options type stands for, and the <c>[Category]</c> attribute on each
/// <c>IndicatorName</c> member for which category interface the type implements.
/// </para>
/// </remarks>
[Generator]
public class IndicatorTypeGenerator : IIncrementalGenerator
{
    /// <summary>
    /// Indicators written by hand, which the emitter must not duplicate.
    /// </summary>
    /// <remarks>
    /// These are the specimens the generated output is held to. They stay hand-written until the emitted form
    /// is shown to match them, at which point they are deleted and their tests keep running against generated
    /// code - which is the only way to know the generator reproduces the shape rather than something near it.
    /// </remarks>
    // Members of MovingAvgType that smooth something other than price. Ehlers's Noise Elimination
    // Technology is a real smoother - it is what he applies inside the Market Meanness Index - but it
    // normalises a count of pairwise sign comparisons by 0.5 * n * (n - 1), so its output is a rank
    // statistic in [-1, 1] whatever the input is worth. It belongs on an oscillator or another bounded
    // series. IMovingAverage is what a caller hands to anything asking for a price average, so it stays
    // out of that surface and keeps its MovingAvgType member, which is how the batch still reaches it.
    /// <summary>
    /// Whether an expression names the IndicatorOutput enum, bare or qualified (Enums.IndicatorOutput,
    /// global::...IndicatorOutput); a qualified name must not drop the output and leave the arm on the primary.
    /// </summary>
    private static bool IsIndicatorOutputType(ExpressionSyntax expression) => expression switch
    {
        IdentifierNameSyntax identifier => identifier.Identifier.Text == "IndicatorOutput",
        MemberAccessExpressionSyntax member => member.Name.Identifier.Text == "IndicatorOutput",
        AliasQualifiedNameSyntax alias => alias.Name.Identifier.Text == "IndicatorOutput",
        _ => false,
    };

    private static readonly HashSet<string> NotAnAverage = new(StringComparer.Ordinal)
    {
        "EhlersNoiseEliminationTechnology",
    };

    // Indicators whose output needs more than `length` bars to mean anything, written as an expression in
    // $, the longest length the indicator declares.
    // Keys are IndicatorName members, not type names: a key naming no indicator is a silent no-op, and
    // WarmupBarsCoversTheWarmup is what catches the gap it leaves.
    //
    // Finite-window rules are arithmetic bounds:
    // Farey taps are bounded by the count of all positive fractions with denominator <= length,
    // and Hull averages compose a length window with a sqrt(length) window.
    //
    // The rest are recursions, which only approach their input. Each multiple is the bar the filter first
    // stays within 1e-6 of a constant series over 4000 bars, divided by the length it declares and rounded
    // up - measured at default parameters. That is the bar a step input settles by, not a promise for every
    // series: the adaptive ones (Ama, the Kaufman and deviation-scaled filters) slow down or speed up with
    // the data, which is why their multiples are the large ones.
    // Indicators that declare no length but still need bars before their output means anything, keyed by
    // IndicatorName. Each is derived from the algorithm and then measured the way WarmupRule's recursions are.
    //
    // The remaining entries lost their only length when it was found to have no effect, so their warm-up
    // cannot come from it. Each is the first bar from which the output no longer depends on history before
    // the start: the same indicator run over a series and over that series' last half agree, to 1e-6
    // relative, from this bar on. For a finite window that is exact and the same on every series. For a
    // nonlinear recursion or an adaptive filter it depends on the data, so it is an empirical figure: the latest
    // such bar over eight varied series each cut at sixteen points from bar 1000 to 4750, and the four series it
    // was first measured on, cut at 1500 (ModelsTests/WarmupHistoryIndependenceTests, which checks it exactly).
    // It covers that sample, not every series: a bound proven from each smoother's decay replaces it where one
    // has been derived (DerivedWarmup, DerivedStageWarmup).
    // Types that share an indicator's entry but publish different series, keyed by type name. MAMA and FAMA used
    // to claim 55, the bar they settle on a constant series. FAMA adapts at half MAMA's alpha and MAMA's alpha
    // falls to its slow limit when the phase moves, so on moving prices they depend on earlier history far longer:
    // the MAMA type, which publishes both lines, until bar 230; FAMA alone until bar 168.
    private static readonly Dictionary<string, int> FixedWarmupByType = new(StringComparer.Ordinal)
    {
        ["EhlersMesaAdaptiveMovingAverage"] = 230,
        ["FollowingAdaptiveMovingAverage"] = 168,
    };

    private static readonly Dictionary<string, int> FixedWarmup = new(StringComparer.Ordinal)
    {

        // Read the bar alone.
        ["TypicalPrice"] = 1,
        ["MedianPrice"] = 1,
        ["WeightedClose"] = 1,
        ["AveragePrice"] = 1,
        ["FullTypicalPrice"] = 1,
        ["Range"] = 1,
        ["MarketFacilitationIndex"] = 1,
        ["IchimokuChikouSpan"] = 1,

        // Read the previous bar too.
        ["TrueRange"] = 2,
        ["NetVolume"] = 2,
        ["FloorPivotPoints"] = 2,
        ["DemandIndex"] = 2,
        ["SupportAndResistanceOscillator"] = 2,

        // Fixed windows inside the calculation.
        ["MoveTracker"] = 3,
        ["FractalChaosOscillator"] = 5,
        ["BelkhayateTiming"] = 5,
        ["EhlersInverseFisherTransform"] = 14,
        ["ChandeMomentumOscillatorAbsoluteAverage"] = 21,
        ["ChandeMomentumOscillatorAverage"] = 21,
        ["TrendDetectionIndex"] = 60,
        ["PivotDetectorOscillator"] = 200,
        ["TFSMboPercentagePriceOscillator"] = 217,
        ["PringSpecialK"] = 734,

        // Path-dependent or recursive: the latest bar over the four series.
        ["ChandeCompositeMomentumIndex"] = 48,
        ["DynamicMomentumIndex"] = 56,
        ["ParabolicSAR"] = 95,
        ["EhlersVariableIndexDynamicAverage"] = 127,
        ["DiNapoliPercentagePriceOscillator"] = 171,
        ["AdaptiveRelativeStrengthIndex"] = 185,
        ["DemandOscillator"] = 218,
        ["DoubleSmoothedRelativeStrengthIndex"] = 218,
        ["CCTStochRelativeStrengthIndex"] = 216,
        // Measured on the published oscillator of net advances (#320), the close standing in for them.
        ["McClellanOscillator"] = 319,
        ["KurtosisIndicator"] = 472,
        ["FastandSlowRelativeStrengthIndexOscillator"] = 628,
        ["FastandSlowStochasticOscillator"] = 556,
        ["ChandeMomentumOscillatorAverageDisparityIndex"] = 1578,

        // Finite windows, exact: the last tap first reads a real bar at index taps - 1, which is bar number
        // taps, and WarmupBars counts bars, as an Sma(n) is ready on its n-th.
        ["EhlersFiniteImpulseResponseFilter"] = 7,
        ["Spencer15PointMovingAverage"] = 15,
        ["Spencer21PointMovingAverage"] = 21,

        // Cumulative from the first bar, so never independent of earlier history: the warm-up is the bars the
        // first defined value reads. VWAP and the step filter start at the first bar's price; CVI and Williams
        // A/D add nothing until a close can be compared with the one before.
        ["VolumeWeightedAveragePrice"] = 1,
        ["SettingLessTrendStepFiltering"] = 1,
        ["CumulativeVolumeIndex"] = 2,
        ["WilliamsAccumulationDistribution"] = 2,

        // No bound at all, like the cumulative ones: until the price reverses by the deviation, ZigZag's line
        // still runs from the last pivot, however far back, and a later pivot rewrites the bars before it. No
        // number of bars makes it independent of earlier history, so the warm-up is the one bar its first value
        // reads, not a measured figure. WarmupHistoryIndependenceTests shows the dependence never ends.
        ["ZigZag"] = 1,

        // Alpha is 2 / (count + 1): 2 on the first bar, which doubles the input, and 1 on the second, so the
        // average is the input from the second bar. From there alpha keeps falling with the bar count, so every
        // bar since the start keeps a weight: like the cumulative ones, it never stops depending on earlier
        // history (WarmupHistoryIndependenceTests), and its warm-up is the bars its first value reads.
        ["AlphaDecreasingExponentialMovingAverage"] = 2,

        // Recursions at their fixed coefficients, measured as WarmupRule's are: the bar each first stays
        // within tolerance of a constant series.
        ["UltimateMovingAverage"] = 47,
    };

    // Linear recursions at fixed coefficients, whose warm-up is derived rather than sampled (Helpers/LinearWarmup).
    // The difference between a run and the same run started later is the filter's free response from its state
    // at the cut, which no later input changes. Each state is at most the l1 norm of its impulse response times
    // the largest input, and the free response decays with the poles. The warm-up is the bar after which that
    // bound stays within 1e-6 of the output, for inputs within a factor of two of the output over the filter's
    // memory. Each is an expression in the type's own coefficients, so a caller's alpha moves it too.
    // They replace figures measured on a constant series or a few sampled ones, which understated two of them:
    // Chebyshev claimed 46 and its slowest wave still carried history at bar 611; smoothing claimed 1761 at
    // the default alpha of 0.01, and a smaller alpha remembers for longer still.
    private static readonly Dictionary<string, string> DerivedWarmup = new(StringComparer.Ordinal)
    {
        ["EhlersChebyshevLowPassFilter"] = "OoplesFinance.StockIndicators.Helpers.LinearWarmup.Chebyshev()",
        ["EhlersOptimumEllipticFilter"] = "OoplesFinance.StockIndicators.Helpers.LinearWarmup.Elliptic(false)",
        ["EhlersModifiedOptimumEllipticFilter"] = "OoplesFinance.StockIndicators.Helpers.LinearWarmup.Elliptic(true)",
        ["EhlersLeadingIndicator"] = "OoplesFinance.StockIndicators.Helpers.LinearWarmup.Leading(Alpha1, Alpha2)",
        ["DoubleExponentialSmoothing"] = "OoplesFinance.StockIndicators.Helpers.LinearWarmup.DoubleSmoothing(Alpha, Gamma)",
    };

    // The same measurement with every stage length doubled, for the FixedWarmup entries whose stage lengths are
    // parameters (#306). A measured warm-up holds only where it was measured; between and beyond the two points it
    // is carried linearly in the longest stage. Each is the latest bar over the same series and cuts as FixedWarmup.
    // Neither proportional scaling nor a fixed tail fits: Kurtosis needs 2.05 times its default warm-up at twice
    // its stages, DMI 1.07 times.
    private static readonly Dictionary<string, int> FixedWarmupDoubled = new(StringComparer.Ordinal)
    {
        ["AdaptiveRelativeStrengthIndex"] = 459,
        ["ChandeCompositeMomentumIndex"] = 98,
        ["ChandeMomentumOscillatorAbsoluteAverage"] = 41,
        ["ChandeMomentumOscillatorAverage"] = 41,
        ["ChandeMomentumOscillatorAverageDisparityIndex"] = 3386,
        ["DemandOscillator"] = 428,
        ["DoubleSmoothedRelativeStrengthIndex"] = 423,
        ["DynamicMomentumIndex"] = 60,
        ["EhlersInverseFisherTransform"] = 19,
        ["EhlersVariableIndexDynamicAverage"] = 151,
        ["FastandSlowRelativeStrengthIndexOscillator"] = 662,
        ["FastandSlowStochasticOscillator"] = 585,
        ["KurtosisIndicator"] = 966,
        ["McClellanOscillator"] = 614,
        ["PringSpecialK"] = 1469,
        ["TrendDetectionIndex"] = 120,
    };

    // Measured warm-ups that a derivation replaces where it applies (Helpers/LinearWarmup). @ is the indicator's options
    // and # the measured model, kept for the configurations the derivation does not cover: the McClellan oscillator is
    // linear at its exponential averages, and any other average type keeps the measured figure.
    private static readonly Dictionary<string, string> DerivedStageWarmup = new(StringComparer.Ordinal)
    {
        ["McClellanOscillator"] = "(@.MaType == MovingAvgType.ExponentialMovingAverage"
            + " ? OoplesFinance.StockIndicators.Helpers.LinearWarmup.McClellan(@.FastLength, @.SlowLength, @.SignalLength) : #)",
    };

    // Derived warm-ups of oscillators: they cross zero, so they are compared to an absolute tolerance, and the bound
    // holds up to an assumed input magnitude (LinearWarmup.OscillatorInputMagnitude). Their WarmupBars says so.
    private static readonly HashSet<string> OscillatorWarmup = new(StringComparer.Ordinal) { "McClellanOscillator" };

    private static readonly string[] OscillatorWarmupDoc =
    {
        "<summary>",
        "The bars before the output no longer depends on history before the first one: from this bar, a run started",
        "later agrees to an absolute 1e-6 on every output, for inputs up to 1e4 in magnitude. It is derived from the",
        "decay of the indicator's exponential averages, not sampled. Above 1e4 about ln(P / 1e4) / -ln(r) more bars are",
        "needed, where P is the input magnitude and r the slowest average's retention, 1 - 2 / (length + 1).",
        "With an average type other than exponential it is the figure measured on sample series.",
        "</summary>",
    };

    private static readonly Dictionary<string, string> WarmupRule = new(StringComparer.Ordinal)
    {
        // Exact. A triangular average spans exactly its length, which the default already says.
        // Aroon looks at the current bar and the length bars before it.
        ["AroonOscillator"] = "(int)System.Math.Min(int.MaxValue, $ + 1L)",
        ["AroonUp"] = "(int)System.Math.Min(int.MaxValue, $ + 1L)",
        ["AroonDown"] = "(int)System.Math.Min(int.MaxValue, $ + 1L)",
        ["FareySequenceWeightedMovingAverage"] = "(int)System.Math.Min(int.MaxValue, System.Math.Max(1L, $) * (System.Math.Max(1L, $) + 1) / 2 - 1)",
        ["HullMovingAverage"] = "$ + (int)System.Math.Ceiling(System.Math.Sqrt($))",
        // Wilder's RSI averages its first length changes, which take length + 1 closes.
        ["RelativeStrengthIndex"] = "(int)System.Math.Min(int.MaxValue, $ + 1L)",

        // Pole-filter decay: exp(-sqrt(2)*pi*n/period) for two poles and exp(-pi*n/period)
        // for three. Five/eight periods give a conservative tail after removing coefficient clamps.
        ["Ehlers2PoleButterworthFilterV1"] = "$ * 5",
        ["Ehlers2PoleButterworthFilterV2"] = "$ * 5",
        ["Ehlers2PoleSuperSmootherFilterV1"] = "$ * 5",
        ["Ehlers2PoleSuperSmootherFilterV2"] = "$ * 5",
        ["Ehlers3PoleButterworthFilterV1"] = "$ * 8",
        ["Ehlers3PoleButterworthFilterV2"] = "$ * 8",
        ["Ehlers3PoleSuperSmootherFilter"] = "$ * 8",

        // Measured. 1763 / 20 = 88.2, 988 / 14 = 70.6, 784 / 20 = 39.2, and so on down.
        // Zero-seeded Wilder residual is (1 - 1/length)^n <= exp(-n/length).
        // Eighteen periods meet the existing price-50, 1e-6 settling convention.
        ["WellesWilderMovingAverage"] = "(int)System.Math.Min(int.MaxValue, System.Math.Max(1L, $) * 18)",
        ["EhlersDeviationScaledMovingAverage"] = "$ * 89",
        ["AdaptiveMovingAverage"] = "$ * 71",
        ["EhlersKaufmanAdaptiveMovingAverage"] = "System.Math.Max(4500, $ * 40)",
        ["HoltExponentialMovingAverage"] = "$ * 20",
        ["AhrensMovingAverage"] = "$ * 17",
        ["ZeroLowLagMovingAverage"] = "$ * 15",
        ["RecursiveMovingTrendAverage"] = "$ * 11",
        ["ElasticVolumeWeightedMovingAverageV1"] = "$ * 10",
        ["WellRoundedMovingAverage"] = "$ * 10",
        ["IIRLeastSquaresEstimate"] = "$ * 9",
        ["EhlersInfiniteImpulseResponseFilter"] = "$ * 9",
        ["HampelFilter"] = "$ * 9",
        ["RegularizedExponentialMovingAverage"] = "$ * 9",
        ["EhlersMedianAverageAdaptiveFilter"] = "$ * 8",
        ["EhlersRecursiveMedianFilter"] = "$ * 7",
        ["EhlersSimpleDecycler"] = "$ * 5",
        ["FallingRisingFilter"] = "$ * 5",
        ["JurikMovingAverage"] = "$ * 5",
        ["EhlersSuperSmootherFilter"] = "$ * 4",
        ["EhlersBetterExponentialMovingAverage"] = "$ * 4",
        ["BryantAdaptiveMovingAverage"] = "$ * 4",
        ["RepulsionMovingAverage"] = "$ * 3",
        ["HybridConvolutionFilter"] = "$ * 3",
        ["LinearExtrapolation"] = "$ * 2",
        // A fractal is confirmed only once length bars follow the candidate and two more precede it.
        ["WilliamsFractals"] = "(int)System.Math.Min(int.MaxValue, (long)$ + 3)",
        ["ParametricCorrectiveLinearMovingAverage"] = "$ * 2",
        ["EhlersAllPassPhaseShifter"] = "$ * 2",
        ["VolatilityWaveMovingAverage"] = "$ * 2",
        // Each pole is another recursive term, so the filter settles more slowly the more of them it is
        // given. Two lengths covered the single-pole reading this used to publish for every key; the four
        // pole filter the batch publishes as Egf4 is still moving 40 bars in at length 14.
        ["EhlersGaussianFilter"] = "$ * 3",
        ["CompoundRatioMovingAverage"] = "$ * 2",
        ["VolatilityMovingAverage"] = "$ * 2",

    };

    private static readonly HashSet<string> HandWritten = new(StringComparer.Ordinal)
    {
        "Sma", "Ema", "BollingerBands"
    };


    // Preserve the existing Value series when a former single-output type exposes its remaining series.
    // These batch methods publish no CustomValues primary, so it cannot be inferred from their bodies.
    private static readonly Dictionary<string, string> ExpandedPrimary = new(StringComparer.Ordinal)
    {
        ["PrimeNumberBands"] = "UpperBand",
        ["EhlersSwissArmyKnife"] = "SmaFilter",
        ["EhlersVossPredictiveFilter"] = "Voss",
        ["EhlersAdaptiveRelativeStrengthIndexV1"] = "Earsi",
        ["EhlersAdaptiveStochasticIndicatorV1"] = "Easi",
        ["EhlersAdaptiveCommodityChannelIndexV1"] = "Eacci",
        ["EhlersEnhancedSignalToNoiseRatio"] = "Esnr",
        ["EhlersInstantaneousTrendlineV1"] = "Eit",
        ["UltimateMovingAverageBands"] = "MiddleBand",
        ["VariableMovingAverageBands"] = "MiddleBand",
        ["ChandeVolatilityIndexDynamicAverageIndicator"] = "Cvida1",
        ["VolatilityIndexDynamicAverageIndicator"] = "Vida1",
        ["UhlMaCrossoverSystem"] = "Cts",
        ["EhlersHilbertOscillator"] = "IQ",
        ["LBRPaintBars"] = "Aatr",
        ["PseudoPolynomialChannel"] = "MiddleBand",
        ["VervoortVolatilityBands"] = "MiddleBand",
        ["TurboTrigger"] = "BullLine",
        ["HistoricalVolatilityPercentile"] = "Hvp",
        ["QuantitativeQualitativeEstimation"] = "FastAtrRsi",
        ["PeriodicChannel"] = "K",
        ["EhlersAdaptiveCyberCycle"] = "Eacc",
        ["EhlersEmpiricalModeDecomposition"] = "Trend",
        ["RateOfChangeBands"] = "Roc",
        ["ScalpersChannel"] = "Scalper",
        ["StationaryExtrapolatedLevels"] = "Deviation",
        ["PriceLineChannel"] = "MiddleBand",
        ["PriceCurveChannel"] = "MiddleBand",
        ["RandomWalkIndex"] = "RwiHigh",
        ["EhlersModifiedRelativeStrengthIndex"] = "Emrsi",
        ["EhlersReverseEmaIndicatorV2"] = "EremaCycle",
        ["KaseSerialDependencyIndex"] = "KsdiUp",
        ["KaseDevStopV1"] = "Dev1",
        ["KaseDevStopV2"] = "Dev1",
        ["KaseIndicator"] = "KaseUp",
        ["MeanAbsoluteDeviationBands"] = "MiddleBand",
        ["MeanAbsoluteErrorBands"] = "MiddleBand",
        ["RootMovingAverageSquaredErrorBands"] = "MiddleBand",
        ["InterquartileRangeBands"] = "MiddleBand",
        ["TimeSeriesForecast"] = "MiddleBand",
        ["TironeLevels"] = "Am",
        ["ProjectedSupportAndResistance"] = "MiddleBand",
        ["TimePriceIndicator"] = "UpperBand",
        ["FractalChaosBands"] = "MiddleBand",
        ["ExtendedRecursiveBands"] = "MiddleBand",
        ["FlaggingBands"] = "MiddleBand",
        ["HawkeyeVolumeIndicator"] = "Up",
        ["PriceVolumeOscillator"] = "Po",
        ["PercentageTrailingStops"] = "LongStop",
        ["KaufmanAdaptiveBands"] = "MiddleBand",
        ["EfficientTrendStepChannel"] = "MiddleBand",
        ["LinearChannels"] = "UpperBand",
        ["MotionToAttractionChannels"] = "MiddleBand",
        ["EhlersHilbertTransformIndicator"] = "Quad",
        ["EhlersHilbertTransformer"] = "Real",
        ["EhlersHilbertTransformerIndicator"] = "Real",
        ["EhlersClassicHilbertTransformer"] = "Real",
        ["EhlersCorrelationCycleIndicator"] = "Real",
        ["ValueChartIndicator"] = "vClose",
        ["WilsonRelativePriceChannel"] = "S1",
        ["TimeAndMoneyChannel"] = "Median",
        ["HighLowMovingAverage"] = "MiddleBand",
        ["HurstCycleChannel"] = "FastMiddleBand",
        ["HurstBands"] = "MiddleBand",
        ["HirashimaSugitaRS"] = "MiddleBand",
        ["VortexBands"] = "UpperBand",
        ["_4MovingAverageConvergenceDivergence"] = "Macd1",
        ["_4PercentagePriceOscillator"] = "Ppo1",
        ["WaddahAttarExplosion"] = "T1",
        ["DrunkardWalk"] = "UpWalk",
        ["VolumeAdaptiveBands"] = "MiddleBand",
        ["DEnvelope"] = "MiddleBand",
        ["GChannels"] = "MiddleBand",
        ["EhlersDecyclerOscillatorV1"] = "FastEdo",
        ["SmartEnvelope"] = "MiddleBand",
        ["RangeBands"] = "MiddleBand",
        ["RangeIdentifier"] = "MiddleBand",
        ["MovingAverageDisplacedEnvelope"] = "MiddleBand",
        ["EmaWaveIndicator"] = "Wa",
        ["FunctionToCandles"] = "Close",
        ["ProjectionBands"] = "MiddleBand",
        ["DidiIndex"] = "Curta",
        ["AutoDispersionBands"] = "MiddleBand",
        ["BollingerBandsWithAtrPct"] = "MiddleBand",
        ["AbsoluteStrengthMTFIndicator"] = "Bulls",
        ["GatorOscillator"] = "Top",
        ["GuppyDistanceIndicator"] = "FastDistance",
        ["AdaptivePriceZoneIndicator"] = "MiddleBand",
        ["NarrowSidewaysChannel"] = "MiddleBand",
        ["TrendTraderBands"] = "MiddleBand",
        ["MovingAverageEnvelope"] = "MiddleBand",
        ["UniChannel"] = "MiddleBand",
        ["KeltnerChannels"] = "MiddleBand",
        ["MovingAverageSupportResistance"] = "MiddleBand",
        ["PriceHeadleyAccelerationBands"] = "MiddleBand",
        ["SmoothedVolatilityBands"] = "MiddleBand",
        ["SupportResistance"] = "Support",
        ["AverageTrueRangeChannel"] = "UpperBand",
        ["BollingerBandsFibonacciRatios"] = "MiddleBand",
        ["MovingAverageChannel"] = "MiddleBand",
        ["StandardDeviationChannel"] = "MiddleBand",
        ["StollerAverageRangeChannels"] = "MiddleBand",
        ["HighLowBands"] = "MiddleBand",
        ["KirshenbaumBands"] = "MiddleBand",
        ["BayesianOscillator"] = "SigmaProbsDown",
        ["BuffAverage"] = "FastBuff",
        ["ChartmillValueIndicator"] = "Cmvc",
        ["Dema2Lines"] = "Dema1",
        ["DailyAveragePriceDelta"] = "UpperBand",
        ["FibonacciRetrace"] = "UpperBand",
        ["DynamicSupportAndResistance"] = "MiddleBand",
        ["MovingAverageBands"] = "UpperBand",
        ["TrendContinuationFactor"] = "TcfPlus",
        ["WoodieCommodityChannelIndex"] = "FastCci"
    };

    /// <inheritdoc/>
    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        var optionsTypes = context.SyntaxProvider
            .CreateSyntaxProvider(
                predicate: static (node, _) => IsOptionsType(node),
                transform: static (ctx, _) => ReadOptionsType(ctx.Node))
            .Where(static x => x is not null)
            .Collect();

        var armTargets = context.SyntaxProvider
            .CreateSyntaxProvider(
                predicate: static (node, _) => IsArmTargetEntry(node),
                transform: static (ctx, _) => ReadArmTarget(ctx.Node))
            .Where(static x => x is not null)
            .Collect();

        var categories = context.SyntaxProvider
            .CreateSyntaxProvider(
                predicate: static (node, _) => node is EnumDeclarationSyntax e
                    && e.Identifier.Text == "IndicatorName",
                transform: static (ctx, _) => ReadCategories((EnumDeclarationSyntax)ctx.Node))
            .Where(static x => x is not null)
            .Collect();

        // The batch methods carry the defaults a v1 caller has always seen, so the typed surface agrees
        // with what the library actually defaults to rather than inventing its own numbers.
        var batchDefaults = context.SyntaxProvider
            .CreateSyntaxProvider(
                predicate: static (node, _) => node is MethodDeclarationSyntax m
                    && m.Identifier.Text.StartsWith("Calculate", StringComparison.Ordinal),
                transform: static (ctx, _) => ReadBatchDefaults((MethodDeclarationSyntax)ctx.Node))
            .Where(static x => x is not null)
            .Collect();

        // Reuses the reader the output map is built from, so the typed members cannot describe outputs the
        // indicator does not publish - the two would otherwise drift the moment a calculation changed.
        var directOutputs = context.SyntaxProvider
            .CreateSyntaxProvider(
                predicate: static (node, _) => IndicatorOutputMapGenerator.IsCalculationMethod(node),
                transform: static (ctx, _) => IndicatorOutputMapGenerator.ReadPublishedOutputs(ctx.Node))
            .Where(static x => x is not null)
            .Collect();

        // Resolve shared-helper publications just as the output map does, including expression-bodied aliases.
        var helperOutputs = context.SyntaxProvider
            .CreateSyntaxProvider(
                predicate: static (node, _) => HelperRoutedOutputs.IsCandidate(node),
                transform: static (ctx, _) => HelperRoutedOutputs.Read(ctx))
            .Where(static x => x is not null)
            .Collect();
        var publishedOutputs = directOutputs.Combine(helperOutputs)
            .Select(static (source, _) => source.Left.AddRange(HelperRoutedOutputs.Resolve(source.Right)));

        // Every member of MovingAvgType is an average the batch calculations already know how to run, so a
        // generated type whose indicator shares that name is one of them and can be handed to a component
        // parameter that asks for IMovingAverage.
        var movingAverages = context.SyntaxProvider
            .CreateSyntaxProvider(
                predicate: static (node, _) => node is EnumDeclarationSyntax e
                    && e.Identifier.Text == "MovingAvgType",
                transform: static (ctx, _) => ((EnumDeclarationSyntax)ctx.Node).Members
                    .Select(m => m.Identifier.Text).ToImmutableArray())
            .Collect();

        // How many averages each calculation asks for. An indicator that smooths two different things needs
        // to be handed two, and one component answering both call sites would make a difference of averages
        // into a difference of one average with itself - AwesomeOscillator returns zero that way.
        var averageCounts = context.SyntaxProvider
            .CreateSyntaxProvider(
                predicate: static (node, _) => node is MethodDeclarationSyntax m
                    && m.Identifier.Text.StartsWith("Calculate", StringComparison.Ordinal),
                transform: static (ctx, _) => ReadAverageCount((MethodDeclarationSyntax)ctx.Node))
            .Where(static x => x is not null)
            .Collect();

        var combined = optionsTypes.Combine(armTargets).Combine(categories)
            .Combine(batchDefaults).Combine(publishedOutputs).Combine(movingAverages)
            .Combine(averageCounts);

        context.RegisterSourceOutput(combined, static (spc, source) =>
            Emit(source.Left.Left.Left.Left.Left.Left, source.Left.Left.Left.Left.Left.Right,
                source.Left.Left.Left.Left.Right, source.Left.Left.Left.Right, source.Left.Left.Right,
                source.Left.Right, source.Right, spc));
    }

    /// <summary>How many averages one calculation asks for, and which indicator it is.</summary>
    private sealed class AverageCountReading
    {
        internal AverageCountReading(string indicatorName, int count)
        {
            IndicatorName = indicatorName;
            Count = count;
        }

        internal string IndicatorName { get; }

        internal int Count { get; }
    }

    /// <summary>
    /// Counts the averages a calculation asks for by its maType parameter, and the indicator it publishes as.
    /// </summary>
    private static AverageCountReading? ReadAverageCount(MethodDeclarationSyntax method)
    {
        if (method.Body is null)
        {
            return null;
        }

        var body = method.Body.ToString();
        var name = System.Text.RegularExpressions.Regex.Match(
            body, @"IndicatorName\s*=\s*IndicatorName\.(\w+)");
        if (!name.Success)
        {
            return null;
        }

        // The average parameter is not always called maType - CalculateRelativeStrengthIndex names it
        // movingAvgType, and matching one spelling counted its three requests as none, so the generated
        // type offered no SecondAverage or ThirdAverage to configure. Take the name from the signature
        // rather than guessing it, so a third spelling cannot go quiet the same way.
        var averageParameter = method.ParameterList.Parameters
            .FirstOrDefault(p => p.Type is not null && p.Type.ToString().EndsWith("MovingAvgType", StringComparison.Ordinal));
        if (averageParameter is null)
        {
            return new AverageCountReading(name.Groups[1].Value, 0);
        }

        var asks = System.Text.RegularExpressions.Regex.Matches(
            body,
            @"GetMovingAverageList\(\s*stockData\s*,\s*"
                + System.Text.RegularExpressions.Regex.Escape(averageParameter.Identifier.Text)
                + @"\b").Count;

        // The precision kernel owns the three built-in averages; the builder still exposes each
        // stage for callers supplying independent/custom components.
        if (name.Groups[1].Value is "StandardDeviationVolatility" or "RelativeSpreadStrength" or "KaseDevStopV1" or "EhlersEmpiricalModeDecomposition") asks = 3;
        if (name.Groups[1].Value is "KasePeakOscillatorV2" or "SqueezeMomentumIndicator" or "StationaryExtrapolatedLevels") asks = 1;
        if (name.Groups[1].Value is "VariableMovingAverageBands" or "SortinoRatio" or "TwiggsMoneyFlow" or "RSINGIndicator" or "SellGravitationIndex") asks = 2;
        if (name.Groups[1].Value == "QuantitativeQualitativeEstimation") asks = 5;
        // Volume, nested ATR, then the published pressure signal each consume a component.
        if (name.Groups[1].Value == "VolumePositiveNegativeIndicator") asks = 3;
        // These wrappers consume two averages inside the oscillator and one after it.
        if (name.Groups[1].Value is "EhlersRelativeStrengthIndexInverseFisherTransform"
            or "EhlersCommodityChannelIndexInverseFisherTransform") asks = 3;
        return new AverageCountReading(name.Groups[1].Value, asks);
    }

    private static string Ordinal(int n) => n switch
    {
        2 => "second",
        3 => "third",
        4 => "fourth",
        5 => "fifth",
        _ => "average" + n
    };

    private static bool IsOptionsType(SyntaxNode node) =>
        node is ClassDeclarationSyntax c
        && c.Identifier.Text.EndsWith("SpecOptions", StringComparison.Ordinal)
        && c.BaseList is not null
        && c.BaseList.Types.Any(t => t.Type.ToString() == "IIndicatorSpecOptions")
        && !IsObsolete(c);

    /// <summary>
    /// A deprecated options type gets no indicator.
    /// </summary>
    /// <remarks>
    /// Emitting one is a CS0618 build error, because the generated file has no file-wide suppression the way
    /// <c>IndicatorCompute.cs</c> does - and suppressing it would be the wrong fix anyway. These are deprecated
    /// because they compute the wrong thing: <c>ComparePriceMomentumOscillator</c> compares a stock against a
    /// market series and cannot be computed from one series at all, so a typed indicator for it would offer a
    /// caller something that cannot work.
    /// </remarks>
    private static bool IsObsolete(ClassDeclarationSyntax declaration) =>
        declaration.AttributeLists.Any(list => list.Attributes.Any(attribute =>
        {
            var name = attribute.Name.ToString();
            return name == "Obsolete" || name == "ObsoleteAttribute"
                || name.EndsWith(".Obsolete", StringComparison.Ordinal)
                || name.EndsWith(".ObsoleteAttribute", StringComparison.Ordinal);
        }));

    // [Obsolete], [ObsoleteAttribute], [System.Obsolete] and [global::System.ObsoleteAttribute] all name it.
    private static bool IsObsoleteName(string name)
    {
        var simple = name.Substring(name.LastIndexOfAny(new[] { '.', ':' }) + 1);
        return simple == "Obsolete" || simple == "ObsoleteAttribute";
    }

    /// <summary>
    /// The widest constructor is the canonical one: the narrower overloads exist to default a parameter the
    /// widest one takes, so reading a narrow one would silently drop a knob the caller should have.
    /// </summary>
    private static OptionsReading? ReadOptionsType(SyntaxNode node)
    {
        var declaration = (ClassDeclarationSyntax)node;

        ConstructorDeclarationSyntax? widest = null;
        var compatible = new List<List<ParameterReading>>();
        foreach (var member in declaration.Members)
        {
            if (member is not ConstructorDeclarationSyntax ctor)
            {
                continue;
            }

            // A constructor that chains to another with ": this(...)" is one of the narrower overloads. One
            // hidden from the editor is a signature kept for callers compiled against it; the generated type
            // keeps the matching one.
            if (ctor.Initializer is not null
                && ctor.Initializer.ThisOrBaseKeyword.IsKind(SyntaxKind.ThisKeyword))
            {
                if (ctor.AttributeLists.SelectMany(list => list.Attributes)
                    .Any(attribute => attribute.Name.ToString().EndsWith("EditorBrowsable", StringComparison.Ordinal)))
                {
                    compatible.Add(ctor.ParameterList.Parameters
                        .Where(parameter => parameter.Type is not null)
                        .Select(parameter => new ParameterReading(parameter.Type?.ToString() ?? string.Empty,
                            parameter.Identifier.Text, parameter.Default?.Value.ToString()))
                        .ToList());
                }

                continue;
            }

            if (widest is null || ctor.ParameterList.Parameters.Count > widest.ParameterList.Parameters.Count)
            {
                widest = ctor;
            }
        }

        // An options property marked [Obsolete("Has no effect ...")] is a parameter the batch calculation
        // never reads. Offering it on the generated type forced every caller to pass a meaningless value,
        // so it is left off the constructor and the options receive its default instead.
        var inert = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var member in declaration.Members)
        {
            if (member is PropertyDeclarationSyntax property
                && property.AttributeLists.SelectMany(list => list.Attributes).Any(attribute =>
                    IsObsoleteName(attribute.Name.ToString())
                    && attribute.ArgumentList is not null
                    && attribute.ArgumentList.ToString().Contains("Has no effect")))
            {
                inert.Add(property.Identifier.Text);
            }
        }

        var parameters = new List<ParameterReading>();
        if (widest is not null)
        {
            foreach (var parameter in widest.ParameterList.Parameters)
            {
                if (parameter.Type is null)
                {
                    continue;
                }

                parameters.Add(new ParameterReading(
                    parameter.Type.ToString(),
                    parameter.Identifier.Text,
                    parameter.Default?.Value.ToString(),
                    inert.Contains(parameter.Identifier.Text)));
            }
        }

        return new OptionsReading(declaration.Identifier.Text, parameters, compatible);
    }

    private static bool IsArmTargetEntry(SyntaxNode node) =>
        node is InitializerExpressionSyntax init
        && init.Parent is ObjectCreationExpressionSyntax creation
        && creation.Type.ToString().Contains("Dictionary<Type, BuilderArmTarget>");

    /// <summary>
    /// Reads the <c>[typeof(XSpecOptions)] = new(IndicatorName.Y, "Key")</c> entries that say what each
    /// options type actually computes.
    /// </summary>
    private static ImmutableArray<ArmTargetReading>? ReadArmTarget(SyntaxNode node)
    {
        var initializer = (InitializerExpressionSyntax)node;
        var readings = ImmutableArray.CreateBuilder<ArmTargetReading>();

        foreach (var expression in initializer.Expressions)
        {
            if (expression is not AssignmentExpressionSyntax assignment)
            {
                continue;
            }

            if (assignment.Left is not ImplicitElementAccessSyntax access
                || access.ArgumentList.Arguments.Count != 1)
            {
                continue;
            }

            if (access.ArgumentList.Arguments[0].Expression is not TypeOfExpressionSyntax typeOf)
            {
                continue;
            }

            var optionsType = typeOf.Type.ToString();
            string? indicatorName = null;
            string? outputKey = null;

            if (assignment.Right is BaseObjectCreationExpressionSyntax creation
                && creation.ArgumentList is not null
                && creation.ArgumentList.Arguments.Count > 0)
            {
                var first = creation.ArgumentList.Arguments[0].Expression.ToString();
                const string prefix = "IndicatorName.";
                if (first.StartsWith(prefix, StringComparison.Ordinal))
                {
                    indicatorName = first.Substring(prefix.Length);
                }

                // The output is named as an IndicatorOutput member; Emit turns it back into the published key
                // the member stands for, since that is what the published-output readings are keyed by.
                if (creation.ArgumentList.Arguments.Count > 1
                    && creation.ArgumentList.Arguments[1].Expression is MemberAccessExpressionSyntax outputMember
                    && IsIndicatorOutputType(outputMember.Expression))
                {
                    outputKey = outputMember.Name.Identifier.Text;
                }
            }

            // BuilderArgument("Length", "fastLength") says the options property Length is the batch
            // method's fastLength parameter. Without it the default for a renamed argument is looked
            // up under a name the batch method does not have, and silently not found.
            var renames = ImmutableArray.CreateBuilder<(string Property, string Parameter)>();
            if (assignment.Right is BaseObjectCreationExpressionSyntax withArgs
                && withArgs.ArgumentList is not null)
            {
                foreach (var argument in withArgs.ArgumentList.Arguments)
                {
                    if (argument.Expression is BaseObjectCreationExpressionSyntax nested
                        && nested.ArgumentList is not null
                        && nested.ArgumentList.Arguments.Count == 2
                        && nested.ArgumentList.Arguments[0].Expression is LiteralExpressionSyntax propertyLiteral
                        && nested.ArgumentList.Arguments[1].Expression is LiteralExpressionSyntax parameterLiteral)
                    {
                        renames.Add((propertyLiteral.Token.ValueText, parameterLiteral.Token.ValueText));
                    }
                }
            }

            if (indicatorName is not null)
            {
                readings.Add(new ArmTargetReading(optionsType, indicatorName, outputKey, renames.ToImmutable()));
            }
        }

        return readings.Count > 0 ? readings.ToImmutable() : null;
    }

    /// <summary>Reads the category each indicator was tagged with, which decides its interface.</summary>
    private static ImmutableArray<CategoryReading>? ReadCategories(EnumDeclarationSyntax declaration)
    {
        var readings = ImmutableArray.CreateBuilder<CategoryReading>();

        foreach (var member in declaration.Members)
        {
            foreach (var list in member.AttributeLists)
            {
                foreach (var attribute in list.Attributes)
                {
                    if (attribute.Name.ToString() != "Category"
                        || attribute.ArgumentList is null
                        || attribute.ArgumentList.Arguments.Count == 0)
                    {
                        continue;
                    }

                    var value = attribute.ArgumentList.Arguments[0].Expression.ToString();
                    const string prefix = "IndicatorType.";
                    if (value.StartsWith(prefix, StringComparison.Ordinal))
                    {
                        readings.Add(new CategoryReading(member.Identifier.Text, value.Substring(prefix.Length)));
                    }
                }
            }
        }

        return readings.Count > 0 ? readings.ToImmutable() : null;
    }

    /// <summary>Reads the defaults off a batch calculation, keyed by the method name.</summary>
    private static BatchReading? ReadBatchDefaults(MethodDeclarationSyntax method)
    {
        var defaults = ImmutableArray.CreateBuilder<(string Name, string Default)>();
        foreach (var parameter in method.ParameterList.Parameters)
        {
            if (parameter.Default is not null)
            {
                defaults.Add((parameter.Identifier.Text, parameter.Default.Value.ToString()));
            }
        }

        return defaults.Count > 0
            ? new BatchReading(method.Identifier.Text, defaults.ToImmutable())
            : null;
    }

    private static void Emit(
        ImmutableArray<OptionsReading?> optionsTypes,
        ImmutableArray<ImmutableArray<ArmTargetReading>?> armTargets,
        ImmutableArray<ImmutableArray<CategoryReading>?> categories,
        ImmutableArray<BatchReading?> batchReadings,
        ImmutableArray<IndicatorOutputMapGenerator.PublishedOutputs?> publishedOutputs,
        ImmutableArray<ImmutableArray<string>> movingAverageMembers,
        ImmutableArray<AverageCountReading?> averageCounts,
        SourceProductionContext context)
    {
        // Keyed by the IndicatorName the calculation assigns, which is the same key the arm targets use.
        var averagesAskedFor = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var reading in averageCounts)
        {
            if (reading is not null && reading.Count > 0)
            {
                averagesAskedFor[reading.IndicatorName] = reading.Count;
            }
        }

        // An arm target names its output as an IndicatorOutput member; everything below compares published
        // keys, so read each member back to the key it was generated from.
        var keyOfMember = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var reading in publishedOutputs)
        {
            if (reading is null)
            {
                continue;
            }

            foreach (var key in reading.Keys)
            {
                keyOfMember[IndicatorOutputMapGenerator.MemberName(key)] = key;
            }
        }

        var targets = new Dictionary<string, ArmTargetReading>(StringComparer.Ordinal);
        foreach (var batch in armTargets)
        {
            if (batch is null)
            {
                continue;
            }

            foreach (var reading in batch)
            {
                var resolvedReading = reading;
                if (reading.OutputKey is { } member && keyOfMember.TryGetValue(member, out var publishedKey))
                {
                    resolvedReading = new ArmTargetReading(reading.OptionsType, reading.IndicatorName, publishedKey,
                        reading.Renames);
                }

                targets[reading.OptionsType] = resolvedReading;
            }
        }

        var categoryOf = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var batch in categories)
        {
            if (batch is null)
            {
                continue;
            }

            foreach (var reading in batch)
            {
                categoryOf[reading.IndicatorName] = reading.Category;
            }
        }

        var batchOf = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
        foreach (var reading in batchReadings)
        {
            if (reading is null)
            {
                continue;
            }

            // Several overloads can share a name; the one declaring the most defaults is the fullest.
            if (!batchOf.TryGetValue(reading.MethodName, out var existing)
                || reading.Defaults.Length > existing.Count)
            {
                var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (var (name, value) in reading.Defaults)
                {
                    map[name] = value;
                }

                batchOf[reading.MethodName] = map;
            }
        }

        // One entry per indicator, keeping the fullest reading: a calculation can publish its outputs from
        // more than one branch, and the shorter branch would describe fewer members than exist.
        var outputsOf = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        var primaryOf = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var reading in publishedOutputs)
        {
            if (reading is null)
            {
                continue;
            }

            if (!outputsOf.TryGetValue(reading.IndicatorName, out var existing)
                || reading.Keys.Count > existing.Count)
            {
                outputsOf[reading.IndicatorName] = reading.Keys;
            }

            if (reading.PrimaryKey.Length > 0)
            {
                primaryOf[reading.IndicatorName] = reading.PrimaryKey;
            }
        }

        var movingAverages = new HashSet<string>(StringComparer.Ordinal);
        foreach (var batch in movingAverageMembers)
        {
            foreach (var member in batch)
            {
                if (NotAnAverage.Contains(member))
                {
                    continue;
                }

                movingAverages.Add(member);
            }
        }

        if (targets.Count == 0)
        {
            return;
        }

        var builder = new StringBuilder();
        builder.AppendLine("// <auto-generated/>");
        builder.AppendLine("#nullable enable");
        builder.AppendLine();
        builder.AppendLine("using OoplesFinance.StockIndicators.Builder.Specs;");
        builder.AppendLine("using OoplesFinance.StockIndicators.Enums;");
        builder.AppendLine();
        builder.AppendLine("namespace OoplesFinance.StockIndicators.Indicators;");

        var primaryBindings = new List<string>();
        var emitted = 0;
        var multi = 0;
        var collided = 0;
        foreach (var options in optionsTypes)
        {
            // Only a missing options type is a reason to skip. A parameterless one is a real indicator -
            // ContractHighSpecOptions is mapped and has a public parameterless constructor - and the
            // constructor emission below already produces ContractHigh() from an empty parameter list.
            if (options is null)
            {
                continue;
            }

            var typeName = options.Name.Substring(0, options.Name.Length - "SpecOptions".Length);
            if (HandWritten.Contains(typeName) || !targets.TryGetValue(options.Name, out var target))
            {
                continue;
            }

            // A type that selects one named output of an average is not itself that average: LinRegSlope
            // publishes LinearRegression's "Slope" series, so tagging it IMovingAverage would let it be
            // handed to anything asking for an average, and IBuiltInMovingAverage.AvgType would then
            // silently substitute the regression line for the slope. Only the indicator's primary series -
            // no output key, or the first key it publishes - is the average itself.
            var averageName = target.IndicatorName == "WellesWilderMovingAverage"
                ? "WildersSmoothingMethod" : target.IndicatorName;
            var isAverage = movingAverages.Contains(averageName)
                && (target.OutputKey is null
                    || (outputsOf.TryGetValue(target.IndicatorName, out var ownKeys)
                        && ownKeys.Count > 0
                        && string.Equals(ownKeys[0], target.OutputKey, StringComparison.Ordinal)));
            var interfaces = new List<string> { "IBuiltInIndicator" };
            if (isAverage)
            {
                interfaces.Insert(0, "IMovingAverage");
                interfaces.Add("IBuiltInMovingAverage");
            }
            if (categoryOf.TryGetValue(target.IndicatorName, out var category))
            {
                interfaces.Insert(0, CategoryInterface(category));
            }

            // An options type standing for one named output is single-output however many its indicator
            // publishes - AlligatorJawSpecOptions is the Jaws series, not the whole Alligator.
            var outputKeys = new List<string>();
            if (target.OutputKey is null
                && outputsOf.TryGetValue(target.IndicatorName, out var published)
                && published.Count > 1)
            {
                outputKeys = published;
            }

            var memberNames = outputKeys.Select(Identifier).ToList();

            // The indicator's own series takes the Value name and its siblings keep theirs.
            // MultiOutputIndicatorBase does not declare Value, so a key matching the type name could not be a
            // member of it anyway - 30 types would otherwise lose every typed member over one word, Macd
            // among them. But matching the type name only ever caught the indicators whose key happens to be
            // spelled like them: Kama publishes Er/Kama and matched, while PoweredKaufmanAdaptiveMovingAverage
            // publishes Per/Pkama and did not, leaving run[indicator] resolving to its efficiency ratio. The
            // batch says which series it stands for with SetCustomValues, so use that where it is known and
            // keep the name match for the rest.
            primaryOf.TryGetValue(target.IndicatorName, out var primaryKey);
            if (ExpandedPrimary.TryGetValue(typeName, out var preservedPrimary)) primaryKey = preservedPrimary;
            if (ExpandedPrimary.TryGetValue(typeName, out var bindingPrimary))
                primaryBindings.Add("        typeof(" + options.Name + ") == optionsType ? IndicatorOutput."
                    + IndicatorOutputMapGenerator.MemberName(bindingPrimary) + " :");
            for (var i = 0; i < memberNames.Count; i++)
            {
                var isPrimary = primaryKey is { Length: > 0 }
                    ? string.Equals(outputKeys[i], primaryKey, StringComparison.Ordinal)
                    : string.Equals(memberNames[i], typeName, StringComparison.Ordinal);

                // These types already exposed StochRsi before the calculation's intermediate
                // SetCustomValues call was removed. Preserve that public name as primary
                // inference improves; slot zero remains their PrimaryOutput.
                var preserveStochRsiName = target.IndicatorName == "StochasticRelativeStrengthIndex"
                    && memberNames[i] == "StochRsi" && typeName != "StochRsi";
                if (isPrimary && !preserveStochRsiName)
                {
                    memberNames[i] = "Value";
                }
            }

            var reserved = new HashSet<string>(StringComparer.Ordinal)
            {
                "Source", "Outputs", "Components", "WarmupBars", "Of", "Uses", "CreateState",
                "Equals", "GetHashCode", "GetType", "ToString", typeName
            };
            foreach (var parameter in options.Parameters)
            {
                reserved.Add(Capitalise(parameter.Name));
            }

            // Keep every output. Resolve punctuation/parameter collisions instead of silently discarding
            // the entire multi-output contract (for example Eclpf-2/Eclpf2 and the Length parameter).
            var primarySlot = primaryKey is null ? memberNames.IndexOf("Value") : outputKeys.IndexOf(primaryKey);
            var originalNames = memberNames.ToArray();
            var occupied = new HashSet<string>(reserved, StringComparer.Ordinal) { "Output" };
            for (var i = 0; i < memberNames.Count; i++)
            {
                var candidate = memberNames[i];
                if (originalNames.Count(name => name == candidate) > 1 && outputKeys[i].Contains("-"))
                    candidate = Identifier(outputKeys[i].Replace("-", "Minus"));
                var stem = candidate;
                var suffix = 0;
                while (!occupied.Add(candidate))
                    candidate = stem + "Output" + (suffix++ == 0 ? "" : suffix.ToString());
                if (candidate != memberNames[i]) collided++;
                memberNames[i] = candidate;
            }

            var isMulti = outputKeys.Count > 1;
            var baseType = isMulti ? "MultiOutputIndicatorBase" : "IndicatorBase";

            builder.AppendLine();
            builder.AppendLine("/// <summary>" + Escape(typeName) + ".</summary>");
            builder.AppendLine("public sealed class " + typeName + " : " + baseType + ", "
                + string.Join(", ", interfaces));
            builder.AppendLine("{");

            batchOf.TryGetValue("Calculate" + target.IndicatorName, out var batchDefaults);
            var resolved = ResolveDefaults(options.Parameters, target, batchDefaults);

            // A MovingAvgType parameter becomes an IMovingAverage component, so a caller can hand in one of
            // ours or one of their own. Only where the batch method states a default, because that default is
            // what the options type still receives when the caller supplies nothing - without it there would
            // be nothing to fall back to.
            var asComponent = new bool[options.Parameters.Count];
            for (var i = 0; i < options.Parameters.Count; i++)
            {
                asComponent[i] = options.Parameters[i].Type == "MovingAvgType" && resolved[i] is not null;
            }

            var componentCount = asComponent.Count(x => x);

            // A calculation that smooths several things asks for an average once per thing, and its options
            // type carries only one MovingAvgType to name them all with. Naming one is fine - it applies to
            // every one of them - but handing over a single IMovingAverage cannot, because the enum is
            // re-parameterised at each call site and a configured average is not. So the extra ones get
            // parameters of their own, and the caller says which average smooths what.
            var extraAverages = new List<string>();
            if (componentCount == 1
                && averagesAskedFor.TryGetValue(target.IndicatorName, out var asked)
                && asked > 1)
            {
                for (var i = 2; i <= asked; i++)
                {
                    extraAverages.Add(Ordinal(i) + "Average");
                }
            }

            // The extra averages follow the average they extend and every parameter the options type requires.
            // A knob the options type defaults for itself is optional and comes after them, so adding one later
            // leaves new Ema(...) handed in by position as the second average meaning the second average.
            // An inert parameter keeps its place as null until the extras are placed, so positions still line up
            // with options.Parameters; it is dropped from the signature after.
            var declared = options.Parameters.Select((p, i) =>
                p.Inert ? null
                : asComponent[i]
                    ? "IMovingAverage? " + p.Name + " = null"
                    : p.Type + " " + p.Name + (resolved[i] is null ? string.Empty : " = " + resolved[i]))
                .ToList();
            var extrasAt = declared.Count;
            if (extraAverages.Count > 0)
            {
                extrasAt = Array.FindLastIndex(asComponent, value => value) + 1;
                for (var i = extrasAt; i < options.Parameters.Count; i++)
                {
                    if (!options.Parameters[i].Inert && options.Parameters[i].Default is null)
                    {
                        extrasAt = i + 1;
                    }
                }
            }
            declared.InsertRange(extrasAt, extraAverages.Select(a => "IMovingAverage? " + a + " = null"));
            var signature = string.Join(", ", declared.Where(text => text is not null));

            // Constructors this type had before, kept hidden so code compiled against them still finds them:
            // the extra averages at the end, where they were before knobs could follow them, and each signature
            // the options type keeps. Each forwards by name, so it means what it meant. Parameters up to the
            // first one that differs from the current constructor have no default, so a call that fits the
            // current one keeps binding to it.
            var currentSignature = options.Parameters.Select((p, i) => (Type: asComponent[i] ? "IMovingAverage?" : p.Type,
                    p.Name, Default: asComponent[i] ? "null" : resolved[i]))
                .ToList();
            currentSignature.InsertRange(extrasAt, extraAverages.Select(a => (Type: "IMovingAverage?", Name: a, Default: (string?)"null")));
            // An inert parameter is not on the current constructor, so a kept signature naming it is skipped below;
            // the error-obsolete constructors further down are the only ones that take it.
            currentSignature.RemoveAll(c => options.Parameters.Exists(p => p.Inert && p.Name == c.Name));
            var earlier = new List<List<(string Type, string Name, string? Default)>>();
            if (extraAverages.Count > 0 && extrasAt != options.Parameters.Count)
            {
                earlier.Add(options.Parameters.Select((p, i) => (Type: asComponent[i] ? "IMovingAverage?" : p.Type,
                        p.Name, Default: asComponent[i] ? "null" : resolved[i]))
                    .Concat(extraAverages.Select(a => (Type: "IMovingAverage?", Name: a, Default: (string?)"null")))
                    .ToList());
            }

            foreach (var kept in options.Compatible)
            {
                var mapped = new List<(string Type, string Name, string? Default)>();
                foreach (var parameter in kept)
                {
                    var at = options.Parameters.FindIndex(p => p.Name == parameter.Name);
                    mapped.Add(at >= 0 && asComponent[at]
                        ? ("IMovingAverage?", parameter.Name, "null")
                        : (parameter.Type, parameter.Name, at >= 0 ? resolved[at] : null));
                }

                mapped.AddRange(extraAverages.Select(a => (Type: "IMovingAverage?", Name: a, Default: (string?)"null")));
                earlier.Add(mapped);
            }

            var emittedSignatures = new HashSet<string>(StringComparer.Ordinal)
            {
                string.Join(",", currentSignature.Select(p => p.Type))
            };
            // The parameter names behind each emitted signature, so a legacy arity that falls on one can be
            // checked to mean the same thing there.
            var emittedNames = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                [string.Join(",", currentSignature.Select(p => p.Type))] = string.Join(",", currentSignature.Select(p => p.Name))
            };
            foreach (var before in earlier)
            {
                if (before.Any(p => currentSignature.FindIndex(c => c.Name == p.Name) < 0)
                    || !emittedSignatures.Add(string.Join(",", before.Select(p => p.Type))))
                {
                    continue;
                }

                emittedNames[string.Join(",", before.Select(p => p.Type))] = string.Join(",", before.Select(p => p.Name));

                int differs;
                for (differs = 0; differs < before.Count; differs++)
                {
                    if (differs >= currentSignature.Count || currentSignature[differs].Name != before[differs].Name
                        || currentSignature[differs].Type != before[differs].Type)
                    {
                        break;
                    }
                }

                builder.AppendLine("    /// <summary>A signature this type had before, kept for compiled callers.</summary>");
                builder.AppendLine("    [System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]");
                builder.AppendLine("    public " + typeName + "(" + string.Join(", ", before.Select((p, i) =>
                    p.Type + " " + p.Name + (i <= differs || p.Default is null ? string.Empty : " = " + p.Default))) + ")");
                // Every argument, in the current order: naming them would let this overload bind to itself.
                builder.AppendLine("        : this(" + string.Join(", ", currentSignature.Select(c =>
                    before.Exists(p => p.Name == c.Name) ? c.Name : c.Default ?? "default")) + ")");
                builder.AppendLine("    {");
                builder.AppendLine("    }");
                builder.AppendLine();
            }

            // The constructor as it was before inert parameters were dropped, kept so that an existing call
            // fails to compile rather than binding its arguments to the parameters that moved up. It is emitted
            // once per argument count that reaches the first dropped parameter, with no defaults: an old call
            // then matches one exactly and wins over the current constructor, which would need defaults, so
            // it reports the error and the call to write instead of compiling into another indicator. A call
            // that never reached a dropped parameter matches none of them. Binaries compiled against the full
            // signature keep running: it forwards, ignoring what never had an effect.
            var firstInert = options.Parameters.FindIndex(p => p.Inert);
            if (firstInert >= 0)
            {
                var dropped = string.Join(", ", options.Parameters.Where(p => p.Inert).Select(p => p.Name));
                var replacement = string.Join(", ", options.Parameters.Where(p => !p.Inert).Select(p => p.Name));
                var currentTypes = options.Parameters.Select((p, i) => p.Inert ? null : asComponent[i] ? "IMovingAverage?" : p.Type)
                    .Where(t => t is not null).Concat(extraAverages.Select(_ => "IMovingAverage?"));
                // Never a signature a kept constructor above already has.
                var seen = new HashSet<string>(emittedSignatures, StringComparer.Ordinal) { string.Join(",", currentTypes) };
                if (!emittedNames.ContainsKey(string.Join(",", currentTypes)))
                {
                    emittedNames[string.Join(",", currentTypes)] = string.Join(",", options.Parameters
                        .Where(p => !p.Inert).Select(p => p.Name).Concat(extraAverages));
                }

                var lists = new List<List<int>>();
                for (var count = firstInert + 1; count <= options.Parameters.Count; count++)
                {
                    lists.Add(Enumerable.Range(0, count).ToList());
                }

                foreach (var take in lists.Concat(extraAverages.Count > 0
                    ? new[] { Enumerable.Range(0, options.Parameters.Count).Concat(new[] { -1 }).ToList() }
                    : Array.Empty<List<int>>()))
                {
                    var withExtras = take.Contains(-1);
                    var indices = take.Where(i => i >= 0).ToList();
                    var types = indices.Select(i => asComponent[i] ? "IMovingAverage?" : options.Parameters[i].Type)
                        .Concat(withExtras ? extraAverages.Select(_ => "IMovingAverage?") : Enumerable.Empty<string>());
                    if (!seen.Add(string.Join(",", types)))
                    {
                        // Same types as the current constructor or another kept one: C# cannot overload on
                        // names, so an old positional call of this arity binds there. That is only safe if it
                        // names the same parameters in the same places; otherwise an argument meant for a
                        // dropped parameter would silently land on a live one, so the build stops instead.
                        var legacyNames = string.Join(",", indices.Select(i => options.Parameters[i].Name)
                            .Concat(withExtras ? extraAverages : Enumerable.Empty<string>()));
                        if (emittedNames.TryGetValue(string.Join(",", types), out var boundNames)
                            && !string.Equals(boundNames, legacyNames, StringComparison.Ordinal))
                        {
                            throw new InvalidOperationException(typeName + ": an old call (" + legacyNames
                                + ") would bind to the constructor (" + boundNames + "), which reads its arguments "
                                + "as different parameters.");
                        }

                        continue;
                    }

                    var legacy = string.Join(", ", indices.Select(i =>
                            (asComponent[i] ? "IMovingAverage? " : options.Parameters[i].Type + " ") + options.Parameters[i].Name)
                        .Concat(withExtras ? extraAverages.Select(x => "IMovingAverage? " + x) : Enumerable.Empty<string>()));
                    // In the current constructor's order, where the extra averages may sit before trailing knobs.
                    var forwarded = string.Join(", ", currentSignature.Select(c =>
                    {
                        var at = options.Parameters.FindIndex(p => p.Name == c.Name);
                        if (at < 0)
                        {
                            return "(IMovingAverage?)(" + (withExtras ? c.Name : "null") + ")";
                        }

                        return "(" + c.Type + ")(" + (indices.Contains(at) ? c.Name
                            : asComponent[at] ? "null" : resolved[at] ?? "default") + ")";
                    }));
                    builder.AppendLine("    /// <summary>The constructor before " + Escape(dropped) + " was removed.</summary>");
                    builder.AppendLine("    [System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]");
                    builder.AppendLine("    [System.Obsolete(\"" + typeName + ": " + dropped + " had no effect and was removed. Call new "
                        + typeName + "(" + replacement + ") instead, naming the arguments.\", true)]");
                    builder.AppendLine("    public " + typeName + "(" + legacy + ")");
                    builder.AppendLine("        : this(" + forwarded + ")");
                    builder.AppendLine("    {");
                    builder.AppendLine("    }");
                    builder.AppendLine();
                }
            }

            builder.AppendLine("    /// <summary>Creates " + Escape(typeName) + ".</summary>");
            builder.AppendLine("    public " + typeName + "(" + signature + ")"
                + (isMulti ? "\n        : base(" + outputKeys.Count + ")" : string.Empty));
            builder.AppendLine("    {");
            foreach (var parameter in options.Parameters.Where(p => !p.Inert))
            {
                builder.AppendLine("        " + Capitalise(parameter.Name) + " = " + parameter.Name + ";");
            }

            foreach (var extra in extraAverages)
            {
                builder.AppendLine("        " + Capitalise(extra) + " = " + extra + ";");
            }

            if (extraAverages.Count > 0)
            {
                var previous = Capitalise(options.Parameters[Array.FindIndex(asComponent, value => value)].Name);
                foreach (var extra in extraAverages)
                {
                    var current = Capitalise(extra);
                    builder.AppendLine("        if (" + current + " is not null && " + previous + " is null)");
                    builder.AppendLine("            throw new System.ArgumentException(\"Supply the preceding average before " + extra + ".\", nameof(" + extra + "));");
                    previous = current;
                }
            }

            if (componentCount > 0)
            {
                // Explicit rather than a collection expression plus LINQ: generated code with no target type
                // for [a, b] is CS9176, and keeping System.Linq out of the emitted file is one less thing
                // that has to be true of it.
                builder.AppendLine("        var components = new System.Collections.Generic.List<IIndicator>("
                    + (componentCount + extraAverages.Count) + ");");
                for (var i = 0; i < options.Parameters.Count; i++)
                {
                    if (asComponent[i])
                    {
                        var member = Capitalise(options.Parameters[i].Name);
                        builder.AppendLine("        if (" + member + " is not null) components.Add(" + member + ");");
                    }
                }

                foreach (var extra in extraAverages)
                {
                    var member = Capitalise(extra);
                    builder.AppendLine("        if (" + member + " is not null) components.Add(" + member + ");");
                }

                builder.AppendLine("        if (components.Count > 0) Uses(components.ToArray());");
            }

            // Assigned from Outputs rather than deconstructed: the deconstruction overloads stop at five,
            // and generated code gains nothing from the nicer syntax.
            for (var i = 0; i < memberNames.Count; i++)
            {
                builder.AppendLine("        " + memberNames[i] + " = Outputs[" + i + "];");
            }

            builder.AppendLine("    }");

            foreach (var extra in extraAverages)
            {
                builder.AppendLine();
                builder.AppendLine("    /// <summary>The " + Escape(extra)
                    + ", for the next thing this indicator smooths.</summary>");
                builder.AppendLine("    public IMovingAverage? " + Capitalise(extra) + " { get; }");
            }

            for (var i = 0; i < memberNames.Count; i++)
            {
                builder.AppendLine();
                builder.AppendLine("    /// <summary>The " + Escape(outputKeys[i]) + " series.</summary>");
                builder.AppendLine("    public IIndicatorOutput " + memberNames[i] + " { get; }");
            }

            // The batch's key order decides Outputs, and it does not always publish the indicator's own
            // value first, so name the member that stands for the indicator instead of taking Outputs[0].
            if (primarySlot > 0)
            {
                builder.AppendLine();
                builder.AppendLine("    /// <inheritdoc/>");
                builder.AppendLine("    public override IIndicatorOutput PrimaryOutput => " + memberNames[primarySlot] + ";");
            }

            // One enum per indicator rather than one enum for the library. The containing type is what makes
            // a member unique, so names stay short - a flat enum would need 1,482 members prefixed by their
            // indicator, the longest 64 characters, and still could not say which keys belong to which
            // indicator. Each member's value is its slot, so casting to int is the lookup.
            if (memberNames.Count > 0)
            {
                builder.AppendLine();
                builder.AppendLine("    /// <summary>The series " + Escape(typeName) + " publishes.</summary>");
                builder.AppendLine("    public enum Output");
                builder.AppendLine("    {");
                for (var i = 0; i < memberNames.Count; i++)
                {
                    builder.AppendLine("        /// <summary>The " + Escape(outputKeys[i]) + " series.</summary>");
                    builder.AppendLine("        " + memberNames[i] + " = " + i + ",");
                }

                builder.AppendLine("    }");
            }

            for (var i = 0; i < options.Parameters.Count; i++)
            {
                var parameter = options.Parameters[i];
                if (parameter.Inert)
                {
                    continue;
                }

                builder.AppendLine();
                builder.AppendLine("    /// <summary>The " + Escape(parameter.Name) + ".</summary>");
                builder.AppendLine("    public " + (asComponent[i] ? "IMovingAverage?" : parameter.Type)
                    + " " + Capitalise(parameter.Name) + " { get; }");
            }

            // The longest length, not the first one declared. Macd takes fastLength, slowLength and
            // signalLength in that order, so reading the first said 12 where the indicator needs 26 - an
            // understated warm-up publishes numbers before they mean anything.
            // A nullable length left unset is derived by the options type, so its warm-up is read from the
            // resolved options rather than from the null the caller passed.
            var lengthParameters = options.Parameters
                .Where(p => !p.Inert && (p.Type == "int" || p.Type == "int?") && p.Name.IndexOf("ength", StringComparison.Ordinal) >= 0)
                .ToList();
            var lengthParameter = lengthParameters.Count == 0 ? null : lengthParameters[0];
            if (lengthParameter is not null)
            {
                builder.AppendLine();
                builder.AppendLine("    /// <inheritdoc/>");
                string Read(ParameterReading p) => p.Type == "int?"
                    ? "((" + options.Name + ")((IBuiltInIndicator)this).CreateOptions())." + Capitalise(p.Name)
                    : Capitalise(p.Name);
                // Math.Max takes two, so several lengths nest.
                var warmup = Read(lengthParameters[0]);
                for (var i = 1; i < lengthParameters.Count; i++)
                {
                    warmup = "System.Math.Max(" + warmup + ", " + Read(lengthParameters[i]) + ")";
                }

                // A filter whose output feeds back into itself does not reach its input in `length` bars.
                // WarmupBars is what a caller discards and what the builder pulls as history for a live
                // source, so an understated one publishes numbers before they mean anything.
                if (WarmupRule.TryGetValue(target.IndicatorName, out var rule))
                {
                    warmup = rule.Replace("$", warmup);
                }

                // A measured warm-up still holds once the indicator's stage lengths are parameters (#306), but only
                // where it was measured. It is measured at the defaults and at twice them (FixedWarmupDoubled) and
                // carried linearly in the longest stage between and beyond: DMI's 56 at a longest stage of 30 and
                // 60 at 60. A type with no constructor at its defaults (CCTStochRSI takes every length) has no
                // baseline to carry from, so it adds the whole measured figure to its longest stage: more history
                // than it needs, never less.
                if (FixedWarmup.TryGetValue(target.IndicatorName, out var measured))
                {
                    builder.AppendLine("    private int LongestStage => " + warmup + ";");
                    builder.AppendLine();
                    if (currentSignature.TrueForAll(c => c.Default is not null))
                    {
                        if (!FixedWarmupDoubled.TryGetValue(target.IndicatorName, out var doubled))
                        {
                            throw new InvalidOperationException(target.IndicatorName
                                + " has a measured warm-up and stage lengths but no measurement at doubled stages.");
                        }

                        builder.AppendLine("    // The longest stage at the defaults the measured warm-ups were taken at.");
                        builder.AppendLine("    private static readonly int DefaultLongestStage = new " + typeName + "().LongestStage;");
                        warmup = "System.Math.Max(" + warmup + ", (int)System.Math.Ceiling(" + measured + "d + "
                            + (doubled - measured) + "d * (LongestStage - DefaultLongestStage) / System.Math.Max(1, DefaultLongestStage)))";
                    }
                    else
                    {
                        warmup = measured + " + LongestStage";
                    }

                    if (DerivedStageWarmup.TryGetValue(target.IndicatorName, out var derivation))
                    {
                        warmup = derivation.Replace("@", "((" + options.Name + ")((IBuiltInIndicator)this).CreateOptions())")
                            .Replace("#", warmup);
                    }

                    builder.AppendLine();
                    if (derivation is not null && OscillatorWarmup.Contains(target.IndicatorName))
                    {
                        foreach (var line in OscillatorWarmupDoc) builder.AppendLine("    /// " + line);
                    }
                    else
                    {
                        builder.AppendLine("    /// <inheritdoc/>");
                    }
                }

                builder.AppendLine("    public override int WarmupBars => " + warmup + ";");
            }
            else if (DerivedWarmup.TryGetValue(target.IndicatorName, out var derived))
            {
                builder.AppendLine();
                builder.AppendLine("    /// <inheritdoc/>");
                builder.AppendLine("    public override int WarmupBars => " + derived + ";");
            }
            else if (FixedWarmupByType.TryGetValue(typeName, out var bars) || FixedWarmup.TryGetValue(target.IndicatorName, out bars))
            {
                builder.AppendLine();
                builder.AppendLine("    /// <inheritdoc/>");
                builder.AppendLine("    public override int WarmupBars => " + bars + ";");
            }

            builder.AppendLine();
            if (isAverage)
            {
                builder.AppendLine();
                builder.AppendLine("    MovingAvgType IBuiltInMovingAverage.AvgType => MovingAvgType."
                    + averageName + ";");
            }

            builder.AppendLine();
            builder.AppendLine("    IndicatorName IBuiltInIndicator.BatchName => IndicatorName."
                + target.IndicatorName + ";");
            builder.AppendLine();
            builder.AppendLine("    IndicatorOutput? IBuiltInIndicator.BatchOutput => "
                + (target.OutputKey is null ? "null"
                    : "IndicatorOutput." + IndicatorOutputMapGenerator.MemberName(target.OutputKey)) + ";");
            builder.AppendLine();
            // An inert option still gets the value its own default names, so a dead MaType is not left as
            // whichever enum member happens to be zero.
            var arguments = string.Join(", ", options.Parameters.Select((p, i) => p.Inert ? resolved[i] ?? "default"
                : asComponent[i]
                ? Capitalise(p.Name) + " is IBuiltInMovingAverage __" + p.Name + " ? __" + p.Name
                    + ".AvgType : " + resolved[i]
                : Capitalise(p.Name)));

            builder.AppendLine("    IIndicatorSpecOptions IBuiltInIndicator.CreateOptions() => new "
                + options.Name + "(" + arguments + ");");
            builder.AppendLine("}");
            emitted++;
            if (isMulti)
            {
                multi++;
            }
        }

        if (emitted == 0)
        {
            return;
        }

        builder.AppendLine();
        builder.AppendLine("// emitted=" + emitted + " multiOutput=" + multi + " nameCollisions=" + collided);
        builder.AppendLine("internal static class GeneratedExpandedPrimary");
        builder.AppendLine("{");
        builder.AppendLine("    internal static IndicatorOutput? KeyFor(System.Type optionsType) =>");
        foreach (var binding in primaryBindings) builder.AppendLine(binding);
        builder.AppendLine("        null;");
        builder.AppendLine("}");

        context.AddSource("Indicators.g.cs", SourceText.From(builder.ToString(), Encoding.UTF8));
    }

    /// <summary>
    /// The default for each parameter: the batch method''s, then the options type''s own, then none.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The batch method is preferred because its default is what a v1 caller has always got, so the typed
    /// surface agrees with the library rather than with a number the options type happened to repeat.
    /// </para>
    /// <para>
    /// C# requires optional parameters to be last, so a default on an earlier parameter is dropped when any
    /// later one has none. Emitting them unconditionally is a compile error in the generated file, which is
    /// a bad place to discover it.
    /// </para>
    /// </remarks>
    private static string?[] ResolveDefaults(
        List<ParameterReading> parameters,
        ArmTargetReading target,
        Dictionary<string, string>? batchDefaults)
    {
        var resolved = new string?[parameters.Count];

        for (var i = 0; i < parameters.Count; i++)
        {
            var parameter = parameters[i];
            string? value = null;

            // An options parameter that is nullable and defaults to null means "derive it": unset, the options
            // type computes the value from its other parameters. The batch's default would always set it.
            var derived = parameter.Type.EndsWith("?", StringComparison.Ordinal) && parameter.Default == "null";

            if (batchDefaults is not null && !derived)
            {
                var batchName = parameter.Name;
                foreach (var rename in target.Renames)
                {
                    if (string.Equals(rename.Property, parameter.Name, StringComparison.OrdinalIgnoreCase))
                    {
                        batchName = rename.Parameter;
                        break;
                    }
                }

                batchDefaults.TryGetValue(batchName, out value);
            }

            // A batch method often declares int? length = null where the options type takes a plain int.
            // Copying that across is CS1750 in the generated file, so the null is simply not a default here.
            if (value == "null" && !parameter.Type.EndsWith("?", StringComparison.Ordinal))
            {
                value = null;
            }

            resolved[i] = value ?? parameter.Default;
        }

        // Keep only the trailing run.
        var cutoff = parameters.Count;
        while (cutoff > 0 && resolved[cutoff - 1] is not null)
        {
            cutoff--;
        }

        for (var i = 0; i < cutoff; i++)
        {
            resolved[i] = null;
        }

        return resolved;
    }

    private static string CategoryInterface(string category) => category switch
    {
        "Trend" => "ITrendIndicator",
        "Momentum" => "IMomentumIndicator",
        "Volatility" => "IVolatilityIndicator",
        "Volume" => "IVolumeIndicator",
        "Cycle" => "ICycleIndicator",
        "SupportAndResistance" => "ISupportAndResistanceIndicator",
        _ => "IIndicator"
    };

    /// <summary>Turns a published output key into a member name.</summary>
    private static string Identifier(string key)
    {
        var builder = new StringBuilder(key.Length);
        foreach (var character in key)
        {
            if (char.IsLetterOrDigit(character) || character == '_')
            {
                builder.Append(character);
            }
        }

        var text = builder.ToString();
        if (text.Length == 0 || char.IsDigit(text[0]))
        {
            text = "Output" + text;
        }

        return Capitalise(text);
    }

    private static string Capitalise(string name) =>
        name.Length == 0 ? name : char.ToUpperInvariant(name[0]) + name.Substring(1);

    private static string Escape(string text) =>
        text.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;");

    private sealed class OptionsReading
    {
        public OptionsReading(string name, List<ParameterReading> parameters, List<List<ParameterReading>> compatible)
        {
            Name = name;
            Parameters = parameters;
            Compatible = compatible;
        }

        public string Name { get; }

        public List<ParameterReading> Parameters { get; }

        /// <summary>Signatures the options type keeps for compiled callers.</summary>
        public List<List<ParameterReading>> Compatible { get; }
    }

    private sealed class ParameterReading
    {
        public ParameterReading(string type, string name, string? defaultValue, bool inert = false)
        {
            Type = type;
            Name = name;
            Default = defaultValue;
            Inert = inert;
        }

        /// <summary>The options take it, but the calculation never reads it.</summary>
        public bool Inert { get; }

        public string Type { get; }

        public string Name { get; }

        public string? Default { get; }
    }

    private sealed class ArmTargetReading
    {
        public ArmTargetReading(string optionsType, string indicatorName, string? outputKey,
            ImmutableArray<(string Property, string Parameter)> renames)
        {
            OptionsType = optionsType;
            IndicatorName = indicatorName;
            OutputKey = outputKey;
            Renames = renames;
        }

        public ImmutableArray<(string Property, string Parameter)> Renames { get; }

        public string OptionsType { get; }

        public string IndicatorName { get; }

        public string? OutputKey { get; }
    }

    private sealed class BatchReading
    {
        public BatchReading(string methodName, ImmutableArray<(string Name, string Default)> defaults)
        {
            MethodName = methodName;
            Defaults = defaults;
        }

        public string MethodName { get; }

        public ImmutableArray<(string Name, string Default)> Defaults { get; }
    }

    private sealed class CategoryReading
    {
        public CategoryReading(string indicatorName, string category)
        {
            IndicatorName = indicatorName;
            Category = category;
        }

        public string IndicatorName { get; }

        public string Category { get; }
    }
}
