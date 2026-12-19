using OoplesFinance.StockIndicators.Indicators;

namespace OoplesFinance.StockIndicators.Builder.Specs;

/// <summary>
/// Options carrying parameters that only the batch calculation and its stateful equivalent read.
/// </summary>
/// <remarks>
/// The fused, values-bar and verified fast paths were written against the batch defaults of these
/// parameters. While every one of them is at its default those paths give the batch's values; once
/// any is not, the indicator must take a path that reads it, or the argument would be ignored.
/// </remarks>
internal interface IBatchKnobs
{
    /// <summary>Whether every batch-only parameter still has the batch's default.</summary>
    bool KnobsAtDefaults { get; }
}

internal static class BatchKnobs
{
    /// <summary>Whether this options value sets a batch-only parameter away from its default.</summary>
    internal static bool AwayFromDefaults(IIndicatorSpecOptions? options) => options is IBatchKnobs { KnobsAtDefaults: false };

    /// <summary>Whether any indicator in these graphs, sources and components included, sets one.</summary>
    internal static bool AwayFromDefaults(IEnumerable<IIndicator> indicators)
    {
        foreach (var indicator in indicators)
        {
            if (indicator is IBuiltInIndicator builtIn && AwayFromDefaults(builtIn.CreateOptions())) return true;
            if (indicator.Source is { } source && AwayFromDefaults(new[] { source })) return true;
            if (AwayFromDefaults(indicator.Components)) return true;
        }

        return false;
    }
}
