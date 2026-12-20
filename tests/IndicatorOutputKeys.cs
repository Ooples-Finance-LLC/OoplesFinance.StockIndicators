using OoplesFinance.StockIndicators.Builder;
using OoplesFinance.StockIndicators.Enums;

namespace OoplesFinance.StockIndicators.Tests.Unit;

/// <summary>
/// Turns a published key back into the <see cref="IndicatorOutput"/> member that stands for it.
/// </summary>
/// <remarks>
/// The references these tests compare against publish their series in dictionaries keyed the way a calculation
/// publishes them, so a test walking those keys has strings in hand. A key no indicator publishes fails the test
/// here rather than becoming some other member.
/// </remarks>
internal static class IndicatorOutputKeys
{
    /// <summary>The member published under <paramref name="key"/>.</summary>
    /// <exception cref="ArgumentException">No indicator publishes <paramref name="key"/>.</exception>
    internal static IndicatorOutput Output(string key) =>
        IndicatorOutputExtensions.TryParseKey(key, out var output)
            ? output
            : throw new ArgumentException($"No indicator publishes an output named '{key}'.", nameof(key));

    /// <summary>The member published under <paramref name="key"/>, or null for the indicator's own series.</summary>
    internal static IndicatorOutput? OutputOrNull(string? key) => key is null ? null : Output(key);

    /// <summary>The keys <paramref name="name"/> publishes its outputs under, in publication order.</summary>
    internal static string[] PublishedKeys(IndicatorName name) =>
        GeneratedIndicatorOutputs.OutputsFor(name).Select(output => output.ToKey()).ToArray();
}
