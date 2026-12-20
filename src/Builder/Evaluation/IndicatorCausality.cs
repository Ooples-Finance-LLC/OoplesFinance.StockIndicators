using System.Collections.Concurrent;
using System.Reflection;
using OoplesFinance.StockIndicators.Enums;

namespace OoplesFinance.StockIndicators.Builder;

/// <summary>
/// Marks an indicator or moving average whose published definition is centred: its value at a bar uses bars
/// after it, so it is revised as later bars arrive and must not drive a backtest decision at that bar.
/// </summary>
[AttributeUsage(AttributeTargets.Field, AllowMultiple = false, Inherited = false)]
public sealed class NonCausalAttribute : Attribute
{
    /// <summary>Creates the marker.</summary>
    /// <param name="reason">Which later bars the definition reads, and the source that defines it so.</param>
    public NonCausalAttribute(string reason)
    {
        Reason = reason ?? string.Empty;
    }

    /// <summary>Which later bars the definition reads, and the source that defines it so.</summary>
    public string Reason { get; }
}

/// <summary>
/// Tells whether an indicator or moving average reads bars after the one it reports on.
/// </summary>
/// <remarks>
/// Every other indicator is causal: its value at a bar is final when that bar is, and appending later bars
/// never changes it. <c>IndicatorPrefixStabilityTests</c> holds the whole catalogue to that.
/// </remarks>
public static class IndicatorCausality
{
    private static readonly ConcurrentDictionary<Enum, string?> Reasons = new();

    /// <summary>True when the indicator's published definition reads later bars.</summary>
    public static bool IsNonCausal(IndicatorName name) => Reason(name) is not null;

    /// <summary>True when the moving average's published definition reads later bars.</summary>
    public static bool IsNonCausal(MovingAvgType average) => Reason(average) is not null;

    /// <summary>Why the indicator reads later bars, or null when it does not.</summary>
    public static string? NonCausalReason(IndicatorName name) => Reason(name);

    /// <summary>Why the moving average reads later bars, or null when it does not.</summary>
    public static string? NonCausalReason(MovingAvgType average) => Reason(average);

    private static string? Reason(Enum value) => Reasons.GetOrAdd(value, v =>
        v.GetType().GetField(v.ToString(), BindingFlags.Public | BindingFlags.Static)?
            .GetCustomAttribute<NonCausalAttribute>()?.Reason);
}
