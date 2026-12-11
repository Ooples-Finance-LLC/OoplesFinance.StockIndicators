using Number = OoplesFinance.StockIndicators.Helpers.PeriodicChannelWindow.Number;
using Radical = OoplesFinance.StockIndicators.Helpers.VolatilityAverageWindow.Radical;

namespace OoplesFinance.StockIndicators.Tests.Unit.ModelsTests;

/// <summary>
/// A radical comparison bounds each term at 2^-64 first. A term too small for that grid has a zero integer quotient,
/// and its lower root bound must be 0 without calling the integer root: on .NET Framework that root falls back to
/// Newton's iteration, which divides by zero for a zero radicand.
/// </summary>
/// <remarks>
/// Compiled into the net10.0 test project and, through tests/ExactIntegerFrameworks, for net8.0 and net48, which runs
/// the library's net461 build and so the Newton fallback.
/// </remarks>
public sealed class RadicalZeroQuotientTests
{
    [Fact]
    public void Terms_below_the_first_bound_grid_compare_without_a_zero_root()
    {
        // double.Epsilon squared, scaled by 2^128, is far below one unit, so its bound quotient is exactly zero.
        var tiny = Radical.Of(Number.Of(double.Epsilon));
        var rootTwo = Radical.QuotientRoot(Number.Of(2), Number.Of(2));
        Assert.Equal(1, (tiny + rootTwo).Compare(default));
        Assert.Equal(-1, (tiny - rootTwo).Compare(default));
        Assert.Equal(-1, (rootTwo + tiny).Times(Number.Of(-1)).Compare(default));
        // Tiny irrational terms (epsilon / sqrt(2), epsilon / sqrt(3)) keep a zero quotient at every early precision.
        // Together they are far below the exact 2^-64 grid unit, so the difference is negative. A zero quotient
        // bounded below by anything but 0 would put the lower bound at 1 + 1 - 1 units and report it positive.
        var tinyTwo = Radical.QuotientRoot(Number.Of(double.Epsilon), Number.Of(2));
        var tinyThree = Radical.QuotientRoot(Number.Of(double.Epsilon), Number.Of(3));
        var unit = Radical.Of(Number.Of(Math.Pow(2, -64)));
        Assert.Equal(-1, (tinyTwo + tinyThree - unit).Compare(default));
        Assert.Equal(1, (unit - tinyTwo - tinyThree).Compare(default));
        Assert.Equal(1, (Radical.Of(Number.Of(1)) + tinyTwo).Compare(default));
        Assert.Equal(-1, (tinyTwo - Radical.Of(Number.Of(double.Epsilon))).Compare(default));
    }
}
