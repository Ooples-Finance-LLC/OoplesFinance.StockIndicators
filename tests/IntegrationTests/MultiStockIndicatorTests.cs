namespace OoplesFinance.StockIndicators.Tests.Unit.IntegrationTests;

using System.Runtime.CompilerServices;
using FluentAssertions;
using OoplesFinance.StockIndicators.Builder;
using OoplesFinance.StockIndicators.Indicators;
using OoplesFinance.StockIndicators.Models;
using OoplesFinance.StockIndicators.Streaming;

/// <summary>
/// Integration tests for multi-stock comparison indicators.
/// These indicators compare a stock against a market benchmark (e.g., S&P 500), read as a second named source.
/// </summary>
public sealed class MultiStockIndicatorTests : GlobalTestData
{
    private Bar[] CreateMarketData(int count)
    {
        // Create market data (simulating S&P 500)
        var bars = new Bar[count];
        var basePrice = 4500.0; // Typical S&P 500 level

        for (var i = 0; i < count; i++)
        {
            // These are paired historical observations, not today's unrelated benchmark dates.
            var date = StockTestData[i].Date;
            var change = (i % 2 == 0 ? 1 : -1) * (i % 10 + 1);
            var price = basePrice + change;
            bars[i] = new Bar(date, price - 5, price + 10, price - 10, price, 1_000_000_000 + i * 10_000_000);
        }

        return bars;
    }

    private static IBarSource StockSource() => TypedDefaults.BarsOf(StockTestData);

    private StockIndicatorBuilder Builder(string marketName) => new StockIndicatorBuilder().ConfigureSource(StockSource())
        .AddDataSource(marketName, Bars.From(CreateMarketData(StockTestData.Count)));

    [Fact]
    public async Task RSMKIndicator_ShouldComputeValidValues()
    {
        // Arrange
        var rsmk = new Rsmk("market", 90, 3);

        // Act
        using var run = await Builder("market").ConfigureIndicators(rsmk).BuildAsync();

        // Assert
        var series = run[rsmk].ToArray();

        series.Length.Should().BeGreaterThan(0, "RSMK should produce output values");

        // After warmup, values should be valid (not NaN)
        var nonNanCount = series.Count(v => !double.IsNaN(v));
        nonNanCount.Should().BeGreaterThan(0, "RSMK should have valid non-NaN values");
    }

    [Fact]
    public async Task ComparePriceMomentumOscillator_ShouldComputeValidValues()
    {
        // Arrange
        var cpmo = new ComparePriceMomentumOscillator("spy", 20, 35);

        // Act
        using var run = await Builder("spy").ConfigureIndicators(cpmo).BuildAsync();

        // Assert
        var series = run[cpmo].ToArray();

        series.Length.Should().BeGreaterThan(0);
        var nonNanCount = series.Count(v => !double.IsNaN(v));
        nonNanCount.Should().BeGreaterThan(0, "CPMO should have valid non-NaN values");
    }

    [Fact]
    public async Task KaufmanStressIndicator_ShouldComputeValidValues()
    {
        var stress = new KaufmanStress("market", 60);

        using var run = await Builder("market").ConfigureIndicators(stress).BuildAsync();

        run[stress].ToArray().Length.Should().BeGreaterThan(0);
    }

    [Fact]
    public async Task RelativeNormalizedVolatility_ShouldComputeValidValues()
    {
        var rnv = new RelativeNormalizedVolatility("benchmark", 14);

        using var run = await Builder("benchmark").ConfigureIndicators(rnv).BuildAsync();

        run[rnv].ToArray().Length.Should().BeGreaterThan(0);
    }

    [Fact]
    public async Task RelativeStrength3DIndicator_ShouldComputeValidValues()
    {
        var rs3d = new RelativeStrength3D("market", 4, 7, 10, 15, 30);

        using var run = await Builder("market").ConfigureIndicators(rs3d).BuildAsync();

        run[rs3d].ToArray().Length.Should().BeGreaterThan(0);
    }

    [Fact]
    public async Task SectorRotationModel_ShouldComputeValidValues()
    {
        var srm = new SectorRotationModel("market", 25, 75);

        using var run = await Builder("market").ConfigureIndicators(srm).BuildAsync();

        run[srm.Value].ToArray().Length.Should().BeGreaterThan(0);
    }

    [Fact]
    public async Task MultipleMultiStockIndicators_ShouldWorkTogether()
    {
        // Arrange
        var rsmk = new Rsmk("market");
        var cpmo = new ComparePriceMomentumOscillator("market");
        var srm = new SectorRotationModel("market");

        // Act
        using var run = await Builder("market").ConfigureIndicators(rsmk, cpmo, srm).BuildAsync();

        // Assert - all three indicators should produce output
        run[rsmk].ToArray().Length.Should().BeGreaterThan(0);
        run[cpmo].ToArray().Length.Should().BeGreaterThan(0);
        run[srm.Value].ToArray().Length.Should().BeGreaterThan(0);
    }

    [Fact]
    public async Task MissingDataSource_ShouldThrowClearError()
    {
        // Arrange - NOT adding the market data source
        var builder = new StockIndicatorBuilder().ConfigureSource(StockSource())
            .ConfigureIndicators(new Rsmk("nonexistent"));

        // Act & Assert
        var action = () => builder.BuildAsync();

        await action.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*not found*");
    }

    [Fact]
    public async Task DataSourceNames_ShouldBeCaseInsensitive()
    {
        // Arrange - uppercase registration, lowercase reference
        var rsmk = new Rsmk("market");

        // Act
        using var run = await Builder("MARKET").ConfigureIndicators(rsmk).BuildAsync();

        // Assert
        run[rsmk].ToArray().Length.Should().BeGreaterThan(0);
    }

    [Fact]
    public async Task StrictAlignmentRefusesABarTheSecondSourceDoesNotShare()
    {
        var times = Days(4);
        var market = Bars.From(new[] { Day(times[0], 10), Day(times[1], 11), Day(times[3], 13) });
        var builder = new StockIndicatorBuilder().ConfigureSource(Bars.From(times.Select((t, i) => Day(t, 100 + i))))
            .AddDataSource("market", market).ConfigureIndicators(new RelativeNormalizedVolatility("market", 2));

        var action = () => builder.BuildAsync();

        (await action.Should().ThrowAsync<ArgumentException>()).Which.Message.Should().Contain(times[2].ToString("O"),
            "the refusal names the bar that has nothing to pair with");
    }

    [Fact]
    public async Task LastKnownAlignmentPairsABarWithTheLatestEarlierSecondSourceBar()
    {
        var times = Days(4);
        var primary = times.Select((t, i) => Day(t, 100 + i)).ToArray();
        var gapped = new[] { Day(times[0], 10), Day(times[1], 11), Day(times[3], 13) };
        var lastKnown = new RelativeNormalizedVolatility("market", 2, alignment: SeriesAlignmentPolicy.LastKnown);

        using var run = await new StockIndicatorBuilder().ConfigureSource(Bars.From(primary))
            .AddDataSource("market", Bars.From(gapped)).ConfigureIndicators(lastKnown).BuildAsync();

        var actual = run[lastKnown].ToArray();
        actual.Should().HaveCount(primary.Length, "one value per bar of the run's own source");
        actual.Should().OnlyContain(value => double.IsFinite(value));
    }

    [Fact]
    public async Task LastKnownAndStrictAgreeWhereEveryTimestampIsShared()
    {
        var times = Days(6);
        var primary = times.Select((t, i) => Day(t, 100 + i * (i % 2 == 0 ? 1 : -1))).ToArray();
        var market = times.Select((t, i) => Day(t, 10 + i)).ToArray();
        var lastKnown = new RelativeNormalizedVolatility("market", 2, alignment: SeriesAlignmentPolicy.LastKnown);
        var strict = new RelativeNormalizedVolatility("market", 2);

        using var run = await new StockIndicatorBuilder().ConfigureSource(Bars.From(primary))
            .AddDataSource("market", Bars.From(market)).ConfigureIndicators(lastKnown, strict).BuildAsync();

        run[lastKnown].ToArray().Select(BitConverter.DoubleToInt64Bits).Should().Equal(
            run[strict].ToArray().Select(BitConverter.DoubleToInt64Bits));
    }

    [Fact]
    public async Task MaximumAgeRefusesASecondSourceBarThatIsTooOld()
    {
        var times = Days(4);
        var primary = times.Select((t, i) => Day(t, 100 + i)).ToArray();
        var gapped = new[] { Day(times[0], 10), Day(times[1], 11), Day(times[3], 13) };
        StockIndicatorBuilder Build(TimeSpan age) => new StockIndicatorBuilder().ConfigureSource(Bars.From(primary))
            .AddDataSource("market", Bars.From(gapped)).ConfigureIndicators(new RelativeNormalizedVolatility(
                "market", 2, alignment: SeriesAlignmentPolicy.LastKnown, maximumSecondSourceAge: age));

        using var withinAge = await Build(TimeSpan.FromDays(1)).BuildAsync();
        withinAge.BarCount.Should().Be(primary.Length);

        var tooOld = () => Build(TimeSpan.FromHours(12)).BuildAsync();
        (await tooOld.Should().ThrowAsync<ArgumentException>()).Which.Message.Should().Contain(times[2].ToString("O"));
    }

    [Fact]
    public async Task ALiveSecondSourceIsNotSupported()
    {
        var builder = new StockIndicatorBuilder().ConfigureSource(StockSource())
            .AddDataSource("market", new LiveSource()).ConfigureIndicators(new Rsmk("market"));

        var action = () => builder.BuildAsync();

        await action.Should().ThrowAsync<NotSupportedException>();
    }

    [Fact]
    public async Task ASecondSourceNestedUnderAnotherIndicatorIsRegisteredForValidation()
    {
        // Only the root used to be checked for a second source, so the builder refused the nested Rsmk's
        // unregistered "bench" and validation reported an execution failure for a valid graph.
        var report = await OoplesFinance.StockIndicators.Validation.IndicatorValidation.ValidateAsync(
            new OoplesFinance.StockIndicators.Validation.IndicatorValidationCase(typeof(Sma), "Sma over a nested Rsmk",
                () => new Sma(2).Of(new Rsmk("bench"))),
            OoplesFinance.StockIndicators.Validation.IndicatorValidationOptions.Smoke());
        // Every scenario now executes: the only execution failures left are the scenarios outside Rsmk's positive-price
        // domain. (Sma's close-price reference does not describe Sma over another indicator; that applies to any
        // Of() graph and is not what this checks.)
        var executionFailures = report.Failures.Where(f => f.Rule == "Execution").ToArray();
        executionFailures.Should().NotBeEmpty().And.OnlyContain(f => f.Message.Contains("must be strictly positive"),
            "no scenario may fail on an unregistered second source");
        report.Failures.Should().NotContain(f => f.Message.Contains("bench"));
    }

    [Fact]
    public async Task EverySecondSourceIndicatorPassesTheSharedValidationAgainstItsIndependentFormula()
    {
        var cases = OoplesFinance.StockIndicators.Validation.IndicatorValidationDiscovery
            .Discover(new[] { typeof(IIndicator).Assembly })
            .Where(c => typeof(SecondSourceIndicatorBase).IsAssignableFrom(c.IndicatorType)).ToArray();

        cases.Select(c => c.IndicatorType).Distinct().Should().BeEquivalentTo(new[]
        {
            typeof(Rsmk), typeof(ComparePriceMomentumOscillator), typeof(KaufmanStress),
            typeof(RelativeNormalizedVolatility), typeof(RelativeStrength3D), typeof(SectorRotationModel),
        });
        foreach (var testCase in cases)
        {
            var coverage = OoplesFinance.StockIndicators.Validation.IndicatorFormulaCoverage.Inspect(testCase);
            coverage.MissingOutputSlots.Should().BeEmpty(testCase.ToString());
            var report = await OoplesFinance.StockIndicators.Validation.IndicatorValidation.ValidateAsync(testCase,
                new() { RequireFormulaReference = true });
            report.ThrowIfInvalid();
            foreach (var fixture in OoplesFinance.StockIndicators.Validation.IndicatorAdversarialCases.Generate(2, 244))
                Assert.Single(report.FixtureEvidence, f => f.Name == fixture.Name && f.Passed && f.Completed);
        }
    }

    [Fact]
    public async Task KaufmanStressPlacesPricesInARangeBeyondBinary64()
    {
        // The range runs from -max to max, so the closes -max, max and 0 sit at 0, 1 and 1/2; the flat market sits at 1/2.
        // The differences are -1/2, 1/2 and 0. Over two bars they are alone (50), highest (100) and lowest (0).
        var times = Days(3);
        var closes = new[] { -double.MaxValue, double.MaxValue, 0 };
        var primary = times.Select((t, i) => new Bar(t, 0, double.MaxValue, -double.MaxValue, closes[i], 1)).ToArray();
        var market = times.Select(t => new Bar(t, 50, 50, 50, 50, 1)).ToArray();
        var stress = new KaufmanStress("market", 2);

        using var run = await new StockIndicatorBuilder().ConfigureSource(Bars.From(primary))
            .AddDataSource("market", Bars.From(market)).ConfigureIndicators(stress).BuildAsync();

        Assert.Equal(new[] { 50d, 100, 0 }, run[stress].ToArray());
        Assert.Equal(new[] { 50d, 100, 0 }, Stock(primary).CalculateKaufmanStressIndicator(Stock(market), 2).CustomValuesList);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(14)]
    [InlineData(60)]
    public async Task KaufmanStressKeepsEveryBitOnOrdinaryPrices(int length)
    {
        var times = Days(200);
        Bar[] Wave(double level, double speed) => times.Select((t, i) =>
        {
            var close = level + Math.Sin(i * speed) * level * .12 + i * .01;
            return new Bar(t, close - .3, close + 2 + i % 3, close - 3 + i % 2, close, 1000);
        }).ToArray();
        var primary = Wave(100, .37); var market = Wave(4500, .19);
        var stress = new KaufmanStress("market", length);
        var preserved = Stock(primary);
        OoplesFinance.StockIndicators.CompetitorBenchmarks.PreservedKaufmanStressBatch.Run(preserved, Stock(market), length);

        using var run = await new StockIndicatorBuilder().ConfigureSource(Bars.From(primary))
            .AddDataSource("market", Bars.From(market)).ConfigureIndicators(stress).BuildAsync();

        Assert.Equal(preserved.CustomValuesList.Select(BitConverter.DoubleToInt64Bits),
            run[stress].ToArray().Select(BitConverter.DoubleToInt64Bits));
    }

    [Fact]
    public async Task AnUnrepresentableSecondSourceOutputNamesTheConfiguredIndicator()
    {
        var times = Days(2);
        var primary = new[] { double.Epsilon, double.MaxValue }.Select((v, i) => new Bar(times[i], v, v, v, v, 1)).ToArray();
        var market = times.Select(t => new Bar(t, 1, 1, 1, 1, 1)).ToArray();
        var oscillator = new ComparePriceMomentumOscillator("market", 2, 2);

        var error = await Assert.ThrowsAsync<OoplesFinance.StockIndicators.Validation.IndicatorOutputException>(async () =>
        {
            using var run = await new StockIndicatorBuilder().ConfigureSource(Bars.From(primary))
                .AddDataSource("market", Bars.From(market)).ConfigureIndicators(oscillator).BuildAsync();
            _ = run[oscillator].ToArray();
        });

        Assert.Equal(typeof(ComparePriceMomentumOscillator), error.IndicatorType);
        Assert.Equal(1, error.BarIndex); Assert.Equal(0, error.OutputSlot); Assert.Equal(double.PositiveInfinity, error.Value);
    }

    private static StockData Stock(Bar[] bars) => new(bars.Select(b => b.Open), bars.Select(b => b.High), bars.Select(b => b.Low),
        bars.Select(b => b.Close), bars.Select(b => b.Volume), bars.Select(b => b.Time));

    [Theory]
    [InlineData("PRIMARY")]
    [InlineData("primary")]
    public async Task ASecondSourceNamedLikeTheInternalPrimaryKeyIsStillPairedWithTheRun(string name)
    {
        var times = Days(6);
        var primary = times.Select((t, i) => Day(t, 100 + i * (i % 2 == 0 ? 1 : -1))).ToArray();
        var market = times.Select((t, i) => Day(t, 10 + i)).ToArray();
        var named = new RelativeNormalizedVolatility(name, 2);
        var plain = new RelativeNormalizedVolatility("market", 2);

        using var run = await new StockIndicatorBuilder().ConfigureSource(Bars.From(primary))
            .AddDataSource(name, Bars.From(market)).AddDataSource("market", Bars.From(market))
            .ConfigureIndicators(named, plain).BuildAsync();

        run[named].ToArray().Select(BitConverter.DoubleToInt64Bits).Should().Equal(
            run[plain].ToArray().Select(BitConverter.DoubleToInt64Bits));
    }

    [Fact]
    public async Task ASecondSourceIndicatorReadByAnotherIndicatorStillReadsItsSecondSource()
    {
        var times = Days(12);
        var primary = times.Select((t, i) => Day(t, 100 + i * (i % 3 == 0 ? 2 : -1))).ToArray();
        var market = times.Select((t, i) => Day(t, 10 + (i % 4))).ToArray();
        var alone = new RelativeNormalizedVolatility("market", 2);
        var inner = new RelativeNormalizedVolatility("market", 2);
        var smoothed = new Sma(3).Of(inner);

        using var expected = await new StockIndicatorBuilder().ConfigureSource(Bars.From(primary))
            .AddDataSource("market", Bars.From(market)).ConfigureIndicators(alone).BuildAsync();
        using var run = await new StockIndicatorBuilder().ConfigureSource(Bars.From(primary))
            .AddDataSource("market", Bars.From(market)).ConfigureIndicators(smoothed).BuildAsync();

        var rnv = expected[alone].ToArray();
        var actual = run[smoothed].ToArray();
        actual.Should().HaveCount(rnv.Length);
        for (var i = 2; i < actual.Length; i++)
            actual[i].Should().BeApproximately((rnv[i - 2] + rnv[i - 1] + rnv[i]) / 3, 1e-12);
    }

    [Fact]
    public async Task AnIndicatorThatOnlyClaimsASecondSourceIsRefusedByName()
    {
        var builder = new StockIndicatorBuilder().ConfigureSource(StockSource())
            .AddDataSource("market", Bars.From(CreateMarketData(StockTestData.Count)))
            .ConfigureIndicators(new ClaimsSecondSource());

        var action = () => builder.BuildAsync();

        (await action.Should().ThrowAsync<NotSupportedException>()).WithMessage("*ClaimsSecondSource*");
    }

    [Fact]
    public void AMaximumAgeIsRefusedUnderStrictAlignmentWhereItCannotApply()
    {
        var action = () => new Rsmk("market", maximumSecondSourceAge: TimeSpan.FromDays(1));

        action.Should().Throw<ArgumentException>().WithParameterName("maximumSecondSourceAge");
    }

    [Fact]
    public void AnUndefinedAverageIsRefusedWhenTheIndicatorIsCreated()
    {
        var action = () => new SectorRotationModel("market", maType: (MovingAvgType)(-1));

        action.Should().Throw<ArgumentOutOfRangeException>().WithParameterName("maType");
    }

    private sealed class ClaimsSecondSource : ISecondSourceIndicator
    {
        public ClaimsSecondSource() => Outputs = new IIndicatorOutput[0];

        public string SecondSource => "market";

        public SeriesAlignmentPolicy Alignment => SeriesAlignmentPolicy.Strict;

        public TimeSpan? MaximumSecondSourceAge => null;

        public IIndicator? Source => null;

        public IReadOnlyList<IIndicatorOutput> Outputs { get; }

        public IReadOnlyList<IIndicator> Components => Array.Empty<IIndicator>();

        public int WarmupBars => 0;
    }

    private static DateTime[] Days(int count) =>
        Enumerable.Range(0, count).Select(i => new DateTime(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddDays(i)).ToArray();

    private static Bar Day(DateTime time, double close) => new(time, close, close + 1, close - 1, close, 1000);

    private sealed class LiveSource : IBarSource
    {
        public bool IsFinite => false;

        public async IAsyncEnumerable<Bar> ReadAsync([EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            await Task.CompletedTask;
            yield break;
        }

        public async IAsyncEnumerable<Bar> ReadWarmupAsync([EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            await Task.CompletedTask;
            yield break;
        }
    }
}
