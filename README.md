# OoplesFinance.StockIndicators (High-Precision Fork)

High-precision technical indicators with a growing streaming and performance-focused toolchain. This fork removes rounding, restores mathematical constants, and adds modern streaming, stateful indicators, and benchmark coverage while preserving the familiar API.

## Highlights
- Precision first: no `Math.Round`, real constants (`Math.PI`, `Math.Sqrt(2)`), and full double precision output.
- Streaming-ready: trade/quote/bar ingestion, timeframes, and stateful indicators that update incrementally.
- Multi-series streaming: register indicators that consume multiple symbols/timeframes with alignment policies.
- Performance focus: ongoing algorithmic and allocation optimizations with benchmarks to validate changes.
- Targets: `net461`, `net10.0`.

## Indicators
See the full list in `INDICATORS.md`.

## Writing your own indicator

Derive from `IndicatorBase`, override `Calculate`, and chaining, branching and named outputs come
with it:

```csharp
[Indicator("Range Bands")]
public sealed class RangeBands : IndicatorBase
{
    protected override void Calculate()
    {
        var basis = MovingAverage(MovingAvgType.SimpleMovingAverage, 20);
        var range = AverageTrueRange(20);

        var upper = NewSeries();
        for (var i = 0; i < Count; i++)
        {
            upper.Add(basis[i] + (range[i] * 2));
        }

        Publish("UpperBand", upper);
        SetPrimary(basis);
    }
}

var bands = new RangeBands().Run(data);
var rsiOfUpper = bands.SeriesView("UpperBand").CalculateRelativeStrengthIndex(14);
```

See [docs/creating-an-indicator.md](docs/creating-an-indicator.md) for the full guide.

## Quick start (batch)
```csharp
using OoplesFinance.StockIndicators.Models;
using OoplesFinance.StockIndicators;

var data = new List<TickerData>
{
    new() { Date = DateTime.UtcNow, Open = 100, High = 101, Low = 99, Close = 100.5, Volume = 1000 },
    new() { Date = DateTime.UtcNow.AddMinutes(1), Open = 100.5, High = 102, Low = 100, Close = 101.8, Volume = 900 }
};

var stockData = new StockData(data);
var sma = stockData.CalculateSimpleMovingAverage(20).CustomValuesList;
```

## Streaming quick start (single-series)
```csharp
using OoplesFinance.StockIndicators.Streaming;

var engine = new StreamingIndicatorEngine(new StreamingIndicatorEngineOptions
{
    EmitUpdates = false
});

engine.RegisterStatefulIndicator(
    "AAPL",
    BarTimeframe.Tick,
    new SimpleMovingAverageState(5),
    update => Console.WriteLine($"SMA(5) = {update.Value:F4}"),
    new IndicatorSubscriptionOptions { IncludeUpdates = false });

engine.OnTrade(new StreamTrade("AAPL", DateTime.UtcNow, 100, 1));
engine.OnTrade(new StreamTrade("AAPL", DateTime.UtcNow.AddSeconds(1), 101, 1));
```

## Streaming quick start (multi-series)
```csharp
using OoplesFinance.StockIndicators.Enums;
using OoplesFinance.StockIndicators.Streaming;

var engine = new StreamingIndicatorEngine(new StreamingIndicatorEngineOptions
{
    EmitUpdates = false
});

var primary = new SeriesKey("AAPL", BarTimeframe.Minutes(1));
var secondary = new SeriesKey("MSFT", BarTimeframe.Minutes(1));

engine.RegisterMultiSeriesIndicator(
    primary,
    new[] { secondary },
    new SpreadState(primary, secondary),
    update => Console.WriteLine($"Spread = {update.Value:F4}"),
    new IndicatorSubscriptionOptions
    {
        IncludeUpdates = false,
        SeriesAlignmentPolicy = SeriesAlignmentPolicy.Strict
    });

// Custom multi-series example state
sealed class SpreadState : IMultiSeriesIndicatorState
{
    private readonly SeriesKey _left;
    private readonly SeriesKey _right;

    public SpreadState(SeriesKey left, SeriesKey right)
    {
        _left = left;
        _right = right;
    }

    public IndicatorName Name => IndicatorName.None;

    public void Reset() { }

    public MultiSeriesIndicatorStateResult Update(MultiSeriesContext context, SeriesKey series, OhlcvBar bar,
        bool isFinal, bool includeOutputs)
    {
        if (!context.TryGetLatest(_left, out var left) || !context.TryGetLatest(_right, out var right))
        {
            return new MultiSeriesIndicatorStateResult(false, 0d, null);
        }

        var value = left.Close - right.Close;
        return new MultiSeriesIndicatorStateResult(true, value, null);
    }
}
```

Notes:
- Default alignment is `SeriesAlignmentPolicy.LastKnown` (emit using most recent bars).
- `SeriesAlignmentPolicy.Strict` requires all series to share the same `EndTime`. With `IncludeUpdates = false`,
  alignment uses final bars only.

## v2.0 Builder API (New)

The v2.0 builder API provides zero-allocation indicator computation with fluent configuration:

```csharp
using OoplesFinance.StockIndicators.Builder;
using OoplesFinance.StockIndicators.Builder.Notifications;
using OoplesFinance.StockIndicators.Builder.Signals;
using OoplesFinance.StockIndicators.Builder.Trading;
using OoplesFinance.StockIndicators.Indicators;

// Indicators and signals are objects; the object is how a result is read back.
var sma = new Sma(20);
var rsi = new Rsi(14);
var bands = new BollingerBands(20, 2);
var macd = new Macd(12, 26, 9);

var overbought = Condition.When(rsi).CrossesAbove(70).Named("overbought");
var oversold = Condition.When(rsi).CrossesBelow(30).Named("oversold");
var bullish = Condition.All(Condition.When(rsi).IsAbove(50), Condition.When(sma).IsAbove(100))
    .ForBars(3)
    .Named("bullish");

using var run = await new StockIndicatorBuilder()
    .ConfigureSource(Bars.From(bars))
    .ConfigureIndicators(sma, rsi, bands, macd)
    .ConfigureSignals(overbought, oversold, bullish)
    .ConfigureNotifications(notify =>
    {
        notify.Console();
        notify.Email(new EmailOptions { To = "alerts@example.com" });
        notify.Telegram(new TelegramOptions { ChatId = "123456" });
    })
    .ConfigureAutoTrading(trade =>
    {
        trade.Alpaca(new AlpacaOptions { UsePaper = true })
            .OnSignal(overbought)
            .MarketSell();
    })
    .BuildAsync();

ReadOnlySpan<double> values = run[sma];      // the whole series
foreach (var fired in run.Signals)           // every firing, in bar order
    Console.WriteLine($"{fired.Time:d} {fired.Name} {fired.Value}");
```

Signals fire on the bar their condition becomes true. A live source notifies and trades on every bar as it is
published; a finite one only on its last bar, so building over history never sends the past to a channel or a broker.

### Numerics: fast by default, exact on request

A build over an array of bars uses ordinary IEEE 754 double arithmetic unless it is told otherwise. That is the mode
that keeps pace with TA-Lib, Skender, QuanTAlib and Trady. It differs from the exact mode in three ways worth knowing:

- Results agree with the exact mode to within ordinary floating-point rounding, not bit for bit, and the last bits
  can differ between processors with and without fused multiply-add.
- The source array is read where it is, not copied, so it must not be changed while the run is in use.
- Only the input fields an indicator reads are validated.

Ask for correctly rounded results, an owned copy of the history and full input validation by name:

```csharp
using var run = await new StockIndicatorBuilder()
    .ConfigureSource(Bars.From(bars))
    .ConfigureIndicators(sma)
    .ConfigureNumerics(IndicatorNumerics.Exact)
    .BuildAsync();
```

or for a whole application, in its project file:

```xml
<ItemGroup>
  <RuntimeHostConfigurationOption Include="OoplesFinance.StockIndicators.DefaultNumerics" Value="Exact" />
</ItemGroup>
```

An indicator without a fast kernel, a streaming source or a build with warm-up takes the exact route in either mode;
`builder.LastExecution` says which one ran.

So does a build in which rounding itself would decide a value: where a series sits in a range no wider than the
rounding it carries, whether a distance grew by less than that, a recurrence that multiplies its own rounding bar
after bar. Prices that move do not do this; a series that stands still or repeats exactly can. Such a build is
calculated on the exact route, with its copy and its full validation, and the answer is the exact one.

### Features

- **750+ Indicators**: Access all indicators via `indicators.Calculate(IndicatorName, params)` or typed methods
- **Zero Allocations**: `IndicatorBuffer<T>` uses `ArrayPool<T>` for zero-allocation hot paths
- **SIMD Optimized**: Math operations use loop unrolling for improved performance
- **Lazy Evaluation**: Only compute indicators referenced by signals
- **Multi-Symbol Support**: `indicators.For(symbol, timeframe)` for cross-symbol analysis

### Notification Adapters

| Adapter | Configuration |
|---------|---------------|
| Console | `notify.Console()` |
| Email | `notify.Email(new EmailOptions { SmtpHost, To })` |
| SMS | `notify.Sms(new SmsOptions { AccountSid, ToNumber })` |
| Webhook | `notify.Webhook(new WebhookOptions { Url })` |
| Telegram | `notify.Telegram(new TelegramOptions { BotToken, ChatId })` |
| Discord | `notify.Discord(new DiscordOptions { WebhookUrl })` |

### Trading Adapters

| Adapter | Configuration |
|---------|---------------|
| Console (dry-run) | `trade.ConsoleAdapter()` |
| Alpaca | `trade.Alpaca(new AlpacaOptions { UsePaper = true })` |

For migration from v1.x, see [MIGRATION.md](MIGRATION.md).

## Why v2.0?

The v2.0 Builder API represents a fundamental shift in how you work with indicators. Here's why you should consider upgrading:

### Performance: Streaming is 45% Faster

When processing real-time data with incremental updates, v2.0's streaming engine significantly outperforms v1.0's batch recomputation approach:

| Scenario | v1.0 (us) | v2.0 (us) | Improvement |
|----------|-----------|-----------|-------------|
| Streaming (10 updates, 3 indicators) | 27,136 | 14,987 | **45% faster** |

*Benchmark: 10,000 data points, SMA(14) + RSI(14) + Bollinger Bands(20,2). AMD Ryzen 9 3950X, .NET 10.0.*

**Why v2.0 wins at streaming:** v1.0 must recompute the entire history for each new bar. v2.0's streaming engine processes data incrementally, only computing the new values.

**When v1.0 is faster:** For one-time batch calculations on static data, v1.0's direct `Calculate*` methods have less overhead since there's no builder setup cost. If you're doing a single calculation and never updating, v1.0 remains efficient.

### Unified Batch and Streaming API

Write your indicator logic once, use it for both historical analysis and live trading:

```csharp
// The same program for history and for a live feed: only the source differs.
var run = await new StockIndicatorBuilder()
    .ConfigureSource(Bars.From(history))          // or Bars.Live(), a feed that does not end
    .ConfigureIndicators(sma, rsi)
    .ConfigureSignals(Condition.When(rsi).CrossesAbove(70).Named("overbought"))
    .BuildAsync();
```

### Natural Indicator Chaining

Compose indicators intuitively without manual data extraction:

```csharp
// v1.0: Manual and error-prone
var smaResult = stockData.CalculateSimpleMovingAverage(20);
// Now manually extract values and feed to RSI... complex!

// v2.0: Natural composition
indicators.Then(sma).Rsi(14);  // RSI of SMA - automatic!
```

### Built-in Signal Generation

Detect trading signals declaratively:

```csharp
var goldenCross = Condition.When(fastMa).CrossesAbove(slowMa).Named("golden_cross");
var oversold = Condition.When(rsi).CrossesBelow(30).Named("oversold");

// Several conditions on the same bar, held for three bars in a row
var confirmed = Condition.All(Condition.When(rsi).IsAbove(50), Condition.When(close).IsAbove(sma200))
    .ForBars(3)
    .Named("bullish_confirmation");

builder.ConfigureSignals(goldenCross, oversold, confirmed);
```

Read where they fired with `run.Signals`, or per bar with `bar[goldenCross]` while enumerating the run.

### Integrated Notifications

Get alerted when signals fire:

```csharp
.ConfigureNotifications(notify =>
{
    notify.Console();                                    // Debug output
    notify.Email(new EmailOptions { To = "..." });       // SMTP email
    notify.Sms(new SmsOptions { ToNumber = "..." });     // Twilio SMS
    notify.Telegram(new TelegramOptions { ChatId = "..." }); // Telegram bot
    notify.Discord(new DiscordOptions { WebhookUrl = "..." }); // Discord
    notify.Webhook(new WebhookOptions { Url = "..." });  // Custom webhook
})
```

### Auto-Trading Integration

Execute trades automatically when signals fire:

```csharp
.ConfigureAutoTrading(trade =>
{
    trade.Alpaca(new AlpacaOptions { UsePaper = true })
        .OnSignal(buySignal)
        .MarketBuy();
})
```

### Backtesting

The backtest simulates the same trade rules against every bar the run reads, without touching the broker:

```csharp
using var run = await new StockIndicatorBuilder()
    .ConfigureSource(Bars.From(history))
    .ConfigureSignals(buySignal, sellSignal)
    .ConfigureAutoTrading(trade => trade.OnSignal(buySignal).Buy().Execute())
    .ConfigureBacktesting(new BacktestOptions { InitialCapital = 100_000 })
    .BuildAsync();

BacktestResults results = run.Backtest;   // final over history; the paper results to date over a live feed
```

### When to Use Each API

| Use Case | Recommended API |
|----------|-----------------|
| One-time batch calculation | v1.0 `Calculate*` methods |
| Real-time streaming data | **v2.0 Builder API** |
| Multiple indicators together | **v2.0 Builder API** |
| Signal detection | **v2.0 Builder API** |
| Notifications/alerts | **v2.0 Builder API** |
| Auto-trading | **v2.0 Builder API** |
| Indicator chaining (RSI of SMA) | **v2.0 Builder API** |

### v1.0 vs v2.0 Benchmark Details

Full benchmark results comparing v1.0 and v2.0 APIs (10,000 data points):

| Category | v1.0 (us) | v2.0 (us) | Notes |
|----------|-----------|-----------|-------|
| SMA single | 326 | 8,896 | v2.0 has builder setup overhead |
| EMA single | 306 | 9,958 | v2.0 has builder setup overhead |
| RSI single | 555 | 9,380 | v2.0 has builder setup overhead |
| Bollinger single | 1,091 | 12,699 | v2.0 has builder setup overhead |
| **Streaming (10 updates)** | 27,136 | **14,987** | **v2.0 45% faster** |
| Multi-indicator (4 ind.) | 3,258 | 15,491 | Setup overhead amortizes with more indicators |

*The v2.0 benchmarks create a new builder for each call to measure full setup cost. In real applications, you create the builder once and reuse it, eliminating repeated setup overhead.*

## Dev Console
A developer console is available to run batch, streaming, and multi-series examples locally.

```bash
dotnet run --project examples/OoplesFinance.StockIndicators.DevConsole/OoplesFinance.StockIndicators.DevConsole.csproj
```

Non-interactive:

```bash
dotnet run --project examples/OoplesFinance.StockIndicators.DevConsole/OoplesFinance.StockIndicators.DevConsole.csproj -- --run-all --no-pause
```

The developer console also includes an optional FXMacroData consumer example.
It converts authenticated daily FX rows into the library's existing
`TickerData`/`StockData` contract and calculates SMA(20); no data-provider code
is added to the indicator package itself. Keep the API key in the process
environment:

```bash
FXMD_API_KEY=your_api_key dotnet run --project examples/OoplesFinance.StockIndicators.DevConsole/OoplesFinance.StockIndicators.DevConsole.csproj -- --fxmacrodata EUR USD 2024-01-01 2024-12-31
```

On PowerShell, set `$env:FXMD_API_KEY` first and run the same `dotnet` command
without placing the key on the command line.

This consumer example deliberately follows the indicator library's OHLC input
contract instead of presenting a second general-purpose data client:

| FXMacroData capability | Example status | Reason |
| --- | --- | --- |
| Discovery/catalogue | Not supported | The command accepts one explicit FX pair. |
| Macro history | Not supported | Economic observations are not OHLC bars. |
| Release calendar | Not supported | Scheduled events do not map to `TickerData`. |
| Predictions | Not supported | Forecasts require a separate feature model. |
| Macro news | Not supported | The library has no text/news input contract. |
| FX spot history | Native | Daily rows map to `TickerData` and `StockData`. |
| Market sessions | Not supported | Session intervals cannot be represented by daily bars. |
| COT positioning | Not supported | Weekly positioning is not an OHLC price series. |
| Commodities | Not supported | This focused command accepts FX pairs only. |
| Seasonality | Not supported | Derived features need an explicit indicator design. |

## Performance chart
Sample BenchmarkDotNet results (Count=10000, net10.0). Optimized = this fork, Baseline = original library.

<!-- PERF_TABLES_START -->

Length = 14

| Indicator | Optimized (us) | Baseline (us) | Speedup |
| --- | --- | --- | --- |
| SMA | 319.6 | 13636.9 | 42.7x |
| EMA | 323.0 | 814.4 | 2.5x |
| RSI | 889.0 | 18767.6 | 21.1x |
| MACD | 549.2 | 8872.7 | 16.2x |
| Bollinger Bands | 1292.2 | 33604.7 | 26.0x |
| ATR | 412.9 | 13023.5 | 31.5x |
| Chande CMO | 679.5 | 27632.6 | 40.7x |
| Ulcer Index | 2620.4 | 30663.0 | 11.7x |

Length = 50
| Indicator | Optimized (us) | Baseline (us) | Speedup |
| --- | --- | --- | --- |
| SMA | 321.8 | 28647.1 | 89.0x |
| EMA | 304.9 | 783.4 | 2.6x |
| RSI | 879.0 | 18738.7 | 21.3x |
| MACD | 551.2 | 8919.8 | 16.2x |
| Bollinger Bands | 1299.6 | 23400.2 | 18.0x |
| ATR | 375.1 | 13073.6 | 34.9x |
| Chande CMO | 644.5 | 11835.8 | 18.4x |
| Ulcer Index | 2756.0 | 14288.4 | 5.2x |

Length = 200
| Indicator | Optimized (us) | Baseline (us) | Speedup |
| --- | --- | --- | --- |
| SMA | 307.8 | 14493.6 | 47.1x |
| EMA | 304.2 | 950.9 | 3.1x |
| RSI | 925.7 | 18540.0 | 20.0x |
| MACD | 543.8 | 8948.7 | 16.5x |
| Bollinger Bands | 1820.9 | 67349.6 | 37.0x |
| ATR | 394.2 | 13098.8 | 33.2x |
| Chande CMO | 630.4 | 33713.7 | 53.5x |
| Ulcer Index | 2749.9 | 72270.8 | 26.3x |
<!-- PERF_TABLES_END -->

Streaming fanout (100k ticks, 5 timeframes):
| Scenario | Indicators | Outputs | Throughput (ticks/sec) | p95 latency (ms) | Updates |
| --- | --- | --- | --- | --- | --- |
| Core | 10 | off | 207,346 | 0.01 | 6,001,190 |
| Core + outputs | 10 | on | 109,301 | 0.02 | 6,001,190 |
| Extended | 15 | off | 140,680 | 0.01 | 9,001,785 |

Streaming scaling (100k ticks, outputs off):
| Timeframes | Indicators | Throughput (ticks/sec) | p95 latency (ms) | Updates |
| --- | --- | --- | --- | --- |
| 1 | 5 | 616,430 | 0.00 | 1,000,000 |
| 3 | 5 | 404,420 | 0.00 | 2,000,590 |
| 5 | 5 | 263,733 | 0.01 | 3,000,595 |
| 5 | 10 | 207,346 | 0.01 | 6,001,190 |
| 5 | 15 | 140,680 | 0.01 | 9,001,785 |

Full reports: `BenchmarkDotNet.Artifacts/results/OoplesFinance.StockIndicators.Benchmarks.IndicatorBenchmarks-report-github.md`

## Benchmarks
Benchmarks live in `benchmarks/` and include batch and streaming performance harnesses.

```
dotnet run --project benchmarks/OoplesFinance.StockIndicators.Benchmarks/OoplesFinance.StockIndicators.Benchmarks.csproj -c Release
```

Run streaming fanout throughput/latency:
```
dotnet run --project benchmarks/OoplesFinance.StockIndicators.Benchmarks/OoplesFinance.StockIndicators.Benchmarks.csproj -c Release -- --streaming-perf --ticks 100000
```

Compare optimized vs baseline:
```
.\benchmarks\setup-baseline.ps1 -Ref master
dotnet build -c Release -p:AssemblyName=OoplesFinance.StockIndicators.Original -p:TargetFramework=net10.0 benchmarks/.baseline/src/OoplesFinance.StockIndicators.csproj
dotnet run --project benchmarks/OoplesFinance.StockIndicators.Benchmarks/OoplesFinance.StockIndicators.Benchmarks.csproj -c Release -- --filter *IndicatorBenchmarks*
```

Results are written to `BenchmarkDotNet.Artifacts/`.

## Project layout
- `src/` core library
- `tests/` unit tests
- `benchmarks/` BenchmarkDotNet suite
- `examples/` developer console and examples

## Additional docs
- `INDICATORS.md` list of indicators
- `OPTIMIZATIONS.md` optimization backlog and notes
- `MODERNIZATION_PLAN.md` roadmap for refactors and performance work

## License
Apache 2.0. See `LICENSE.txt`.

