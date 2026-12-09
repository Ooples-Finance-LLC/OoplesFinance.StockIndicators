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
    public PrimaryOutputAttribute(IndicatorOutput output)
    {
        Output = output;
    }

    /// <summary>The output the state's value is.</summary>
    public IndicatorOutput Output { get; }
}
