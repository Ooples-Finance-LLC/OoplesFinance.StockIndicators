using System.Collections.Generic;

namespace OoplesFinance.StockIndicators.Helpers;

/// <summary>What the McClellan Oscillator reads, and where the computation it used to do went.</summary>
internal static class McClellanBreadth
{
    internal const string NeedsNetAdvances =
        "The McClellan Oscillator reads daily net advances - advancing less declining issues across a market - which "
        + "one instrument's prices cannot give. Pass that series as its input (Of(netAdvances) in the builder, or "
        + "StockData.CustomValuesList for a batch call), or use McClellanBreadthProxy for the single-instrument "
        + "computation this indicator used to do. See MIGRATION.md.";

    internal const string MultMoved =
        "mult scaled the single-instrument computation, which is now CalculateMcClellanBreadthProxy. The McClellan "
        + "Oscillator reads net advances and has no mult. See MIGRATION.md.";

    /// <summary>
    /// Refuses a McClellan Oscillator anywhere in <paramref name="root"/>'s graph that reads no selected series,
    /// since it would otherwise read the instrument's own closes, which are prices, not net advances.
    /// </summary>
    /// <exception cref="ArgumentException">Thrown when one reads no selected series.</exception>
    internal static void RequireNetAdvances(Indicators.IIndicator root, string parameterName)
    {
        var seen = new HashSet<Indicators.IIndicator>(ReferenceComparer.Instance);
        var pending = new Stack<Indicators.IIndicator>();
        pending.Push(root);
        while (pending.Count > 0)
        {
            var indicator = pending.Pop();
            if (!seen.Add(indicator)) continue;
            if (indicator is Indicators.McClellanOscillator && indicator.Source is null)
                throw new ArgumentException(NeedsNetAdvances, parameterName);
            if (indicator.Source is { } source) pending.Push(source);
            foreach (var component in indicator.Components) pending.Push(component);
        }
    }

    private sealed class ReferenceComparer : IEqualityComparer<Indicators.IIndicator>
    {
        internal static readonly ReferenceComparer Instance = new();
        public bool Equals(Indicators.IIndicator? x, Indicators.IIndicator? y) => ReferenceEquals(x, y);
        public int GetHashCode(Indicators.IIndicator obj) => System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(obj);
    }

    internal const string StateMultMoved =
        "mult scaled the single-instrument computation, which is now McClellanBreadthProxyState. The McClellan "
        + "Oscillator reads net advances and has no mult. See MIGRATION.md.";
}
