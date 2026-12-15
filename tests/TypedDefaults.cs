using System.Reflection;
using OoplesFinance.StockIndicators.Builder;
using OoplesFinance.StockIndicators.Indicators;

namespace OoplesFinance.StockIndicators.Tests.Unit;

/// <summary>
/// Each batch indicator at its default parameters, as the typed indicator that publishes the batch's own
/// primary series.
/// </summary>
/// <remarks>
/// Discovery rather than a list: a typed indicator is covered the moment it is emitted. Where several typed
/// indicators publish the same batch's primary series (aliases), the first by name stands for it.
/// </remarks>
internal static class TypedDefaults
{
    /// <summary>Per batch indicator, the typed indicator type that publishes its primary series.</summary>
    internal static readonly IReadOnlyDictionary<IndicatorName, Type> PrimaryTypes = typeof(IIndicator).Assembly.GetTypes()
        .Where(t => t is { IsClass: true, IsAbstract: false, IsPublic: true } && typeof(IIndicator).IsAssignableFrom(t))
        .Select(t => (Type: t, Indicator: Create(t) as IBuiltInIndicator))
        .Where(x => x.Indicator is { BatchOutput: null })
        .OrderBy(x => x.Type.Name, StringComparer.Ordinal)
        .GroupBy(x => x.Indicator is { } builtIn ? builtIn.BatchName : IndicatorName.None)
        .Where(g => g.Key != IndicatorName.None)
        .ToDictionary(g => g.Key, g => g.First().Type);

    /// <summary>The bars of a ticker list, in order.</summary>
    internal static IBarSource BarsOf(IEnumerable<TickerData> data) =>
        Bars.From(data, t => new Bar(t.Date, t.Open, t.High, t.Low, t.Close, t.Volume));

    /// <summary>The series an indicator publishes as its own: the primary output when it publishes several.</summary>
    internal static IIndicatorOutput Primary(IIndicator indicator) =>
        indicator is IPrimaryOutputIndicator primary ? primary.PrimaryOutput : indicator.Outputs[0];

    /// <summary>A new typed indicator for the batch indicator at its default parameters; null when none exists.</summary>
    internal static IIndicator? Default(IndicatorName name) =>
        PrimaryTypes.TryGetValue(name, out var type) ? Create(type) : null;

    /// <summary>
    /// Runs the batch indicator at its default parameters over the bars and returns its primary series; null
    /// when no typed indicator publishes it.
    /// </summary>
    internal static async Task<double[]?> RunDefaultAsync(IndicatorName name, IBarSource bars)
    {
        if (Default(name) is not { } indicator)
            return null;

        using var run = await new StockIndicatorBuilder().ConfigureSource(bars).ConfigureIndicators(indicator).BuildAsync();
        return run[Primary(indicator)].ToArray();
    }

    // A type whose every constructor parameter has a default is buildable at its defaults; any other type is
    // not a default-parameter indicator.
    private static IIndicator? Create(Type type)
    {
        var constructor = type.GetConstructors().FirstOrDefault(c => c.GetParameters().All(p => p.IsOptional));
        if (constructor is null)
            return null;

        return constructor.Invoke(constructor.GetParameters().Select(p => p.DefaultValue).ToArray()) as IIndicator;
    }
}
