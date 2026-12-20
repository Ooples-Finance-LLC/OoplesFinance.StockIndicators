using FluentAssertions;
using OoplesFinance.StockIndicators.Builder;
using OoplesFinance.StockIndicators.Builder.Compute;
using OoplesFinance.StockIndicators.Builder.Specs;
using OoplesFinance.StockIndicators.Indicators;
using OoplesFinance.StockIndicators.Models;

namespace OoplesFinance.StockIndicators.Tests.Unit.ValidationTests;

/// <summary>
/// An indicator is computed one of two ways: a zero-allocation fast path when it has one, and its stateful
/// twin otherwise. Which route runs is an implementation detail nobody configures, so the two have to be the
/// same arithmetic - a backtest that took one and a live run that took the other would disagree about the
/// same bars, which is the defect this layer exists to prevent.
/// </summary>
/// <remarks>
/// MovingAvgTypeRouteParityTests asks this of a MovingAvgType. This asks it of an indicator, which is the
/// larger surface: 130 of them have both routes.
/// </remarks>
public sealed class IndicatorRouteParityTests
{
    private const double Tolerance_ = 1e-8;

    // A state that refuses the bars unless it is handed a selected series (the McClellan Oscillator reads daily net
    // advances, not an instrument's prices) is handed the walk's closes as that series on every route, as in the
    // validation and benchmark fixtures.
    private static StockData DataFor(IndicatorSpec spec)
    {
        var data = Walk();
        if (NeedsSelectedInput(spec))
        {
            data.CustomValuesList = data.ClosePrices.ToList();
        }

        return data;
    }

    private static bool NeedsSelectedInput(IndicatorSpec spec)
    {
        try
        {
            return StatefulIndicatorFactory.Create(spec) is OoplesFinance.StockIndicators.Streaming.McClellanOscillatorState { RequiresSelectedInput: true };
        }
        catch (NotSupportedException)
        {
            // No state for this spec: nothing asks for a selected series, and the routes report the gap themselves.
            return false;
        }
    }

    private static StockData Walk(int count = 200)
    {
        var random = new Random(31);
        var o = new List<double>(count); var h = new List<double>(count); var l = new List<double>(count);
        var c = new List<double>(count); var v = new List<double>(count); var d = new List<DateTime>(count);
        var last = 100d;

        for (var i = 0; i < count; i++)
        {
            var open = last + ((random.NextDouble() - 0.5) * 0.6);
            var close = Math.Max(1, open + ((random.NextDouble() - 0.5) * 1.8));
            o.Add(open);
            h.Add(Math.Max(open, close) + random.NextDouble());
            l.Add(Math.Max(0.01, Math.Min(open, close) - random.NextDouble()));
            c.Add(close);
            v.Add(random.Next(1000, 400000));
            d.Add(new DateTime(2021, 1, 4, 14, 30, 0, DateTimeKind.Utc).AddMinutes(i));
            last = close;
        }

        return new StockData(o, h, l, c, v, d);
    }

    [Fact]
    public void EveryIndicatorWithAFastPathComputesWhatItsStatefulTwinComputes()
    {
        var disagreed = new List<string>();
        var failed = new List<string>();
        var noTwin = new List<string>();
        var noFastPath = new List<string>();
        var compared = new HashSet<string>(StringComparer.Ordinal);
        var comparedVaried = new HashSet<string>(StringComparer.Ordinal);
        var comparedLive = new HashSet<string>(StringComparer.Ordinal);

        foreach (var type in typeof(IIndicator).Assembly.GetTypes()
            .Where(t => t is { IsClass: true, IsAbstract: false, IsPublic: true })
            .Where(t => t.Namespace == "OoplesFinance.StockIndicators.Indicators")
            .OrderBy(t => t.Name, StringComparer.Ordinal))
        {
            // Defaults, the same defaults asked for with no output key, and a second option set. Defaults alone
            // let a twin that ignores an option, or answers a different series when no key is named, agree
            // with the fast path by coincidence: BayesianOscillatorState answered ProbPrime for a keyless
            // request where the fast path and the indicator's own Value answer SigmaProbsDown.
            var ctor = type.GetConstructors().FirstOrDefault(x => x.GetParameters().All(p => p.IsOptional));
            if (ctor is not null)
            {
                var defaults = ctor.GetParameters().Select(p => p.DefaultValue).ToArray();
                Check(type.Name, () => ctor.Invoke(defaults), keyed: true);
                Check(type.Name + " (no key)", () => ctor.Invoke(defaults), keyed: false);
            }

            var varied = type.GetConstructors()
                .Where(c => !c.IsDefined(typeof(ObsoleteAttribute), false))
                .Where(c => c.GetParameters().Length > 0 && c.GetParameters().All(p => !ReferenceEquals(Vary(p), Unsupplied)))
                .OrderByDescending(c => c.GetParameters().Length)
                .FirstOrDefault();
            if (varied is not null)
            {
                var arguments = varied.GetParameters().Select(Vary).ToArray();
                Check(type.Name + " (" + string.Join(", ", arguments) + ")", () => varied.Invoke(arguments),
                    keyed: true, rejectsArguments: true, varied: true);
            }
        }

        void Check(string name, Func<object> create, bool keyed, bool rejectsArguments = false, bool varied = false)
        {
            IBuiltInIndicator builtIn;
            IndicatorSpec spec;
            try
            {
                if (create() is not IBuiltInIndicator instance)
                {
                    return;
                }

                builtIn = instance;

                // Keyless only where the indicator binds to no named output: a type that stands for one
                // output of a wider calculation is always asked for by its key.
                if (!keyed && builtIn.BatchOutput is not null)
                {
                    return;
                }

                var options = builtIn.CreateOptions();
                spec = keyed
                    ? IndicatorSpecs.Create(builtIn.BatchName, options,
                        builtIn.BatchOutput ?? GeneratedIndicatorOutputs.OutputsFor(builtIn.BatchName)[0])
                    : IndicatorSpecs.Create(builtIn.BatchName, options);
            }
            catch (Exception ex) when (rejectsArguments
                && (ex.InnerException ?? ex) is ArgumentException)
            {
                // The varied option set is a value this indicator refuses - a configuration, not a route.
                return;
            }
            catch (Exception ex)
            {
                // A route that THROWS is a failure, not an indicator out of scope. Swallowing it removed the
                // indicator before it was counted, so the sweep could stay green while a route was broken.
                if (ex is NotSupportedException) { noTwin.Add(name); } else { failed.Add(name + ": " + ex.GetType().Name + " - " + ex.Message); }
                return;
            }

            double[] viaFastPath;
            try
            {
                using var context = new ComputeContext();
                var buffer = IndicatorCompute.TryComputeFast(DataFor(spec), spec, context);
                if (buffer is null)
                {
                    noFastPath.Add(name.Split(' ')[0]);
                    return;
                }

                using (buffer.Value)
                {
                    viaFastPath = buffer.Value.Span.ToArray();
                }
            }
            catch (Exception ex)
            {
                if (ex is NotSupportedException) { noTwin.Add(name); } else { failed.Add(name + ": " + ex.GetType().Name + " - " + ex.Message); }
                return;
            }

            double[] viaState;
            try
            {
                var state = StatefulIndicatorFactory.Create(spec);

                // The slot the spec asks for. Without the key, ComputeAll answers with the primary series
                // whatever was requested, so a named output reads as its sibling - VortexNegative reported
                // ViPlus under the ViMinus key, which looked like a defect in the library rather than in
                // the question being asked of it.
                viaState = BatchCompute.ComputeAll(DataFor(spec), state, spec.Output);
            }
            catch (Exception ex)
            {
                if (ex is NotSupportedException) { noTwin.Add(name); } else { failed.Add(name + ": " + ex.GetType().Name + " - " + ex.Message); }
                return;
            }

            // The live builder's dispatch, which picks a state per spec and is the route a live source runs.
            double[]? viaLive = null;
            try
            {
                var live = StreamingIndicatorFactory.CreateState(spec);
                if (live is not null)
                {
                    using var lifetime = live as IDisposable;
                    viaLive = BatchCompute.ComputeAll(DataFor(spec), live, spec.Output);
                }
            }
            catch (Exception ex)
            {
                failed.Add(name + ": the live state threw " + ex.GetType().Name + " - " + ex.Message);
                return;
            }

            var indicatorName = name.Split(' ')[0];
            if (!Agree(viaState, "its state"))
            {
                return;
            }

            compared.Add(indicatorName);
            if (varied)
            {
                comparedVaried.Add(indicatorName);
            }

            if (viaLive is not null && Agree(viaLive, "its live state"))
            {
                comparedLive.Add(indicatorName);
            }

            bool Agree(double[] other, string route)
            {
                if (viaFastPath.Length != other.Length)
                {
                    failed.Add(name + ": the fast path answered " + viaFastPath.Length + " bars and " + route + " "
                        + other.Length);
                    return false;
                }

                for (var i = 0; i < viaFastPath.Length; i++)
                {
                    if (!double.IsFinite(viaFastPath[i]) || !double.IsFinite(other[i]))
                    {
                        disagreed.Add(name + ": bar " + i + " is " + viaFastPath[i] + " by the fast path and "
                            + other[i] + " by " + route);
                        return false;
                    }

                    if (Math.Abs(viaFastPath[i] - other[i]) > Tolerance_)
                    {
                        disagreed.Add(name + ": bar " + i + " is " + viaFastPath[i].ToString("G8")
                            + " by the fast path and " + other[i].ToString("G8") + " by " + route);
                        return false;
                    }
                }

                return true;
            }
        }

        // Reported before the count, because a route that threw was previously dropped before being
        // counted: the sweep could satisfy its own threshold while a route was broken.
        failed.Should().BeEmpty("a route that throws is a failure, not an indicator out of scope");

        // The out-of-scope count is asserted too: an indicator that quietly stops having a stateful twin
        // would otherwise leave the sweep smaller without anything saying so.
        // Exactly the indicators that cannot have a stateful twin, and no others. ZigZag redraws earlier bars
        // once a later extreme confirms a pivot, so no bar-at-a-time state can reproduce its series. (The
        // ComparePriceMomentumOscillator also has none - it needs a second, market series - but it has no
        // all-optional constructor, so it is not reached here.) Inverted: one that gains a twin fails too.
        noTwin.Select(n => n.Split(' ')[0]).Distinct().Should().BeEquivalentTo(new[] { "ZigZag" }, "an indicator with no stateful twin is never "
            + "compared here, and only ZigZag cannot have one: " + string.Join(", ", noTwin));

        // Counted by indicator, not by configuration: three option sets of one indicator are one indicator.
        compared.Count.Should().BeGreaterThan(100, "the indicators with both routes are what this exists to check");
        comparedVaried.Count.Should().BeGreaterThan(100, "non-default options are where an ignored one shows");
        comparedLive.Count.Should().BeGreaterThan(100, "the live dispatch is a route of its own");
        noFastPath.Distinct().Should().BeEmpty("every built-in has a fast path, so one without is a route that went "
            + "missing rather than an indicator out of scope");
        disagreed.Should().BeEmpty("which route runs is not something a caller chooses; " + compared.Count
            + " indicators compared, " + disagreed.Count + " disagree: " + string.Join(" | ", disagreed.Take(40)));
    }

    private static readonly object Unsupplied = new();

    /// <summary>A value for a parameter that differs from its default, so an ignored option shows.</summary>
    private static object? Vary(System.Reflection.ParameterInfo parameter)
    {
        var type = parameter.ParameterType;
        var given = parameter.HasDefaultValue ? parameter.DefaultValue : null;
        if (type == typeof(int)) { return given is int n ? n + 3 : 11; }
        if (type == typeof(double)) { return given is double d && d != 0 ? d * 1.5 : 1.5; }
        if (type == typeof(bool)) { return given is not true; }
        // A required average is given an ordinary one; the first member is an exotic average most twins
        // decline, which would test that rather than the route.
        if (type == typeof(OoplesFinance.StockIndicators.Enums.MovingAvgType))
        {
            return given ?? OoplesFinance.StockIndicators.Enums.MovingAvgType.ExponentialMovingAverage;
        }

        if (type.IsEnum) { return given ?? Enum.GetValues(type).GetValue(0); }
        if (parameter.HasDefaultValue && (Nullable.GetUnderlyingType(type) is not null || !type.IsValueType))
        {
            return given;
        }

        return Unsupplied;
    }
}
