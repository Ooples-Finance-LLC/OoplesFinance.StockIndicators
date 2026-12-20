using System.Reflection;
using FluentAssertions;
using OoplesFinance.StockIndicators.Builder;
using OoplesFinance.StockIndicators.Builder.Compute;
using OoplesFinance.StockIndicators.Indicators;
using OoplesFinance.StockIndicators.Models;
using OoplesFinance.StockIndicators.Enums;

namespace OoplesFinance.StockIndicators.Tests.Unit.ValidationTests;

/// <summary>
/// Compares every single-output indicator's series against the series its v1 batch stands for.
/// </summary>
/// <remarks>
/// <para>
/// <see cref="PublishedOutputParityTests"/> covers the multi-output types; these were compared against
/// nothing at all, which left the larger half of the library resting on route parity alone - and route
/// parity only asks whether the fast path, the stateful twin and the batch agree with each other.
/// </para>
/// <para>
/// The batch marks the series it stands for with <c>SetCustomValues</c>, except where the indicator binds
/// to one named key of a multi-output calculation, which <c>IBuiltInIndicator.BatchOutput?.ToKey()</c> names.
/// </para>
/// <para>
/// As in the multi-output test, the known divergences are an INVERTED allow-list: an unlisted divergence
/// fails as a regression, and a listed entry that now agrees also fails, so the list cannot go stale.
/// </para>
/// </remarks>
public sealed class SingleOutputParityTests
{
    // Built-ins with no v1 Calculate method, which nothing here compares.
    private static readonly string[] NoBatch = Array.Empty<string>();

    // The batch method's name. An enum member cannot start with a digit, so _3HMA is Calculate3HMA, and two
    // batches kept the name they had before their IndicatorName was settled. Looking them up as
    // "Calculate" + name found nothing, and those indicators were left out of the comparison without a word.
    private static string BatchMethod(IndicatorName name) => name switch
    {
        IndicatorName.BollingerBandsAverageTrueRange => "CalculateBollingerBandsAvgTrueRange",
        IndicatorName.ZDistanceFromVwap => "CalculateZDistanceFromVwapIndicator",
        _ => "Calculate" + name.ToString().TrimStart('_'),
    };

    // Series that do not match their batch. Delete an entry when the indicator is fixed; the test says so.
    private static readonly HashSet<string> KnownDivergences = new(StringComparer.Ordinal)
    {
    };

    [Fact]
    public void EverySingleOutputIndicatorMatchesItsBatchExceptTheKnownDivergences()
    {
        var bars = Walk(150);

        StockData Batch() => new(
            bars.Select(b => b.Open).ToList(), bars.Select(b => b.High).ToList(),
            bars.Select(b => b.Low).ToList(), bars.Select(b => b.Close).ToList(),
            bars.Select(b => (double)b.Volume).ToList(), bars.Select(b => b.Time).ToList());

        var calculations = typeof(StockData).Assembly.GetTypes()
            .Where(t => t.IsAbstract && t.IsSealed && t.Name == "Calculations")
            .SelectMany(t => t.GetMethods(BindingFlags.Public | BindingFlags.Static))
            .Where(m => m.Name.StartsWith("Calculate", StringComparison.Ordinal))
            .GroupBy(m => m.Name)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);

        var diverged = new HashSet<string>(StringComparer.Ordinal);
        var skipped = new List<string>();
        var failed = new List<string>();
        var noBatch = new List<string>();
        var compared = 0;

        foreach (var type in typeof(IIndicator).Assembly.GetTypes()
            .Where(t => t is { IsClass: true, IsAbstract: false, IsPublic: true })
            .Where(t => t.Namespace == "OoplesFinance.StockIndicators.Indicators")
            .Where(t => !typeof(MultiOutputIndicatorBase).IsAssignableFrom(t))
            .Where(typeof(IIndicator).IsAssignableFrom)
            .OrderBy(t => t.Name, StringComparer.Ordinal))
        {
            // A hand-written indicator (a convolution over a caller's kernel) has no v1 batch at all, so it is
            // out of this comparison whatever its constructor asks for - the same outcome as when it is built.
            if (!typeof(IBuiltInIndicator).IsAssignableFrom(type)) { continue; }

            var constructor = Constructor(type);
            if (constructor is null) { skipped.Add(type.Name); continue; }

            // A value we had to invent for a required parameter has to reach the batch as well, or the two
            // sides are simply configured differently and every difference is the fixture rather than a
            // defect. Where the batch has no parameter of that name there is no honest comparison to make.
            var supplied = constructor.GetParameters()
                .Where(p => !p.IsOptional)
                .ToDictionary(p => p.Name ?? string.Empty, p => Supply(p.ParameterType), StringComparer.Ordinal);

            // The indicator's own defaults reach the batch too wherever it takes that option: an indicator whose
            // default differs from its batch's (BollingerBandsAtr's length 20 against the batch's 55) was
            // otherwise compared with a different configuration and reported as diverging.
            var defaults = constructor.GetParameters()
                .Where(p => p.IsOptional && p.DefaultValue is not null && p.DefaultValue is not DBNull)
                .ToDictionary(p => p.Name ?? string.Empty, p => p.DefaultValue, StringComparer.Ordinal);

            IIndicator indicator;
            IBuiltInIndicator builtIn;
            try
            {
                indicator = (IIndicator)constructor.Invoke(Arguments(constructor));
                if (indicator is not IBuiltInIndicator built) { continue; }
                builtIn = built;
            }
            catch (TargetInvocationException ex)
            {
                failed.Add(type.Name + ": its constructor threw " + (ex.InnerException ?? ex).GetType().Name);
                continue;
            }

            if (!calculations.TryGetValue(BatchMethod(builtIn.BatchName), out var method))
            {
                noBatch.Add(type.Name);
                continue;
            }

            // An option the batch takes under another name, or in another form (a length the batch reads as
            // alpha), reaches it the way the builder passes it: through the arm's declared argument mapping.
            // Without this the two sides could not be configured alike and the indicator went unverified.
            if (BuilderArmTargets.Targets.TryGetValue(builtIn.CreateOptions().GetType(), out var target))
            {
                foreach (var argument in target.Arguments)
                {
                    foreach (var values in new[] { supplied, defaults })
                    {
                        var name = values.Keys.FirstOrDefault(key =>
                            string.Equals(key, argument.Property, StringComparison.OrdinalIgnoreCase));
                        if (name is null) { continue; }

                        var value = values[name];
                        values.Remove(name);
                        values[argument.Parameter] = argument.Convert is null ? value : argument.Convert(value);
                    }
                }

                // An argument the constructor does not name is still carried by the options (Laguerre RSI's gamma
                // derives from its length), and the builder hands the batch that value.
                var options = builtIn.CreateOptions();
                var carried = new List<string>();
                foreach (var argument in target.Arguments)
                {
                    if (supplied.ContainsKey(argument.Parameter) || defaults.ContainsKey(argument.Parameter)) { continue; }
                    var value = options.GetType().GetProperty(argument.Property)?.GetValue(options);
                    if (value is null) { continue; }
                    supplied[argument.Parameter] = argument.Convert is null ? value : argument.Convert(value);
                    carried.Add(argument.Parameter);
                }

                // A constructor parameter reaches the batch through a carried argument only when the options derive
                // that argument from it (Laguerre RSI's length sets its gamma): the batch value above already holds
                // it. Varying it must then move what the batch is handed, or it is an unverified parameter that
                // stays out of the comparison as before.
                foreach (var name in supplied.Keys.ToList())
                {
                    if (carried.Count == 0 || method.GetParameters().Any(p => p.Name == name) || carried.Contains(name)) { continue; }
                    if (FeedsCarried(constructor, name, supplied, carried, method)) { supplied.Remove(name); }
                }
            }

            foreach (var option in defaults)
            {
                var parameter = method.GetParameters().FirstOrDefault(p => p.Name == option.Key);
                if (parameter is not null && !supplied.ContainsKey(option.Key)
                    && option.Value is not null && parameter.ParameterType.IsInstanceOfType(option.Value))
                {
                    supplied[option.Key] = option.Value;
                }
            }

            if (supplied.Count > 0
                && supplied.Keys.Any(name => method.GetParameters().All(p => p.Name != name)))
            {
                skipped.Add(type.Name);
                continue;
            }

            List<double> theirs;
            try
            {
                var arguments = method.GetParameters()
                    .Select((p, i) => i == 0 ? (object?)Batch()
                        : supplied.TryGetValue(p.Name ?? string.Empty, out var same) ? same : Type.Missing)
                    .ToArray();
                if (method.Invoke(null, arguments) is not StockData result)
                {
                    failed.Add(type.Name + ": Calculate" + builtIn.BatchName + " returned no StockData");
                    continue;
                }

                var key = builtIn.BatchOutput?.ToKey();
                theirs = key is not null && result.OutputValues.TryGetValue(key, out var named)
                    ? named
                    : result.CustomValuesList;
            }
            catch (TargetInvocationException ex)
            {
                failed.Add(type.Name + ": Calculate" + builtIn.BatchName + " threw " + (ex.InnerException ?? ex).GetType().Name);
                continue;
            }

            if (theirs.Count == 0)
            {
                failed.Add(type.Name + ": Calculate" + builtIn.BatchName + " produced no values");
                continue;
            }

            double[] mine;
            try
            {
                using var run = new StockIndicatorBuilder()
                    .ConfigureSource(Bars.From(bars))
                    .ConfigureIndicators(indicator)
                    .BuildAsync().GetAwaiter().GetResult();
                mine = run[indicator].ToArray();
            }
            catch (Exception ex)
            {
                failed.Add(type.Name + ": the builder threw " + ex.GetType().Name + " - " + ex.Message);
                continue;
            }

            compared++;
            if (mine.Length != theirs.Count || mine.Where((x, i) => Math.Abs(x - theirs[i]) > 1e-8).Any())
            {
                diverged.Add(type.Name + (builtIn.BatchOutput?.ToKey() is null ? string.Empty : "." + builtIn.BatchOutput?.ToKey()));
            }
        }

        // A positive control: this must reach most of the library, or its silence means nothing.
        compared.Should().BeGreaterThan(400, "the sweep must actually compare indicators for its result to mean anything");

        var appeared = diverged.Except(KnownDivergences).OrderBy(x => x, StringComparer.Ordinal).ToList();
        var fixedSince = KnownDivergences.Except(diverged).OrderBy(x => x, StringComparer.Ordinal).ToList();

        // A skipped indicator is compared against nothing, so the count of skips is itself a coverage
        // claim and is held here rather than left implicit.
        // An indicator that cannot be paired with its batch is compared against NOTHING, and it is absent
        // rather than failing, so no count of what was compared reveals it. None is in that position: a
        // required argument reaches the batch under its own name or through the arm's declared mapping,
        // so a newcomer here is an indicator whose constructor asks for something its batch cannot take.
        skipped.Should().BeEmpty(
            "an unpaired indicator is verified by nothing: " + string.Join(", ", skipped));

        // Leaving the comparison because a side threw or answered nothing used to look like success.
        failed.Should().BeEmpty("an indicator that cannot be run is not one that matches its batch");
        noBatch.Should().BeEquivalentTo(NoBatch, "a built-in with no v1 Calculate method is compared by nothing here, "
            + "so the set of them is held, and one that gains a batch has to join the comparison");

        appeared.Should().BeEmpty("these indicators stopped matching the series their batch stands for");
        fixedSince.Should().BeEmpty("these now match their batch, so delete them from KnownDivergences");
    }

    /// <summary>
    /// The constructor to build an indicator with, preferring one whose arguments can all be supplied.
    /// </summary>
    /// <remarks>
    /// Taking only all-optional constructors silently skipped 79 of the 844 indicator types, and a skipped
    /// indicator is absent rather than failing, so no count of what WAS compared reveals it. Anything whose
    /// parameters are lengths, multipliers, flags or enums can be built here.
    /// </remarks>
    private static ConstructorInfo? Constructor(Type type) =>
        type.GetConstructors()
            .Where(c => c.GetParameters().All(p => p.IsOptional || Supply(p.ParameterType) is not null))
            .OrderBy(c => c.GetParameters().Count(p => !p.IsOptional))
            .FirstOrDefault();

    private static object?[] Arguments(ConstructorInfo constructor) =>
        constructor.GetParameters()
            .Select(p => p.IsOptional ? p.DefaultValue : Supply(p.ParameterType))
            .ToArray();

    /// <summary>
    /// Whether changing constructor parameter <paramref name="name"/> changes a batch argument carried from the
    /// options, so that the parameter is verified through that argument rather than ignored.
    /// </summary>
    private static bool FeedsCarried(ConstructorInfo constructor, string name, Dictionary<string, object?> supplied,
        List<string> carried, MethodInfo method)
    {
        var parameter = constructor.GetParameters().FirstOrDefault(p => p.Name == name);
        if (parameter is null || supplied[name] is not int value) { return false; }
        var arguments = Arguments(constructor);
        arguments[parameter.Position] = value * 2;
        if (constructor.Invoke(arguments) is not IBuiltInIndicator varied) { return false; }
        var options = varied.CreateOptions();
        if (!BuilderArmTargets.Targets.TryGetValue(options.GetType(), out var arm)) { return false; }
        foreach (var argument in arm.Arguments.Where(a => carried.Contains(a.Parameter)))
        {
            var moved = options.GetType().GetProperty(argument.Property)?.GetValue(options);
            var converted = argument.Convert is null ? moved : argument.Convert(moved);
            if (!Equals(converted, supplied[argument.Parameter])) { return true; }
        }

        return false;
    }

    private static object? Supply(Type type)
    {
        if (type == typeof(int)) { return 14; }
        if (type == typeof(double)) { return 2.0; }
        if (type == typeof(bool)) { return false; }
        if (Nullable.GetUnderlyingType(type) is not null) { return null; }
        if (type.IsEnum) { return Enum.GetValues(type).GetValue(0); }
        if (!type.IsValueType) { return null; }

        return null;
    }

    private static List<Bar> Walk(int count)
    {
        var random = new Random(31);
        var bars = new List<Bar>(count);
        var last = 100d;
        for (var i = 0; i < count; i++)
        {
            var open = last + ((random.NextDouble() - 0.5) * 0.6);
            var close = Math.Max(1, open + ((random.NextDouble() - 0.5) * 1.8));
            bars.Add(new Bar(new DateTime(2021, 1, 4, 14, 30, 0, DateTimeKind.Utc).AddMinutes(i),
                open, Math.Max(open, close) + random.NextDouble(),
                Math.Max(0.01, Math.Min(open, close) - random.NextDouble()), close, random.Next(1000, 400000)));
            last = close;
        }

        return bars;
    }
}