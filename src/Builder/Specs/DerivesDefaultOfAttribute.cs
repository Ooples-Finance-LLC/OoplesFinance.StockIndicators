namespace OoplesFinance.StockIndicators.Builder.Specs;

/// <summary>
/// Marks an option whose only role on the batch path is to derive the defaults of other options, which are
/// the ones handed to the batch indicator. It reaches the batch through them.
/// </summary>
[AttributeUsage(AttributeTargets.Property, AllowMultiple = false, Inherited = false)]
internal sealed class DerivesDefaultOfAttribute : Attribute
{
    public DerivesDefaultOfAttribute(params string[] properties) => Properties = properties;

    /// <summary>The options whose unset value this one derives.</summary>
    public IReadOnlyList<string> Properties { get; }
}
