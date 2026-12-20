using OoplesFinance.StockIndicators.Builder;
using OoplesFinance.StockIndicators.Enums;
using OoplesFinance.StockIndicators.Models;

namespace OoplesFinance.StockIndicators.Tests.Unit.IntegrationTests;

/// <summary>
/// Integration tests for all v2 indicators to verify they handle edge cases correctly.
/// Tests include minimum bars, NaN/Infinity checks, and constant data handling.
/// </summary>
public sealed class V2IndicatorEdgeCaseTests
{
    // Methods to exclude from indicator testing (utility methods, not indicators)
    private static readonly HashSet<string> ExcludedMethods = new(StringComparer.Ordinal)
    {
        // Utility methods
        "Price", "High", "Low", "Volume", "Open", "Close", "Typical",
        "Formula", "Calculate", "StdDev", "GetType", "ToString", "Equals", "GetHashCode",
        // Methods with naming issues
        "LCLeastSquaresMovingAverage1", "HMA3", "MovingAverageConvergenceDivergence4",
        "PercentagePriceOscillator4",
        // Multi-stock comparison indicators that require a secondary StockData parameter
        // (catalog generation doesn't support these properly)
        "ComparePriceMomentumOscillator", "KaufmanStressIndicator", "RelativeNormalizedVolatility",
        "RelativeStrength3DIndicator", "RSMKIndicator", "SectorRotationModel"
    };

    /// <summary>
    /// Creates test data with the specified number of bars.
    /// </summary>
    private static List<TickerData> CreateTestData(int count, double basePrice = 100.0, double volatility = 0.02)
    {
        var data = new List<TickerData>(count);
        var random = new Random(42); // Fixed seed for reproducibility
        var currentPrice = basePrice;
        var baseDate = new DateTime(2024, 1, 1);

        for (int i = 0; i < count; i++)
        {
            var change = (random.NextDouble() - 0.5) * 2 * volatility;
            currentPrice *= (1 + change);

            var high = currentPrice * (1 + random.NextDouble() * 0.01);
            var low = currentPrice * (1 - random.NextDouble() * 0.01);
            var open = low + (high - low) * random.NextDouble();
            var close = low + (high - low) * random.NextDouble();
            var volume = 1000000 + random.NextDouble() * 500000;

            data.Add(new TickerData
            {
                Date = baseDate.AddDays(i),
                Open = open,
                High = high,
                Low = low,
                Close = close,
                Volume = volume
            });
        }

        return data;
    }

    /// <summary>
    /// Creates test data with constant values (no volatility).
    /// </summary>
    private static List<TickerData> CreateConstantData(int count, double price = 100.0, double volume = 1000000)
    {
        var data = new List<TickerData>(count);
        var baseDate = new DateTime(2024, 1, 1);

        for (int i = 0; i < count; i++)
        {
            data.Add(new TickerData
            {
                Date = baseDate.AddDays(i),
                Open = price,
                High = price,
                Low = price,
                Close = price,
                Volume = volume
            });
        }

        return data;
    }

    /// <summary>
    /// Gets all indicator names from the IndicatorName enum (excluding None).
    /// </summary>
    private static IEnumerable<IndicatorName> GetAllIndicatorNames()
    {
        return Enum.GetValues<IndicatorName>().Where(x => x != IndicatorName.None);
    }

    /// <summary>
    /// Indicators the streaming engine cannot have a state for, rather than merely lacking one.
    /// </summary>
    /// <remarks>
    /// These sweeps build a streaming state for every indicator they enumerate, so an indicator that cannot
    /// have one has to be named here. It is deliberately not the <see cref="ExcludedMethods"/> list, which
    /// holds utility methods and multi-series indicators: an indicator named here is a real indicator that
    /// the batch engine computes.
    ///
    /// The zig zag knows a turning point only once the price has moved far enough past it, and recognising
    /// one rewrites every bar back to the turning point before it. A streaming engine has already published
    /// those bars and cannot take them back, so there is no state to build and none is expected.
    /// </remarks>
    private static readonly HashSet<string> NoStreamingState = new(StringComparer.Ordinal)
    {
        "ZigZag"
    };

    /// <summary>
    /// Every batch indicator a typed indicator publishes at its default parameters, in name order.
    /// </summary>
    private static IEnumerable<IndicatorName> GetIndicatorNames()
    {
        return TypedDefaults.PrimaryTypes.Keys
            .Where(name => !ExcludedMethods.Contains(name.ToString()) &&
                           !NoStreamingState.Contains(name.ToString()))
            .OrderBy(name => name.ToString(), StringComparer.Ordinal);
    }

    /// <summary>
    /// Checks if an error is a "not supported" or parameter mismatch error that should be ignored.
    /// </summary>
    private static bool IsExpectedConfigurationError(string message)
    {
        return message.Contains("is not supported") ||
               message.Contains("Too many parameters") ||
               message.Contains("doesn't have a single output") ||
               message.Contains("Unknown series handle") ||
               message.Contains("Expected at most");
    }

    #region Core V2 Indicator Tests

    /// <summary>
    /// Tests a representative set of v2 indicators with minimum bars.
    /// This is more efficient than testing all 759 indicators via Theory.
    /// </summary>
    [Fact]
    public async Task CoreV2Indicators_WithMinimumBars_ShouldWork()
    {
        // Test representative indicators from different categories that exist in the catalog
        var coreIndicators = new[]
        {
            // Trend indicators
            "AdaptiveMovingAverage",
            "ArnaudLegouxMovingAverage",
            "TriangularMovingAverage",
            // Momentum indicators
            "RelativeMomentumIndex",
            "AbsolutePriceOscillator",
            "ChaikinOscillator",
            // Volatility indicators
            "BollingerBandsWidth",
            "ChaikinVolatility",
            // Volume indicators
            "AccumulationDistributionLine",
            "ChaikinMoneyFlow",
            // Oscillators
            "StochasticFastOscillator",
            "CommoditySelectionIndex",
            "DirectionalTrendIndex"
        };

        var data = CreateTestData(20);
        var bars = TypedDefaults.BarsOf(data);
        var failures = new List<string>();

        foreach (var indicatorName in coreIndicators)
        {
            try
            {
                if (!Enum.TryParse<IndicatorName>(indicatorName, out var name) || !TypedDefaults.PrimaryTypes.ContainsKey(name))
                {
                    failures.Add($"{indicatorName}: Indicator not found");
                    continue;
                }

                var buffer = await TypedDefaults.RunDefaultAsync(name, bars);

                if (buffer is not null)
                {
                    // Some indicators may have warmup periods that result in fewer values
                    // Just check we got some output without crashing
                    if (buffer.Length == 0)
                    {
                        failures.Add($"{indicatorName}: No output values produced");
                    }
                }
            }
            catch (Exception ex)
            {
                var innerMessage = ex.InnerException?.Message ?? ex.Message;
                if (IsExpectedConfigurationError(innerMessage))
                {
                    continue;
                }
                failures.Add($"{indicatorName}: {innerMessage}");
            }
        }

        failures.Should().BeEmpty($"Core indicators should work:\n{string.Join("\n", failures)}");
    }

    #endregion

    #region Batch All Indicators Test

    [Fact]
    public async Task AllV2Indicators_WithMinimumBars_ShouldNotCrash()
    {
        // This test runs all v2 indicators with 2 bars to verify none crash
        var data = CreateTestData(2);
        var bars = TypedDefaults.BarsOf(data);
        var names = GetIndicatorNames().ToList();
        var failures = new List<string>();
        var skipped = 0;

        foreach (var name in names)
        {
            try
            {
                var buffer = await TypedDefaults.RunDefaultAsync(name, bars);

                if (buffer is not null)
                {
                    _ = buffer.Length;
                }
            }
            catch (Exception ex)
            {
                var innerMessage = ex.InnerException?.Message ?? ex.Message;
                // Skip expected configuration errors (indicator not supported, parameter mismatch, etc.)
                if (IsExpectedConfigurationError(innerMessage))
                {
                    skipped++;
                    continue;
                }
                failures.Add($"{name}: {innerMessage}");
            }
        }

        // Report skipped count for visibility
        skipped.Should().BeLessThan(names.Count, "Not all indicators should be skipped");
        failures.Should().BeEmpty($"The following indicators crashed with 2 bars:\n{string.Join("\n", failures)}");
    }

    [Fact]
    public async Task AllV2Indicators_With100Bars_ShouldProduceValidValues()
    {
        // This test runs all v2 indicators with 100 bars and verifies no NaN/Infinity after warmup
        var data = CreateTestData(100);
        var bars = TypedDefaults.BarsOf(data);
        var names = GetIndicatorNames().ToList();
        var failures = new List<string>();
        var skipped = 0;
        var successful = 0;

        foreach (var name in names)
        {
            try
            {
                var buffer = await TypedDefaults.RunDefaultAsync(name, bars);

                if (buffer is not null)
                {
                    var values = buffer.ToList();

                    // Check for NaN/Infinity after warmup (last 50 bars)
                    var hasInvalidValues = false;
                    for (int i = 50; i < values.Count; i++)
                    {
                        if (double.IsNaN(values[i]))
                        {
                            failures.Add($"{name}: NaN at index {i}");
                            hasInvalidValues = true;
                            break;
                        }
                        if (double.IsInfinity(values[i]))
                        {
                            failures.Add($"{name}: Infinity at index {i}");
                            hasInvalidValues = true;
                            break;
                        }
                    }
                    if (!hasInvalidValues)
                    {
                        successful++;
                    }
                }
                else
                {
                    successful++; // No handle means no values to check
                }
            }
            catch (Exception ex)
            {
                var innerMessage = ex.InnerException?.Message ?? ex.Message;
                // Skip expected configuration errors
                if (IsExpectedConfigurationError(innerMessage))
                {
                    skipped++;
                    continue;
                }
                failures.Add($"{name}: Exception - {innerMessage}");
            }
        }

        // Should have tested at least some indicators successfully
        successful.Should().BeGreaterThan(0, "At least some indicators should work");
        failures.Should().BeEmpty($"The following indicators produced invalid values:\n{string.Join("\n", failures)}");
    }

    #endregion

    #region Specific Edge Cases

    [Fact]
    public async Task V2Indicators_WithSingleBar_ShouldNotThrow()
    {
        // Extreme edge case: single bar
        var data = CreateTestData(1);
        var bars = TypedDefaults.BarsOf(data);
        var names = GetIndicatorNames().Take(50).ToList(); // Test first 50 indicators
        var failures = new List<string>();

        foreach (var name in names)
        {
            try
            {
                var buffer = await TypedDefaults.RunDefaultAsync(name, bars);

                if (buffer is not null)
                {
                    _ = buffer.Length;
                }
            }
            catch (Exception ex)
            {
                var innerMessage = ex.InnerException?.Message ?? ex.Message;
                if (IsExpectedConfigurationError(innerMessage))
                {
                    continue;
                }
                failures.Add($"{name}: {innerMessage}");
            }
        }

        failures.Should().BeEmpty($"The following indicators crashed with 1 bar:\n{string.Join("\n", failures)}");
    }

    [Fact]
    public async Task V2Indicators_WithZeroVolume_ShouldNotCrash()
    {
        // Edge case: zero volume
        var data = CreateConstantData(100, price: 100, volume: 0);
        var bars = TypedDefaults.BarsOf(data);

        // Test volume-based indicators that exist in the catalog
        var volumeIndicators = new[]
        {
            "AccumulationDistributionLine",
            "ChaikinMoneyFlow",
            "ChaikinOscillator",
            "AverageMoneyFlowOscillator",
            "RelativeVolumeIndicator"
        };

        var failures = new List<string>();

        foreach (var indicatorName in volumeIndicators)
        {
            try
            {
                if (!Enum.TryParse<IndicatorName>(indicatorName, out var name) || !TypedDefaults.PrimaryTypes.ContainsKey(name)) continue;

                var buffer = await TypedDefaults.RunDefaultAsync(name, bars);

                if (buffer is not null)
                {
                    _ = buffer.Length;
                }
            }
            catch (Exception ex)
            {
                var innerMessage = ex.InnerException?.Message ?? ex.Message;
                if (IsExpectedConfigurationError(innerMessage))
                {
                    continue;
                }
                failures.Add($"{indicatorName}: {innerMessage}");
            }
        }

        failures.Should().BeEmpty($"The following volume indicators crashed with zero volume:\n{string.Join("\n", failures)}");
    }

    [Fact]
    public async Task V2Indicators_WithVeryLargeValues_ShouldNotOverflow()
    {
        // Edge case: very large price values
        var data = new List<TickerData>();
        var baseDate = new DateTime(2024, 1, 1);
        var random = new Random(42);

        for (int i = 0; i < 100; i++)
        {
            var price = 1e10 + random.NextDouble() * 1e9;
            data.Add(new TickerData
            {
                Date = baseDate.AddDays(i),
                Open = price,
                High = price * 1.01,
                Low = price * 0.99,
                Close = price,
                Volume = 1e9
            });
        }

        var bars = TypedDefaults.BarsOf(data);
        var names = GetIndicatorNames().Take(50).ToList();
        var failures = new List<string>();

        foreach (var name in names)
        {
            try
            {
                var buffer = await TypedDefaults.RunDefaultAsync(name, bars);

                if (buffer is not null)
                {
                    var values = buffer.ToList();

                    // Check for overflow (Infinity) in last 50 bars
                    for (int i = 50; i < values.Count; i++)
                    {
                        if (double.IsInfinity(values[i]))
                        {
                            failures.Add($"{name}: Overflow (Infinity) at index {i}");
                            break;
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                var innerMessage = ex.InnerException?.Message ?? ex.Message;
                if (IsExpectedConfigurationError(innerMessage))
                {
                    continue;
                }
                failures.Add($"{name}: {innerMessage}");
            }
        }

        failures.Should().BeEmpty($"The following indicators overflowed with large values:\n{string.Join("\n", failures)}");
    }

    [Fact]
    public async Task V2Indicators_WithVerySmallValues_ShouldNotUnderflow()
    {
        // Edge case: very small price values (near epsilon)
        var data = new List<TickerData>();
        var baseDate = new DateTime(2024, 1, 1);
        var random = new Random(42);

        for (int i = 0; i < 100; i++)
        {
            var price = 1e-6 + random.NextDouble() * 1e-7;
            data.Add(new TickerData
            {
                Date = baseDate.AddDays(i),
                Open = price,
                High = price * 1.01,
                Low = price * 0.99,
                Close = price,
                Volume = 1e6
            });
        }

        var bars = TypedDefaults.BarsOf(data);
        var names = GetIndicatorNames().Take(50).ToList();
        var failures = new List<string>();

        foreach (var name in names)
        {
            try
            {
                var buffer = await TypedDefaults.RunDefaultAsync(name, bars);

                if (buffer is not null)
                {
                    var values = buffer.ToList();

                    // Check for NaN (likely from division by tiny number) in last 50 bars
                    int nanCount = 0;
                    for (int i = 50; i < values.Count; i++)
                    {
                        if (double.IsNaN(values[i]))
                        {
                            nanCount++;
                        }
                    }

                    if (nanCount > 10) // Allow some NaN but not majority
                    {
                        failures.Add($"{name}: {nanCount} NaN values in last {values.Count - 50} bars");
                    }
                }
            }
            catch (Exception ex)
            {
                var innerMessage = ex.InnerException?.Message ?? ex.Message;
                if (IsExpectedConfigurationError(innerMessage))
                {
                    continue;
                }
                failures.Add($"{name}: {innerMessage}");
            }
        }

        failures.Should().BeEmpty($"The following indicators had issues with small values:\n{string.Join("\n", failures)}");
    }

    #endregion

    #region Count Tests

    [Fact]
    public void TypedIndicators_ShouldCoverExpectedNumberOfIndicators()
    {
        // Verify we're testing a reasonable number of indicators
        var names = GetIndicatorNames().ToList();

        // Should have many typed indicators (759 from IndicatorName enum)
        names.Count.Should().BeGreaterThan(500,
            "the typed indicators should cover many batch indicators");
    }

    [Fact]
    public void IndicatorName_Enum_ShouldMatchTypedIndicators()
    {
        // Verify enum and typed indicators are in sync
        var enumCount = GetAllIndicatorNames().Count();
        var typedCount = GetIndicatorNames().Count();

        // They should be approximately equal (some enum values may not have typed indicators yet)
        Math.Abs(enumCount - typedCount).Should().BeLessThan(50,
            $"IndicatorName enum ({enumCount}) and typed indicators ({typedCount}) should be in sync");
    }

    #endregion
}
