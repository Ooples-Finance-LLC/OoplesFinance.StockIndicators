using System.Reflection;
using OoplesFinance.StockIndicators.Builder.Specs;
using OoplesFinance.StockIndicators.Enums;
using OoplesFinance.StockIndicators.Indicators;
using OoplesFinance.StockIndicators.Models;

namespace OoplesFinance.StockIndicators.Tests.Unit.ModelsTests;

/// <summary>
/// An options property marked "Has no effect" can still be set wherever a spec is built from its options type.
/// Every such property, on every options type, is varied over extreme values with the rest of the options
/// held at the indicator's defaults, and the fast path and the stateful route must keep every output bit.
/// </summary>
public sealed class InertSpecOptionsTests
{
    private static readonly int[] Ints = [int.MinValue, -1, 0, 1, 7, 65, int.MaxValue];
    private static readonly double[] Doubles = [double.MinValue, -1, 0, double.Epsilon, 0.5, 2, 1000, double.MaxValue];
    private static readonly MovingAvgType[] Averages = [(MovingAvgType)0, MovingAvgType.SimpleMovingAverage,
        MovingAvgType.ExponentialMovingAverage, MovingAvgType.WeightedMovingAverage, (MovingAvgType)int.MaxValue];

    private static bool IsInert(PropertyInfo property) => property.GetCustomAttributes<ObsoleteAttribute>()
        .Any(attribute => attribute.Message is not null && attribute.Message.Contains("Has no effect"));

    // The indicator each options type stands for, read from the generated types: a built-in built with its
    // defaults names its batch and builds the options its defaults give.
    private static readonly Lazy<Dictionary<Type, (IndicatorName Name, IIndicatorSpecOptions Defaults)>> Owners = new(() =>
    {
        var owners = new Dictionary<Type, (IndicatorName, IIndicatorSpecOptions)>();
        foreach (var type in typeof(IndicatorBase).Assembly.GetTypes()
                     .Where(t => !t.IsAbstract && typeof(IBuiltInIndicator).IsAssignableFrom(t)))
        {
            // The current constructor; a required length or multiplier takes a typical value.
            var ctor = type.GetConstructors()
                .Where(c => c.GetCustomAttribute<ObsoleteAttribute>() is null)
                .OrderBy(c => c.GetParameters().Length).FirstOrDefault();
            if (ctor is null)
            {
                continue;
            }

            var arguments = ctor.GetParameters().Select(p => p.HasDefaultValue ? p.DefaultValue
                : p.ParameterType == typeof(int) ? 14
                : p.ParameterType == typeof(double) ? 2d
                : p.ParameterType.IsValueType ? Activator.CreateInstance(p.ParameterType)
                : null).ToArray();
            var indicator = (IBuiltInIndicator)ctor.Invoke(arguments);
            var options = indicator.CreateOptions();
            owners.TryAdd(options.GetType(), (indicator.BatchName, options));
        }

        return owners;
    });

    public static TheoryData<string, string> InertProperties()
    {
        var data = new TheoryData<string, string>();
        foreach (var type in typeof(IIndicatorSpecOptions).Assembly.GetTypes()
                     .Where(t => !t.IsAbstract && typeof(IIndicatorSpecOptions).IsAssignableFrom(t))
                     .OrderBy(t => t.Name, StringComparer.Ordinal))
        {
            foreach (var property in type.GetProperties().Where(IsInert))
            {
                data.Add(type.Name, property.Name);
            }
        }

        return data;
    }

    [Fact]
    public void EveryInertOptionBelongsToAnIndicatorThisSuiteCanBuild()
    {
        var unowned = InertProperties().Select(row => (string)row[0]).Distinct()
            .Where(name => !Owners.Value.Keys.Any(type => type.Name == name)).ToList();
        unowned.Should().BeEmpty("an inert option with no indicator to build it from is checked by nothing");
    }

    [Theory]
    [MemberData(nameof(InertProperties))]
    public void AnInertOptionKeepsEveryOutputBit(string optionsType, string property)
    {
        var (type, (name, defaults)) = Owners.Value.Select(pair => (pair.Key, pair.Value)).Single(pair => pair.Key.Name == optionsType);
        // The widest constructor that takes the option; some keep it only on a narrower legacy overload.
        bool Takes(ParameterInfo p) => string.Equals(p.Name, property, StringComparison.OrdinalIgnoreCase);
        var ctor = type.GetConstructors().Where(c => c.GetParameters().Any(Takes))
            .OrderByDescending(c => c.GetParameters().Length).FirstOrDefault();
        ctor.Should().NotBeNull("{0}.{1} must be settable through a constructor, or nothing can give it", optionsType, property);
        if (ctor is null)
        {
            return;
        }

        var parameters = ctor.GetParameters();
        var slot = Array.FindIndex(parameters, Takes);

        // Every other slot keeps the value the indicator's defaults give it.
        var baseline = parameters.Select(p => type.GetProperty(p.Name ?? string.Empty,
                BindingFlags.Public | BindingFlags.Instance | BindingFlags.IgnoreCase)?.GetValue(defaults)
            ?? (p.HasDefaultValue ? p.DefaultValue : null)).ToArray();
        IEnumerable<object> values = parameters[slot].ParameterType == typeof(int) ? Ints.Cast<object>()
            : parameters[slot].ParameterType == typeof(double) ? Doubles.Cast<object>()
            : parameters[slot].ParameterType == typeof(MovingAvgType) ? Averages.Cast<object>()
            : throw new InvalidOperationException($"{optionsType}.{property} has a type this suite does not vary.");

        var options = values.Select(value =>
        {
            var arguments = (object?[])baseline.Clone();
            arguments[slot] = value;
            return (IIndicatorSpecOptions)ctor.Invoke(arguments);
        }).Prepend(defaults).ToArray();

        var bars = Series(160);
        // The McClellan Oscillator reads net advances, never the bars; the close stands in for that series.
        InertOptionCheck.OptionsAgree(name, options, bars, name == IndicatorName.McClellanOscillator
            ? (Action<StockData>)(data => data.CustomValuesList = bars.Select(b => b.Close).ToList())
            : null,
            // ZigZag has no streaming state; a spec runs it on the fast path alone.
            stateful: name != IndicatorName.ZigZag);
    }

    private static Bar[] Series(int count) => Enumerable.Range(0, count).Select(i =>
    {
        var c = 50 + 8 * Math.Sin(i * 0.21) + 3 * Math.Sin(i * 1.3) + i * 0.05;
        var h = c + 1 + Math.Abs(Math.Sin(i * 0.9));
        var l = c - 1 - Math.Abs(Math.Cos(i * 0.6));
        var o = (h + l) / 2 + 0.3 * Math.Sin(i * 2.3);
        return new Bar(new DateTime(2021, 1, 4).AddDays(i), o, h, l, c, 1000 + 300 * Math.Sin(i * 0.37));
    }).ToArray();
}
