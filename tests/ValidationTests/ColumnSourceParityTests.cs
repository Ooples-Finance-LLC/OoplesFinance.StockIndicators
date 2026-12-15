using FluentAssertions;
using OoplesFinance.StockIndicators.Builder;
using OoplesFinance.StockIndicators.Indicators;
using OoplesFinance.StockIndicators.Models;

namespace OoplesFinance.StockIndicators.Tests.Unit.ValidationTests;

/// <summary>
/// <see cref="Indicators.Bars.FromColumns"/> must compute exactly what <see cref="Indicators.Bars.From(IEnumerable{Bar})"/>
/// computes.
///
/// <para><b>Why bit for bit and not within a tolerance.</b> FromColumns exists to skip the copy From
/// makes, not to take a different route through the arithmetic. Two entry points that agree closely are two
/// engines, and the difference surfaces as a number a caller cannot reconcile with the documentation, on
/// whichever overload they did not test with. A tolerance here would hide exactly the class of mistake this
/// change can introduce - reading a stale view, an off-by-one slice, a column materialised from the wrong
/// source - because all of those produce values that are close on a random walk.</para>
///
/// <para><b>Why every typed indicator.</b> The seven benchmarked indicators are the ones that motivated the
/// change, so they are the ones least likely to be wrong. The risk lives in the 800 that were never looked at,
/// particularly the ones reading columns other than the close.</para>
/// </summary>
public sealed class ColumnSourceParityTests
{
    private const int BarCount = 300;

    [Fact]
    public async Task EveryTypedIndicatorAgreesBetweenTheTwoBatchSources()
    {
        var bars = Bars(BarCount);
        var names = TypedDefaults.PrimaryTypes.Keys.OrderBy(name => name.ToString(), StringComparer.Ordinal).ToList();
        names.Should().NotBeEmpty("the typed indicators are what this sweep covers");

        var disagreed = new List<string>();
        var reached = 0;

        foreach (var name in names)
        {
            var fromBatch = await TryCompute(name, bars.FromBars);
            var fromColumns = await TryCompute(name, bars.FromColumns);

            if (fromBatch.Failed || fromColumns.Failed)
            {
                // An indicator that rejects this fixture must reject it identically through both sources.
                if (fromBatch.Failed != fromColumns.Failed)
                {
                    disagreed.Add(name + ": one source threw and the other did not");
                }

                continue;
            }

            reached++;

            if (fromBatch.Values.Length != fromColumns.Values.Length)
            {
                disagreed.Add(name + ": " + fromBatch.Values.Length + " values against "
                    + fromColumns.Values.Length);
                continue;
            }

            for (var i = 0; i < fromBatch.Values.Length; i++)
            {
                // The bits, not the value: double.Equals calls +0 and -0 the same number, and a column
                // path that turned one into the other would slip past a test whose whole job is to say the
                // two paths compute the same thing.
                if (BitConverter.DoubleToInt64Bits(fromBatch.Values[i])
                    != BitConverter.DoubleToInt64Bits(fromColumns.Values[i]))
                {
                    disagreed.Add(name + "[" + i + "]: " + fromBatch.Values[i].ToString("R") + " against "
                        + fromColumns.Values[i].ToString("R"));
                    break;
                }
            }
        }

        // A sweep that reached nothing passes silently, which is the failure mode this guards against: the
        // typed indicators are generated, so a change to their shape can empty this test without emptying its
        // assertion.
        reached.Should().BeGreaterThan(400, "the sweep must actually compute indicators, not just skip them");
        disagreed.Should().BeEmpty();
    }
    [Fact]
    public async Task TheMultiOutputIndicatorsAgreeOnEveryPublishedSeries()
    {
        var bars = Bars(BarCount);
        var bands = new BollingerBands(20, 2);
        var macd = new Macd(12, 26, 9);
        var stochastic = new Stochastic(14, 3);
        var atr = new Atr(14);

        await AssertAgrees(bars, bands, bands.Upper);
        await AssertAgrees(bars, bands, bands.Middle);
        await AssertAgrees(bars, bands, bands.Lower);
        await AssertAgrees(bars, macd, macd.Value);
        await AssertAgrees(bars, macd, macd.Signal);
        await AssertAgrees(bars, macd, macd.Histogram);
        await AssertAgrees(bars, stochastic, stochastic.Value);
        await AssertAgrees(bars, stochastic, stochastic.FastD);
        await AssertAgrees(bars, atr, TypedDefaults.Primary(atr));
    }

    /// <summary>
    /// The adopted columns must still answer as lists, because the v1 surface and anything a caller wrote
    /// against it reads them that way. A column is built on first touch and only the column touched.
    /// </summary>
    [Fact]
    public void AnAdoptedColumnStillAnswersAsAList()
    {
        var bars = Bars(BarCount);
        var data = StockData.FromColumnViews(
            bars.Opens, bars.Highs, bars.Lows, bars.Closes, bars.Volumes, bars.Dates);


        data.Count.Should().Be(BarCount);
        data.ClosePrices.Should().Equal(bars.Closes);
        data.HighPrices.Should().Equal(bars.Highs);
        data.LowPrices.Should().Equal(bars.Lows);
        data.OpenPrices.Should().Equal(bars.Opens);
        data.Volumes.Should().Equal(bars.Volumes);
        data.Dates.Should().Equal(bars.Dates);
        data.InputValues.Should().Equal(bars.Closes);
    }

    [Fact]
    public void ColumnsOfUnequalLengthAreRejectedWhereTheMistakeWasMade()
    {
        var bars = Bars(BarCount);

        var act = () => StockData.FromColumnViews(
            bars.Opens, bars.Highs, bars.Lows, bars.Closes.AsMemory(0, BarCount - 1), bars.Volumes, bars.Dates);

        act.Should().Throw<ArgumentException>()
            .WithMessage("*same length*", "a slicing mistake must be reported here, not become a count of 0");
    }
    private static async Task AssertAgrees(BarSet bars, IIndicator indicator, IIndicatorOutput output)
    {
        var fromBatch = await Compute(bars.FromBars(), indicator, output);
        var fromColumns = await Compute(bars.FromColumns(), indicator, output);

        fromColumns.Should().Equal(fromBatch);
    }

    private static async Task<double[]> Compute(IBarSource source, IIndicator indicator, IIndicatorOutput output)
    {
        using var run = await new StockIndicatorBuilder().ConfigureSource(source).ConfigureIndicators(indicator)
            .BuildAsync();
        return run[output].ToArray();
    }

    private static async Task<Computation> TryCompute(IndicatorName name, Func<IBarSource> source)
    {
        try
        {
            var values = await TypedDefaults.RunDefaultAsync(name, source());
            return values is null ? new Computation([], true) : new Computation(values, false);
        }
        catch (Exception)
        {
            // Some indicators reject a 300-bar fixture or need a longer history. What matters here is only
            // that both sources behave the same way, which the caller checks.
            return new Computation([], true);
        }
    }

    private readonly record struct Computation(double[] Values, bool Failed);

    private static BarSet Bars(int count)
    {
        // Seeded, so a disagreement is reproducible bar for bar rather than a number someone has to chase.
        var random = new Random(7);
        var opens = new double[count];
        var highs = new double[count];
        var lows = new double[count];
        var closes = new double[count];
        var volumes = new double[count];
        var dates = new DateTime[count];
        var start = new DateTime(2021, 3, 1, 0, 0, 0, DateTimeKind.Utc);
        var lastClose = 50d;

        for (var i = 0; i < count; i++)
        {
            var open = lastClose + ((random.NextDouble() - 0.5) * 0.4);
            var close = Math.Max(1, open + ((random.NextDouble() - 0.5) * 1.6));
            opens[i] = open;
            highs[i] = Math.Max(open, close) + random.NextDouble();
            lows[i] = Math.Max(0.01, Math.Min(open, close) - random.NextDouble());
            closes[i] = close;
            volumes[i] = random.Next(1000, 400000);
            dates[i] = start.AddMinutes(i);
            lastClose = close;
        }

        return new BarSet(opens, highs, lows, closes, volumes, dates);
    }

    private sealed record BarSet(
        double[] Opens,
        double[] Highs,
        double[] Lows,
        double[] Closes,
        double[] Volumes,
        DateTime[] Dates)
    {
        /// <summary>The bars one at a time, as an enumerable source reads them.</summary>
        public IBarSource FromBars() => Indicators.Bars.From(Enumerable.Range(0, Closes.Length)
            .Select(i => new Bar(Dates[i], Opens[i], Highs[i], Lows[i], Closes[i], Volumes[i])).ToArray());

        /// <summary>A fresh copy of the columns per arm, so neither arm can see what the other did.</summary>
        public IBarSource FromColumns() => Indicators.Bars.FromColumns(
            [.. Opens], [.. Highs], [.. Lows], [.. Closes], [.. Volumes], [.. Dates]);
    }
}