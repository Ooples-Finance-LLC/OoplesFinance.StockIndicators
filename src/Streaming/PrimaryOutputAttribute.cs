using System;

namespace OoplesFinance.StockIndicators.Streaming;

/// <summary>
/// Names the output a streaming state's <see cref="StreamingIndicatorStateResult.Value"/> is.
/// </summary>
/// <remarks>
/// <para>
/// A state publishes a set of named outputs and, separately, one value. Until this was declared, which
/// output that value is was implicit - a reader had to open <c>Update</c> to find out, and nothing stopped a
/// state returning a value that none of its outputs contain. Every state now says it, and
/// <c>PrimaryOutputTests</c> checks, on every bar of the fixture, that the value IS that output.
/// </para>
/// <para>
/// The output is an <see cref="IndicatorOutput"/> member, generated from the keys the calculations publish, so
/// a key that no indicator publishes does not compile. That it is one THIS state publishes is what the test
/// checks; the analyzer (SI0005) is what makes a missing declaration impossible to compile.
/// </para>
/// </remarks>
[AttributeUsage(AttributeTargets.Class, Inherited = false, AllowMultiple = false)]
public sealed class PrimaryOutputAttribute : Attribute
{
    /// <summary>Declares the output the state's value is.</summary>
    /// <param name="output">An output the state publishes.</param>
    /// <exception cref="ArgumentOutOfRangeException">Thrown when the value is not a member of the enum.</exception>
    public PrimaryOutputAttribute(IndicatorOutput output)
    {
        // A cast number compiles; refused here rather than when ToKey first reads it.
        if (!Enum.IsDefined(typeof(IndicatorOutput), output))
            throw new ArgumentOutOfRangeException(nameof(output), output, "Not an indicator output.");
        Output = output;
    }

    /// <summary>The constructor that took the output as a string.</summary>
    /// <remarks>Kept, hidden and refused at compile time, so a declaration written for it says what to write.</remarks>
    [System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
    [Obsolete("Name the output with IndicatorOutput: [PrimaryOutput(IndicatorOutput.X)].", true)]
    public PrimaryOutputAttribute(string outputKey)
        : this(OoplesFinance.StockIndicators.Builder.Specs.IndicatorSpec.ParseLegacyKey(outputKey, nameof(outputKey)))
    {
    }

    /// <summary>The output the state's value is.</summary>
    public IndicatorOutput Output { get; }

    /// <summary>The published key the state's value is, as the string it used to be.</summary>
    [System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
    [Obsolete("Read Output, an IndicatorOutput; Output.ToKey() gives the published key.", true)]
    public string OutputKey => Output.ToKey();
}
