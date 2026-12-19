using BenchmarkDotNet.Attributes;
using OoplesFinance.StockIndicators.Indicators;

namespace OoplesFinance.StockIndicators.CompetitorBenchmarks;

[MemoryDiagnoser, Config(typeof(TensorsGpuTimingConfig))]
public class RemainingBreadthMidpointBenchmarks : RemainingIndicatorBenchmarkBase
{
    [Params("McClellanOscillator", "MidpointOscillator")]
    public string Operation { get; set; } = "McClellanOscillator";
    [Benchmark(Baseline = true)] public double Legacy() => Run(legacy: true);
    [Benchmark] public double Shared() => Run(legacy: false);
    protected override IIndicator Create() => Operation switch
    {
        // The published oscillator reads net advances, never the bars; the close stands in for that series.
        "McClellanOscillator" => new McClellanOscillator(14).Of(new Sma(1)),
        "MidpointOscillator" => new MidpointOscillator(),
        _ => throw new InvalidOperationException($"Unknown benchmark operation: {Operation}.")
    };
}
