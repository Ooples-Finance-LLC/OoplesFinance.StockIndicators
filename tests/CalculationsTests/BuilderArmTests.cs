using System.Reflection;
using FluentAssertions.Execution;
using OoplesFinance.StockIndicators.Builder;
using OoplesFinance.StockIndicators.Builder.Compute;
using OoplesFinance.StockIndicators.Builder.Specs;
using static OoplesFinance.StockIndicators.Tests.Unit.StreamingTests.IndicatorRunner;

namespace OoplesFinance.StockIndicators.Tests.Unit.CalculationsTests;

/// <summary>
/// Every typed Builder spec computes the batch indicator it stands for.
/// </summary>
/// <remarks>
/// <para>
/// A typed spec (<c>RsiSpecOptions</c> and the 843 others) used to run a fast arm of its own, written apart
/// from the batch indicator and never compared with it. Of the arms that could be compared, over half
/// disagreed: RSI, ATR, ADX and the stochastic among them, by a warmup convention, a different formula, or by
/// computing another indicator altogether. The Builder now serves an arm only when it is in
/// <see cref="BuilderVerifiedArms"/>, and computes every other typed spec with its batch indicator.
/// </para>
/// <para>
/// This holds every spec, at two parameter sets, through the Builder's public path to its batch indicator; a
/// verified arm that disagrees at either set fails here. The only specs it does not hold are those whose
/// indicator the library does not have yet, named one by one in <c>AwaitingPromotion</c>.
/// </para>
/// </remarks>
public sealed class BuilderArmTests : GlobalTestData
{
    /// <summary>
    /// Every typed spec a caller can still use: a spec marked obsolete stands for nothing this can hold it to.
    /// </summary>
    /// <remarks>
    /// The Compare Price Momentum Oscillator's own spec is obsolete: its batch indicator takes a market series
    /// this path cannot pass.
    /// </remarks>
    internal static readonly List<Type> OptionTypes = typeof(IIndicatorSpecOptions).Assembly.GetTypes()
        .Where(t => t.IsClass && !t.IsAbstract && typeof(IIndicatorSpecOptions).IsAssignableFrom(t)
            && t != typeof(GenericIndicatorOptions)
            && t.GetCustomAttribute<ObsoleteAttribute>() is null)
        .OrderBy(t => t.Name, StringComparer.Ordinal)
        .ToList();

    /// <summary>
    /// The typed specs whose indicator the library does not have yet, each to be written in both engines.
    /// </summary>
    /// <remarks>
    /// These 9 arms compute something no batch indicator computes - the average day range, Yang-Zhang
    /// volatility, a zig zag - so there is nothing to bind them to and nothing to hold them to.
    /// Every one is promoted to a real indicator, batch and streaming, in the follow-up; the list is here so
    /// that it shrinks visibly and cannot grow unnoticed.
    /// </remarks>
    private static readonly HashSet<string> AwaitingPromotion = new(StringComparer.Ordinal)
    {
       
       
       
       
       
       
       
       
       
       
       
       
       
       
       
       
       
    };

    [Fact]
    public void EveryTypedSpecStandsForABatchIndicator()
    {
        var unbound = OptionTypes.Where(t => !BuilderArmBinding.TryGetTarget(t, out _)).Select(t => t.Name).ToList();

        using var scope = new AssertionScope();
        unbound.Except(AwaitingPromotion).Should().BeEmpty(
            "every typed spec names the batch indicator it computes, unless its indicator is still to be written");
        AwaitingPromotion.Except(unbound).Should().BeEmpty(
            "a spec promoted to a real indicator leaves the list waiting for one");
    }

    [Fact]
    public void EveryOptionReachesTheBatchIndicator()
    {
        var ignored = new List<string>();
        foreach (var type in OptionTypes)
        {
            if (!BuilderArmBinding.TryGetTarget(type, out var target))
            {
                continue;
            }

            if (BuilderArmBinding.UnmappedProperties(type, target) is { Count: > 0 } unmapped)
            {
                ignored.Add($"{type.Name} -> {target.Name}: {string.Join(",", unmapped)}");
            }

            // A declared argument that names nothing would silently pass nothing.
            ignored.AddRange(BuilderArmBinding.InvalidArguments(type, target).Select(invalid => $"{type.Name} -> {target.Name}: {invalid}"));
        }

        ignored.Should().BeEmpty($"a spec option the batch indicator never sees is silently ignored: {string.Join(" | ", ignored)}");
    }

    [Fact]
    public void EveryTypedSpecComputesItsBatchIndicator()
    {
        var tickers = StockTestData.ToList();
        var failures = new List<string>();
        var compared = 0;
        foreach (var type in OptionTypes)
        {
            if (!BuilderArmBinding.TryGetTarget(type, out var target))
            {
                continue;
            }

            foreach (var alternate in new[] { false, true })
            {
                var options = Create(type, alternate);
                if (options is null)
                {
                    failures.Add($"{type.Name}: no constructor this test can call");
                    break;
                }

                double[]? primary = null;

                // The indicator's own series first, then every key it publishes. This used to walk the six
                // IndicatorOutput slots and skip the ones the indicator had no key for; the published keys are
                // the same question asked directly, and they reach the outputs no slot could name. See #219.
                foreach (var outputKey in OwnSeriesThenPublishedKeys(target.Name))
                {
                    var spec = outputKey is null
                        ? new IndicatorSpec(target.Name, options)
                        : new IndicatorSpec(target.Name, options, Output(outputKey));
                    double[]? arm;
                    try
                    {
                        arm = Run(IndicatorCompute.ComputeArm, tickers, spec);
                    }
                    catch (Exception ex)
                    {
                        // A verified arm IS served, so an arm that throws on a key the indicator publishes is a
                        // broken served path, not an absent one - and skipping it below would retire the only
                        // assertion that would have caught it. This used to be safe by accident: the loop walked
                        // six slots and most nulls were slots with no key at all, whereas every key reaching here
                        // now is one the indicator publishes. Raised by review on PR #230.
                        if (outputKey is not null && BuilderVerifiedArms.Arms.Contains(type))
                        {
                            var thrown = ex.InnerException ?? ex;
                            failures.Add($"{type.Name} {outputKey}: verified arm threw {thrown.GetType().Name} {thrown.Message}");
                        }

                        // An arm that cannot run is not served unless verified; the served path is checked below.
                        arm = outputKey is null ? Array.Empty<double>() : null;
                    }

                    // A named key whose arm repeats the primary series used to be skipped here as "nothing new". For a
                    // served arm that is the trap itself: an arm answering a key it does not compute with the primary
                    // would pass unseen. Only an unserved arm may be skipped, since its served path is the batch call.
                    if (arm is null || (outputKey is not null && primary is not null && Same(primary, arm)
                        && !BuilderVerifiedArms.Arms.Contains(type)))
                    {
                        continue;
                    }

                    if (outputKey is null)
                    {
                        primary = arm;
                    }

                    compared++;
                    var label = $"{type.Name} {outputKey ?? "own series"}{(alternate ? " (alternate parameters)" : string.Empty)}";
                    try
                    {
                        var served = Run(IndicatorCompute.TryComputeFast, tickers, spec)
                            ?? throw new InvalidOperationException("the Builder served nothing");
                        var expected = BuilderArmBinding.Compute(DataFor(tickers, spec), spec, target);
                        var first = Enumerable.Range(0, Math.Min(served.Length, expected.Count)).FirstOrDefault(i => !IsClose(expected[i], served[i]), -1);
                        if (served.Length != expected.Count)
                        {
                            failures.Add($"{label}: {served.Length} values, batch {expected.Count}");
                        }
                        else if (first >= 0)
                        {
                            failures.Add($"{label} bar {first}: Builder {served[first]}, batch {target.Name} {expected[first]}");
                        }
                    }
                    catch (Exception ex)
                    {
                        var inner = ex.InnerException ?? ex;
                        failures.Add($"{label}: {inner.GetType().Name} {inner.Message}");
                    }
                }
            }
        }

        compared.Should().BeGreaterThan(700, "every bound typed spec is compared");
        failures.Should().BeEmpty($"{compared} spec outputs compared: {string.Join(" | ", failures)}");
    }

    /// <summary>
    /// Every bound arm whose result differs from the batch call its spec is bound to.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Measured, not chosen. Driving <c>IndicatorCompute.ComputeArm</c> over every bound spec at two parameter
    /// sets, each option type named here returns something other than <see cref="BuilderArmBinding"/> does for
    /// the same spec, at one or both of those sets. A type is listed once however many of its parameter sets
    /// disagree. That is close to every arm outside <see cref="BuilderVerifiedArms"/>, which is why #229
    /// stopped serving them: the Builder computes those specs with their batch indicator, so callers get
    /// correct numbers today.
    /// </para>
    /// <para>
    /// "Disagrees with its bound call" is the claim, and it is deliberately weaker than "computes a different
    /// indicator". Two causes reach this list. One is a genuinely different formula:
    /// <c>AutoLineSpecOptions</c> maps its <c>Length</c> straight onto <c>CalculateAutoLine(length)</c>, so its
    /// arm was compared like for like and still disagreed. The other is parameterisation:
    /// <c>UltimateMovingAverageSpecOptions.Length</c> is <c>[Obsolete]</c> because the indicator has no
    /// parameter it could set, <c>MapArguments</c> skips obsolete properties, so the bound call ran at
    /// <c>minLength: 5, maxLength: 50</c> while the arm ran at the option's length. Both make an arm unsafe to
    /// verify; only the first means the arm implements the wrong maths.
    /// </para>
    /// <para>
    /// An <c>[Obsolete]</c> option does not decide which of the two a given arm is, and reading the attribute
    /// instead of the arm is how the first batch was mis-sorted. <c>AveragePriceSpecOptions.Length</c> is
    /// obsolete and its arm did ignore it, yet the arm still disagreed, because it averaged all four prices
    /// where the indicator averages the open and the close. Only the arm's own body says whether it reads the
    /// option, so each one has to be opened. None has an unmapped non-obsolete option;
    /// <see cref="EveryOptionReachesTheBatchIndicator"/> already forbids that.
    /// </para>
    /// <para>
    /// Every entry here is a repair, never a removal. A <c>Compute*Fast</c> arm is the zero-allocation batch
    /// path - it rents a pooled buffer and writes through spans - so deleting one because it disagrees trades
    /// a wrong fast path for no fast path, and every indicator is meant to have one. An arm leaves this list
    /// by computing what its bound call computes; then it can be verified, and then it is served.
    /// </para>
    /// <para>
    /// Named one by one rather than counted, so the list shrinks visibly as arms are repaired and so a reader
    /// can tell at a glance whether a given spec's arm is trustworthy. Both directions are asserted - an arm
    /// that starts disagreeing must be added, and an arm that is fixed must be removed - so the list cannot go
    /// stale in either direction. See issue #233.
    /// </para>
    /// </remarks>
    private static readonly HashSet<string> ArmsDisagreeingWithTheirBoundCall = new(StringComparer.Ordinal)
    {
    };

    /// <summary>Keeps the first divergence recorded for a type, so the default parameter set is reported.</summary>
    private static void Record(Dictionary<string, string> divergence, string name, string detail)
    {
        if (!divergence.ContainsKey(name))
        {
            divergence[name] = detail;
        }
    }

    /// <summary>The recorded divergence for each named type, or a note that none was captured.</summary>
    private static string Describe(Dictionary<string, string> divergence, IEnumerable<string> names)
    {
        var described = names
            .Select(name => divergence.TryGetValue(name, out var detail) ? $"{name} -> {detail}" : $"{name} -> no divergence captured")
            .ToList();

        return described.Count == 0 ? "nothing to describe" : string.Join(" | ", described);
    }

    /// <summary>
    /// No arm the Builder serves computes a different indicator, and the set that does cannot grow.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <see cref="EveryTypedSpecComputesItsBatchIndicator"/> drives <c>TryComputeFast</c>, the served path. For
    /// a spec outside <see cref="BuilderVerifiedArms"/> that call routes to <see cref="BuilderArmBinding"/> and
    /// is then compared against <see cref="BuilderArmBinding"/> - the same batch indicator on both sides, so it
    /// agrees by construction. That is right for what it guards, but it leaves an unserved arm compared to
    /// nothing at all.
    /// </para>
    /// <para>
    /// This drives <c>IndicatorCompute.ComputeArm</c>, the arm itself, unchecked. The property that matters is
    /// not "every arm is correct" - hundreds are not - but that <b>verification and agreement cannot come
    /// apart</b>:
    /// adding an options type to <see cref="BuilderVerifiedArms"/> starts serving its arm immediately, and
    /// before this test nothing on that path would have noticed the arm computed something else. Promote an arm
    /// that computes something else and the servedAndWrong assertion below fails.
    /// </para>
    /// <para>
    /// This used to carry a second, narrower guard holding the four arms issue #233 named - AutoLine,
    /// AutoLineWithDrift, UltimateMovingAverage and VariableLengthMovingAverage - out of
    /// <see cref="BuilderVerifiedArms"/> by name. All four have since been repaired to compute the
    /// indicator they are named for and are now served, so that guard's reason had stopped being true
    /// while it went on blocking the repair from reaching callers. What it protected is what
    /// servedAndWrong protects, for every verified arm rather than four named ones.
    /// </para>
    /// </remarks>
    [Fact]
    public void NoServedArmDisagreesWithItsBoundCall()
    {
        var tickers = StockTestData.ToList();
        var disagreed = new SortedSet<string>(StringComparer.Ordinal);

        // Where each one first parts company with its bound call. Detection alone leaves the next author
        // reading two implementations side by side to find out why; the bar index and the two values say
        // which one to look at and from where, which is the difference between a list and a work queue.
        var divergence = new Dictionary<string, string>(StringComparer.Ordinal);
        var stats = new Dictionary<string, string>(StringComparer.Ordinal);
        var compared = 0;

        foreach (var type in OptionTypes)
        {
            if (!BuilderArmBinding.TryGetTarget(type, out var target))
            {
                continue;
            }

            foreach (var alternate in new[] { false, true })
            {
                var options = Create(type, alternate);
                if (options is null)
                {
                    break;
                }

                var spec = new IndicatorSpec(target.Name, options);

                double[]? arm;
                try
                {
                    arm = Run(IndicatorCompute.ComputeArm, tickers, spec);
                }
                catch
                {
                    // No runnable arm, so there is nothing to hold to anything. Whether an arm that throws
                    // matters is decided by the served sweep, which is where it would be served.
                    continue;
                }

                if (arm is null)
                {
                    // ComputeArm returns null for an options type with no arm at all.
                    continue;
                }

                compared++;
                var label = alternate ? "alternate parameters" : "default parameters";
                try
                {
                    var expected = BuilderArmBinding.Compute(DataFor(tickers, spec), spec, target);
                    if (arm.Length != expected.Count)
                    {
                        disagreed.Add(type.Name);
                        Record(divergence, type.Name,
                            $"{label}: arm produced {arm.Length} values, {target.Name} produced {expected.Count}");
                        continue;
                    }

                    var bar = Enumerable.Range(0, arm.Length).FirstOrDefault(i => !IsClose(expected[i], arm[i]), -1);
                    if (bar >= 0 && !stats.ContainsKey(type.Name))
                    {
                        var diffs = Enumerable.Range(0, arm.Length).Where(i => !IsClose(expected[i], arm[i])).ToList();
                        var tailStart = Math.Min(60, arm.Length);
                        double tailMax = 0;
                        for (var i = tailStart; i < arm.Length; i++)
                        {
                            if (!IsClose(expected[i], arm[i]))
                            {
                                // An infinite denominator makes the ratio NaN, which then poisons tailMax
                                // through Math.Max and leaves the dump with no worst relative difference at
                                // all. An arm that has run away to infinity where the batch has not is the
                                // largest divergence there is, so record it as such.
                                var denom = Math.Max(Math.Abs(expected[i]), Math.Abs(arm[i]));
                                tailMax = double.IsInfinity(denom)
                                    ? double.PositiveInfinity
                                    : Math.Max(tailMax, denom > 0 ? Math.Abs(expected[i] - arm[i]) / denom : 1);
                            }
                        }

                        stats[type.Name] = $"{arm.Length}	{diffs.Count}	{diffs[0]}	{diffs[^1]}	{tailMax:R}";
                    }

                    if (bar >= 0)
                    {
                        disagreed.Add(type.Name);
                        Record(divergence, type.Name,
                            $"{label}: first differs at bar {bar} - arm {arm[bar]:R}, {target.Name} {expected[bar]:R}");
                    }
                }
                catch (Exception ex)
                {
                    var inner = ex.InnerException ?? ex;
                    disagreed.Add(type.Name);
                    Record(divergence, type.Name, $"{label}: {inner.GetType().Name} {inner.Message}");
                }
            }
        }

        // The assertion message can only carry the arms that changed, which is the right size for a
        // failure but the wrong size for planning: with hundreds of arms still to repair, the question is
        // which of them share a cause. Set ARM_DIVERGENCE_DUMP to a path and the whole set is written as
        // tab-separated name, length, differing bars, first, last, worst relative difference from bar 60
        // onwards, and the sentence above - enough to tell a run-in convention apart from different
        // arithmetic without opening a single file. Unset, which is how CI runs, this does nothing.
        var dumpPath = Environment.GetEnvironmentVariable("ARM_DIVERGENCE_DUMP");
        if (!string.IsNullOrWhiteSpace(dumpPath))
        {
            File.WriteAllLines(dumpPath, disagreed.Select(name =>
                string.Join("	",
                    name,
                    stats.TryGetValue(name, out var stat) ? stat : "			",
                    divergence.TryGetValue(name, out var detail) ? detail : "no divergence captured")));
        }

        var servedAndWrong = disagreed.Where(name => BuilderVerifiedArms.Arms.Any(t => t.Name == name)).ToList();
        var unexpected = disagreed.Except(ArmsDisagreeingWithTheirBoundCall).ToList();

        using var scope = new AssertionScope();
        compared.Should().BeGreaterThan(200, "every bound spec with an arm is driven through that arm");

        // The promotion guard. A verified arm IS served, so a verified arm that computes something else is
        // wrong numbers reaching callers - which is exactly what promoting a listed type would do.
        servedAndWrong.Should().BeEmpty(
            "an arm in BuilderVerifiedArms is served, so it must compute the indicator it is named for. "
            + $"Where each one parts company: {Describe(divergence, servedAndWrong)}");

        unexpected.Should().BeEmpty(
            "an arm that has started disagreeing with its bound call is a blocker for ever verifying it. "
            + $"Where each one parts company: {Describe(divergence, unexpected)}");
        ArmsDisagreeingWithTheirBoundCall.Except(disagreed).Should().BeEmpty(
            "an arm repaired to compute its batch indicator leaves the list, so the list shrinks visibly");
    }

    [Fact]
    public void EveryVerifiedArmIsABoundSpec()
    {
        using var scope = new AssertionScope();

        // Arms was a set of (options type, slot) pairs and is now a set of options types: a verified arm is
        // verified for the indicator, not for one of six slots of it. See issue #219.
        foreach (var options in BuilderVerifiedArms.Arms)
        {
            BuilderArmBinding.TryGetTarget(options, out _).Should().BeTrue($"{options.Name} is verified against a batch indicator it must name");
        }
    }

    /// <summary>
    /// The data an arm and its batch indicator both read. The McClellan Oscillator reads daily net advances and
    /// refuses an instrument's own prices, so it is handed a breadth series as its input: the close stands in for
    /// net advances, as in the validation and benchmark fixtures.
    /// </summary>
    internal static StockData DataFor(List<TickerData> tickers, IndicatorSpec spec)
    {
        var data = new StockData(tickers);
        if (spec.Name == IndicatorName.McClellanOscillator)
        {
            data.CustomValuesList = tickers.Select(ticker => ticker.Close).ToList();
        }

        return data;
    }

    /// <summary>
    /// Without a net advances series the McClellan Oscillator still refuses, on the served path and in batch,
    /// rather than publish a single instrument's price reading as breadth.
    /// </summary>
    [Fact]
    public void TheMcClellanOscillatorRefusesAnInstrumentsOwnPricesOnEveryRoute()
    {
        var spec = new IndicatorSpec(IndicatorName.McClellanOscillator, new McClellanOscillatorSpecOptions(14));
        BuilderArmTargets.Targets.TryGetValue(typeof(McClellanOscillatorSpecOptions), out var target).Should().BeTrue();
        using var context = new ComputeContext();
        FluentActions.Invoking(() => IndicatorCompute.TryComputeFast(new StockData(StockTestData.ToList()), spec, context))
            .Should().Throw<OoplesFinance.StockIndicators.Exceptions.CalculationException>().WithMessage("*net advances*");
        FluentActions.Invoking(() => BuilderArmBinding.Compute(new StockData(StockTestData.ToList()), spec, target))
            .Should().Throw<Exception>().Where(error => (error.InnerException ?? error) is OoplesFinance.StockIndicators.Exceptions.CalculationException);
    }

    /// <summary>Given net advances, the McClellan Oscillator's served path computes, and agrees with its batch.</summary>
    [Fact]
    public void TheMcClellanOscillatorComputesFromNetAdvancesAndAgreesWithItsBatch()
    {
        var tickers = StockTestData.ToList();
        var spec = new IndicatorSpec(IndicatorName.McClellanOscillator, new McClellanOscillatorSpecOptions(14));
        BuilderArmTargets.Targets.TryGetValue(typeof(McClellanOscillatorSpecOptions), out var target).Should().BeTrue();
        var served = Run(IndicatorCompute.TryComputeFast, tickers, spec);
        served.Should().NotBeNull().And.HaveCount(tickers.Count);
        served.Should().Contain(value => value != 0, "the oscillator of a moving series is not flat");
        served.Should().Equal(BuilderArmBinding.Compute(DataFor(tickers, spec), spec, target), (actual, expected) => IsClose(expected, actual));
    }

    private static double[]? Run(Func<StockData, IndicatorSpec, ComputeContext, ComputeBuffer?> compute, List<TickerData> tickers, IndicatorSpec spec)
    {
        using var context = new ComputeContext();
        var result = compute(DataFor(tickers, spec), spec, context);
        if (result is null)
        {
            return null;
        }

        using var buffer = result.Value;
        return buffer.ToArray();
    }

    private static bool Same(double[] a, double[] b) => a.Length == b.Length && !a.Where((v, i) => !IsClose(v, b[i])).Any();

    /// <summary>A null for the indicator's own series, then each key it publishes.</summary>
    private static IEnumerable<string?> OwnSeriesThenPublishedKeys(IndicatorName name)
    {
        yield return null;

        foreach (var key in PublishedKeys(name))
        {
            yield return key;
        }
    }

    internal static IIndicatorSpecOptions? Create(Type type, bool alternate)
    {
        // This factor is a convex weight, so multiplying its default by 1.5 leaves its domain.
        if (type == typeof(SuperTrendFilterSpecOptions))
            return new SuperTrendFilterSpecOptions(alternate ? 203 : 200, alternate ? .45 : .9);

        // Adaptive gains are bounded; the generic 1.5 multiplier takes .667 outside [0, 1].
        if (type == typeof(MovingAverageAdaptiveFilterSpecOptions))
            return alternate ? new MovingAverageAdaptiveFilterSpecOptions(13, .225, .8, .09675)
                : new MovingAverageAdaptiveFilterSpecOptions();

        var ctor = type.GetConstructors()
            .OrderByDescending(c => c.GetParameters().Length)
            .FirstOrDefault(c => c.GetParameters().All(p => p.HasDefaultValue || Value(p.ParameterType, null, false) is not null));
        if (ctor is null)
        {
            return null;
        }

        var args = ctor.GetParameters()
            .Select(p => Value(p.ParameterType, p.HasDefaultValue ? p.DefaultValue : null, alternate))
            .ToArray();
        return (IIndicatorSpecOptions)ctor.Invoke(args);
    }

    // Defaults as declared, and an alternate set that moves every length and multiplier off its default, so an arm
    // that matches only at its defaults does not count as verified.
    //
    // Internal rather than private because the alternate set is the same idea the streaming parity sweep needs for
    // indicators with no typed spec, and two sets of perturbation rules that drifted apart would make the two
    // suites disagree about what "alternate parameters" even means.
    internal static object? Value(Type type, object? declared, bool alternate)
    {
        if (type == typeof(int))
        {
            var value = declared is int i ? i : 14;
            return alternate ? value + 3 : value;
        }

        if (type == typeof(double))
        {
            var value = declared is double d ? d : 2.0;
            return alternate ? (value == 0 ? 0.5 : value * 1.5) : value;
        }

        if (type == typeof(MovingAvgType))
        {
            // The alternate set must move the average OFF whatever the spec declares. Returning a fixed
            // ExponentialMovingAverage here moved nothing for the many specs that already declare it, so a
            // route that drops the requested average agreed with a batch given that same default and passed.
            var declaredType = declared is MovingAvgType m ? m : MovingAvgType.SimpleMovingAverage;
            if (!alternate)
            {
                return declaredType;
            }

            return declaredType == MovingAvgType.SimpleMovingAverage
                ? MovingAvgType.ExponentialMovingAverage
                : MovingAvgType.SimpleMovingAverage;
        }

        if (type == typeof(InputName))
        {
            return declared ?? InputName.Close;
        }

        if (type == typeof(bool))
        {
            var value = declared is bool b && b;
            return alternate ? !value : value;
        }

        if (type.IsEnum)
        {
            return declared ?? Enum.GetValues(type).GetValue(0);
        }

        return declared;
    }
    /// <summary>
    /// A verified arm that computes one line whatever key it is handed must not answer a key its indicator does
    /// not publish: the batch call refuses it, and the served path must refuse it the same way.
    /// </summary>
    [Fact]
    public void VerifiedArmRefusesAKeyItsIndicatorDoesNotPublish()
    {
        // Jaws is an Alligator line, never a Hurst band. Since outputs are typed (#306) the spec itself refuses
        // it, so no arm or batch call is ever handed one; the served route stays guarded for a spec built
        // around that check.
        var act = () => new IndicatorSpec(IndicatorName.HurstBands, new HurstBandsSpecOptions(), IndicatorOutput.Jaws);
        act.Should().Throw<ArgumentException>().WithMessage("HurstBands does not publish an output named 'Jaws'*");
    }

    /// <summary>
    /// The volume positive negative arm carries only the averages its exact window has; any other is left to the
    /// batch call. Both published keys must still come back, and agree with batch, through that fallback.
    /// </summary>
    [Theory]
    [InlineData(null)]
    [InlineData(IndicatorOutput.Vpni)]
    [InlineData(IndicatorOutput.Signal)]
    public void VolumePositiveNegativeFallsBackToBatchForAnAverageItsWindowLacks(IndicatorOutput? key)
    {
        var options = new VolumePositiveNegativeIndicatorSpecOptions(maType: MovingAvgType.HullMovingAverage);
        var spec = key is null
            ? new IndicatorSpec(IndicatorName.VolumePositiveNegativeIndicator, options)
            : new IndicatorSpec(IndicatorName.VolumePositiveNegativeIndicator, options, key.Value);
        var tickers = StockTestData.ToList();
        var served = Run(IndicatorCompute.TryComputeFast, tickers, spec);
        BuilderArmTargets.Targets.TryGetValue(typeof(VolumePositiveNegativeIndicatorSpecOptions), out var target).Should().BeTrue();
        var expected = BuilderArmBinding.Compute(new StockData(tickers), spec, target);
        served.Should().NotBeNull();
        served.Should().Equal(expected);
    }

    /// <summary>
    /// An average with no span path runs its indicator on the caller's data. Its signals, named outputs and name
    /// must not stay behind, or the next calculation on the same data reads them as its own.
    /// </summary>
    [Fact]
    public void AnArmsAverageLeavesTheCallersDataAsItFoundIt()
    {
        var data = new StockData(StockTestData.ToList());
        var outputs = data.OutputValues;
        var signals = data.SignalsList;
        var name = data.IndicatorName;
        var spec = new IndicatorSpec(IndicatorName.RangeBands,
            new RangeBandsSpecOptions(maType: MovingAvgType.HullMovingAverage), IndicatorOutput.UpperBand);
        using var context = new ComputeContext();
        using (var first = IndicatorCompute.TryComputeFast(data, spec, context))
        {
            first.Should().NotBeNull();
        }

        data.OutputValues.Should().BeSameAs(outputs);
        data.SignalsList.Should().BeSameAs(signals);
        data.IndicatorName.Should().Be(name);
        var sma = new IndicatorSpec(IndicatorName.SimpleMovingAverage, new SmaSpecOptions(14));
        using var after = IndicatorCompute.TryComputeFast(data, sma, context);
        after.Should().NotBeNull();
    }

    /// <summary>
    /// On a bar whose close lies outside its own high and low, the batch Kase serial dependency index still reads
    /// the bar's high and low when its input is the close. The served arm must do the same.
    /// </summary>
    [Theory]
    [InlineData(IndicatorOutput.KsdiUp)]
    [InlineData(IndicatorOutput.KsdiDn)]
    public void KaseSerialDependencyReadsTheBarsRangeForCloseInput(IndicatorOutput key)
    {
        double[] closes = [10, 20, 20, 25, 18, 22];
        double[] highs = [11, 21, 23, 26, 19, 24];
        double[] lows = [9, 19, 22, 24, 17, 21];
        StockData Data() => new(closes, highs, lows, closes, Enumerable.Repeat(1000d, closes.Length),
            Enumerable.Range(0, closes.Length).Select(i => new DateTime(2024, 1, 1).AddDays(i)));
        var spec = new IndicatorSpec(IndicatorName.KaseSerialDependencyIndex, new KaseSerialDependencyIndexSpecOptions(2), key);
        using var context = new ComputeContext();
        using var served = IndicatorCompute.TryComputeFast(Data(), spec, context);
        BuilderArmTargets.Targets.TryGetValue(typeof(KaseSerialDependencyIndexSpecOptions), out var target).Should().BeTrue();
        var expected = BuilderArmBinding.Compute(Data(), spec, target);
        served.Should().NotBeNull();
        served.GetValueOrDefault().Span.ToArray().Should().Equal(expected);
    }

    /// <summary>
    /// The band and breadth arms take an average with no span path by running its indicator. They do it on a scratch
    /// copy, so several threads computing on one StockData each get the serial answer and leave it as it was.
    /// </summary>
    [Fact]
    public void ArmsWithAnIndicatorAverageDoNotWriteTheSharedStockData()
    {
        var closes = Enumerable.Range(0, 300).Select(i => 100 + 10 * Math.Sin(i * .21) + 3 * Math.Sin(i * 1.7)).ToArray();
        var data = new StockData(closes, closes.Select(c => c + 1), closes.Select(c => c - 1), closes,
            Enumerable.Repeat(1000d, closes.Length), Enumerable.Range(0, closes.Length).Select(i => new DateTime(2021, 1, 4).AddDays(i)));
        const MovingAvgType average = MovingAvgType.ArnaudLegouxMovingAverage;
        Func<ComputeContext, ComputeBuffer?>[] arms =
        [
            c => IndicatorCompute.ComputeMeanAbsoluteDeviationBandsFast(data, c, 20, 2, average, null),
            c => IndicatorCompute.ComputeMeanAbsoluteErrorBandsFast(data, c, 20, 2, average, null),
            c => IndicatorCompute.ComputeMovingAverageDisplacedEnvelopeFast(data, c, 9, 13, .5, average, null),
            c => IndicatorCompute.ComputeRangeBandsFast(data, c, 20, 1, average, null),
            c => IndicatorCompute.ComputeZweigMarketBreadthFast(data, c, 10, average, null),
        ];
        double[] Run(Func<ComputeContext, ComputeBuffer?> arm)
        {
            using var context = new ComputeContext();
            var buffer = arm(context) ?? throw new InvalidOperationException("arm declined");
            using (buffer) return buffer.Span.ToArray();
        }

        var published = data.CustomValuesList; var name = data.IndicatorName; var outputs = data.OutputValues;
        var serial = arms.Select(Run).ToArray();
        var parallel = new double[arms.Length * 16][];
        Parallel.For(0, parallel.Length, new ParallelOptions { MaxDegreeOfParallelism = 8 }, i => parallel[i] = Run(arms[i % arms.Length]));

        for (var i = 0; i < parallel.Length; i++) parallel[i].Should().Equal(serial[i % arms.Length]);
        data.CustomValuesList.Should().BeSameAs(published);
        data.IndicatorName.Should().Be(name);
        data.OutputValues.Should().BeSameAs(outputs);
    }
}
