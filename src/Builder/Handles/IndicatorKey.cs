using OoplesFinance.StockIndicators.Builder.Specs;
using OoplesFinance.StockIndicators.Enums;

namespace OoplesFinance.StockIndicators.Builder;

/// <summary>
/// Named label for looking one of a builder's indicator handles up again.
/// </summary>
/// <remarks>
/// <para>
/// The label is the caller's, not the resolver's: <c>StockIndicatorBuilder.AddIndicator</c> stores it against
/// the handle and never consults it when computing anything. It still has to tell one handle of an indicator
/// from another, though - a MACD line and its signal line are two handles of one indicator, and a label that
/// could not separate them would have the second quietly overwrite the first.
/// </para>
/// <para>
/// It used to carry a positional output slot for that, and then the published key as a string. The slots ran
/// out, so they could not name every output (issue #219), and the string could name an output the indicator
/// does not publish. It now carries an <see cref="IndicatorOutput"/>, and refuses one the indicator does not
/// publish when the label is made.
/// </para>
/// </remarks>
public readonly struct IndicatorKey : IEquatable<IndicatorKey>
{
    /// <summary>Labels an indicator, or one of its published outputs.</summary>
    /// <exception cref="ArgumentException">The indicator does not publish <paramref name="output"/>.</exception>
    public IndicatorKey(IndicatorName name, IndicatorOutput? output = null)
    {
        if (output is { } named)
        {
            IndicatorSpec.RequirePublished(name, named, nameof(output));
        }

        Name = name;
        Output = output;
    }

    public IndicatorName Name { get; }

    /// <summary>The published output this label stands for, or null for the indicator's own series.</summary>
    public IndicatorOutput? Output { get; }

    /// <summary>The published key, as the string it used to be.</summary>
    [System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
    [System.Obsolete("Read Output, an IndicatorOutput; Output?.ToKey() gives the published key.", true)]
    public string? OutputKey => Output?.ToKey();

    /// <summary>The label for an output written as its published key, as callers compiled before the enum did.</summary>
    /// <remarks>
    /// Kept so a binary compiled against the string signature still binds; a null key is the indicator's own
    /// series, as it was. Has no default, so a call naming only the indicator picks the enum constructor.
    /// </remarks>
    /// <exception cref="ArgumentException">No indicator publishes the key, or this one does not.</exception>
    [System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
    [System.Obsolete("Pass an IndicatorOutput: new IndicatorKey(name, IndicatorOutput.X).", true)]
    public IndicatorKey(IndicatorName name, string outputKey)
        : this(name, outputKey is null ? null : IndicatorSpec.ParseLegacyKey(outputKey, nameof(outputKey)))
    {
    }

    /// <inheritdoc cref="IndicatorKey(IndicatorName, IndicatorOutput?)"/>
    public static IndicatorKey From(IndicatorName name, IndicatorOutput? output = null)
    {
        return new IndicatorKey(name, output);
    }

    /// <inheritdoc cref="IndicatorKey(IndicatorName, string)"/>
    [System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
    [System.Obsolete("Pass an IndicatorOutput: IndicatorKey.From(name, IndicatorOutput.X).", true)]
    public static IndicatorKey From(IndicatorName name, string outputKey)
    {
        return new IndicatorKey(name, outputKey is null ? null : IndicatorSpec.ParseLegacyKey(outputKey, nameof(outputKey)));
    }

    // Common built-in labels for convenience
    public static IndicatorKey Sma => new(IndicatorName.SimpleMovingAverage);
    public static IndicatorKey Rsi => new(IndicatorName.RelativeStrengthIndex);
    public static IndicatorKey Macd => new(IndicatorName.MovingAverageConvergenceDivergence, IndicatorOutput.Macd);
    public static IndicatorKey MacdSignal => new(IndicatorName.MovingAverageConvergenceDivergence, IndicatorOutput.Signal);
    public static IndicatorKey MacdHistogram => new(IndicatorName.MovingAverageConvergenceDivergence, IndicatorOutput.Histogram);
    public static IndicatorKey BollingerUpper => new(IndicatorName.BollingerBands, IndicatorOutput.UpperBand);
    public static IndicatorKey BollingerMiddle => new(IndicatorName.BollingerBands, IndicatorOutput.MiddleBand);
    public static IndicatorKey BollingerLower => new(IndicatorName.BollingerBands, IndicatorOutput.LowerBand);

    public bool Equals(IndicatorKey other)
    {
        return Name == other.Name && Output == other.Output;
    }

    public override bool Equals(object? obj)
    {
        return obj is IndicatorKey other && Equals(other);
    }

    public override int GetHashCode()
    {
        unchecked
        {
            var hash = 17;
            hash = (hash * 31) + (int)Name;
            hash = (hash * 31) + (Output is { } output ? (int)output + 1 : 0);
            return hash;
        }
    }

    public override string ToString()
    {
        return Output is { } output ? $"{Name}/{output.ToKey()}" : Name.ToString();
    }

    public static bool operator ==(IndicatorKey left, IndicatorKey right)
    {
        return left.Equals(right);
    }

    public static bool operator !=(IndicatorKey left, IndicatorKey right)
    {
        return !left.Equals(right);
    }
}
