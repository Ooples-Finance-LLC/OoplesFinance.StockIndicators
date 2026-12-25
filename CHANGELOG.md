# Changelog

## [2.0.0](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/compare/v1.1.0...v2.0.0) (2026-12-25)


### ⚠ BREAKING CHANGES

* generated indicators no longer accept these inert arguments, for example new TypicalPrice() instead of new TypicalPrice(14). Call sites in tests, benchmarks and examples were updated by dropping exactly those arguments.
* the legacy builder runtime is removed; see MIGRATION.md, "The legacy builder runtime is removed".
* output keys are IndicatorOutput members, not strings, on IndicatorKey, IndicatorSpec, IndicatorSpecs, IndicatorCatalog.Calculate, SectorRotationModel and PrimaryOutputAttribute.
* IndicatorSnapshot's constructor takes Dictionary<SeriesHandle, ReadOnlyMemory<double>> and a Func<SeriesHandle, ReadOnlyMemory<double>?> resolver. BatchCompute.ComputeAllWithCustomInput takes ReadOnlySpan<double>. A double[] converts to either implicitly, so most callers are unaffected.
* IndicatorBase is now the v2 base class. Anything deriving from the v1 IndicatorBase must move to overriding CreateState rather than Calculate, and publish through typed outputs rather than Publish(string, List<double>).
* AlpacaBroker and AlpacaMarketDataProvider ship in the new OoplesFinance.StockIndicators.Trading package instead of OoplesFinance.StockIndicators. Add a reference to it; nothing else changes.
* take every remaining dispersion consumer over its own window ([#232](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/issues/232))
* take three dispersion consumers' deviations over their own windows ([#231](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/issues/231))
* address builder outputs by published key instead of a six-slot enum ([#230](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/issues/230))
* find five-bar fractals rather than three-bar pivots ([#214](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/issues/214))
* take the kase family's deviation over its own window ([#210](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/issues/210))
* take historical volatility's deviation over its own window ([#205](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/issues/205))
* seven indicators rename an output key. AverageTrueRangeChannel MiddleBand is now the centre of its bands and the moving average is published as Sma; MovingAverageBands MiddleBand is the slow average and the fast one is FastMa; RateOfChangeBands MiddleBand is zero and the rate of change is Roc; ScalpersChannel MiddleBand is the midpoint of its bands and its line is Scalper; StationaryExtrapolatedLevels MiddleBand is the midpoint and the deviation is Deviation; VervoortModifiedBollingerBandIndicator MiddleBand is the mean of its bands and %b is PercentB; and LBRPaintBars no longer publishes MiddleBand at all, its width being published as Aatr.
* publish the performance index under its own name ([#203](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/issues/203))
* IndicatorCatalog.Trix() returns SeriesHandle instead of TrixResult, and the AroonOscillatorResult, AlligatorIndexResult and GatorOscillatorResult members are renamed to the outputs the indicators publish. See MIGRATION.md for the replacement for each member.
* promote every typed builder spec to a real indicator ([#188](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/issues/188))
* compute and stream every typed builder spec with the indicator it names ([#187](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/issues/187))
* the public Func<OhlcvBar, double> constructor overload is removed from every streaming indicator state. Wrap the state instead: new CustomInputState(state, selector), or new CustomInputState(state, InputSeries.MedianPrice) for a preset.

### Features

* add an explicit indicator source and derived-series helpers ([#168](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/issues/168)) ([c08a143](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/commit/c08a143e27f4afb7925ba710b0ca7859e362a644))
* address builder outputs by name ([#218](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/issues/218)) ([f880f52](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/commit/f880f52df6b35c04d0ae699c9bf6c153b123b677))
* compute and stream every typed builder spec with the indicator it names ([#187](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/issues/187)) ([427fd72](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/commit/427fd72ee5f1dd633da556e20e0d8d00ee54188d))
* declare which output each streaming state's value is ([#185](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/issues/185)) ([30b2b57](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/commit/30b2b57624f7e6beae1bbfa1a6e55a1af562bf6d))
* fast double numerics by default with zero-copy input ([#287](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/issues/287)) ([83194af](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/commit/83194afdf37c439c5c77305e374dafebb07c5a34))
* indicators as objects, with a run that works finite or live ([#241](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/issues/241)) ([52aba45](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/commit/52aba45ffa4ed802a5cd17b65dde31a4d01586fa))
* let every indicator take custom values in both engines ([#181](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/issues/181)) ([1bb55e4](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/commit/1bb55e41816a2f15f3283dab5593f893a28c069c))
* make a state that cannot take or ignores custom input a build error ([#184](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/issues/184)) ([7b48fd8](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/commit/7b48fd84f2d3ac63b3811add1a0208cd9696b614))
* promote every typed builder spec to a real indicator ([#188](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/issues/188)) ([1fd9ac5](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/commit/1fd9ac55c3c3ce01d2241d71de435148d098019a))
* report what the machine can actually do ([#175](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/issues/175)) ([d2d6e2b](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/commit/d2d6e2b528f406c8e1776b87cca06aafd7935987))
* serve every arm that agrees with its batch indicator ([#238](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/issues/238)) ([0a27c27](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/commit/0a27c274b0cf87de948cf0eb937f359a008a90b3))
* stream indicators configured with several moving averages ([#298](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/issues/298)) ([c5a4758](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/commit/c5a4758d90aeca93f28f65e1247e5a2053eb00c6))
* V2 correctness validation and library-wide formula coverage ([#246](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/issues/246)) ([f720f25](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/commit/f720f254e600cb2c607607629c22bc17c77430c1))
* v2 run graph - output enum, two-input of, authored indicators, signals and backtest on the run ([#306](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/issues/306)) ([1e78f27](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/commit/1e78f279dc9cdd878047c7b43282b7d3b3e0e9c5))
* verify and serve 36 unserved fast arms, ehlers spectral first ([#300](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/issues/300)) ([88db980](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/commit/88db9803700c9c127adba6eb28d378c247c177ac))
* wire missing stateful and streaming twins and lower skip ceilings ([#299](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/issues/299)) ([55bb084](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/commit/55bb08416b90a7f78cea55d77bf437b1bb4592bf))


### Bug Fixes

* bound exact recursive state so derived inputs stay o(1) per bar ([#324](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/issues/324)) ([421b3b5](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/commit/421b3b557acbb08132b5698e640336da5f078eff))
* **ci:** key local gpu evidence by source fingerprint so branches stop conflicting ([#316](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/issues/316)) ([94e84f6](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/commit/94e84f694ce2609774d4af8a571342a979557312))
* close the flat-market and band-ordering halves of [#178](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/issues/178) ([#197](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/issues/197)) ([fecbc8e](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/commit/fecbc8ebfebd95a95a88bfb9821e0dee77a2452e))
* count a nan-startup input's warm-up in a pair and measure each pair once ([#323](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/issues/323)) ([4b6889e](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/commit/4b6889e08e32676ed3e97b776f98117573851122))
* **deps:** bump system.text.json to 11.0.1 for net461 ([#304](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/issues/304)) ([6731bcc](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/commit/6731bcc854d061182bb33f7bba1b6012ac3ec7d5))
* **ehlers:** match published sinewave dominant-cycle window and alpha ([#303](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/issues/303)) ([5d9919f](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/commit/5d9919fa7187ecec494b7e13fe6f5af63f952f4b))
* find five-bar fractals rather than three-bar pivots ([#214](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/issues/214)) ([a6e20da](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/commit/a6e20da203fe612dcc80c28ebcb46e17652ca843))
* give every multi-output catalog handle the series it names ([#226](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/issues/226)) ([01d1a88](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/commit/01d1a88f164bde2faa8ae7ce4c3969065f7c0245))
* give the dispersion consumers the quantity their arithmetic needs ([#224](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/issues/224)) ([37957a6](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/commit/37957a6ee8d2ac5bcdf84b013a8d76343781b171))
* **inputs:** preserve zero-copy column views across UseInput, WithValues, and WithBaseInput ([#283](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/issues/283)) ([8eaafbe](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/commit/8eaafbe78960cc7841d2001292e8bc753c2e5555))
* judge a price-like input by more than an exact comparison ([#215](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/issues/215)) ([59d90eb](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/commit/59d90ebf92ced9ee4b034e4b8b246e4460ca319e))
* keep the first bar's fabricated return out of the peak oscillator's window ([#213](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/issues/213)) ([e93872b](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/commit/e93872bb7e5cc3c0e9cfc1e7555df03e97c47bd5))
* make a moving average of a constant series be that constant ([#242](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/issues/242)) ([13253bf](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/commit/13253bfcd89715062bd2bb077e9b2eb712b127af))
* make every streaming state compute what its batch twin computes ([#186](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/issues/186)) ([9976c14](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/commit/9976c142b1b8307df77027a3b564d25f1c5a02c9))
* make scheduled master ci green ([#296](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/issues/296)) ([bd91cc4](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/commit/bd91cc43e77c4bf4974f5642338e4ba9e86439fc))
* make SI0006 reject a sentinel indicator name ([#204](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/issues/204)) ([5ebc328](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/commit/5ebc328f10d796413ac0b743ff579f144b1e9f68))
* make two surviving critical mutants on master killable ([#311](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/issues/311)) ([8f8c749](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/commit/8f8c7498bba64ccacc7afcd6914084f11bfde1ba))
* match mcclellan, dmi stochastic, aroon and trima to their published definitions ([#320](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/issues/320)) ([f740cbd](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/commit/f740cbd47fb10d1a551b16b6d8020102c7e4ff7b))
* match the batch lookback in ultimatetraderoscillator ([#176](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/issues/176)) ([db911b6](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/commit/db911b67df97b2146e71dca1e8f58db69c6205dc))
* measure a standard deviation where the definition says so ([#195](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/issues/195)) ([e78c117](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/commit/e78c117b0172f22691d81b15250f94ffc216ff18))
* preserve moving-average component order and route tolerance ([#245](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/issues/245)) ([55a4479](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/commit/55a44797a7dd9b7bb3dafb662b38e02a68f0f05c))
* publish the performance index under its own name ([#203](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/issues/203)) ([bc9afa0](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/commit/bc9afa0cc335e9d1dd9c2c9699c7ec80e54c9ceb))
* read the dispersion consumers that route through a shared helper ([#225](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/issues/225)) ([edadea1](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/commit/edadea1cd8b8d7ddb611a74cf43a533ec84e60b2)), refs [#222](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/issues/222)
* refuse a builder slot the indicator does not publish ([#229](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/issues/229)) ([afc289d](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/commit/afc289d15f13e574ba3507b49d976967e547ee86))
* repair every fast arm that disagreed with its bound batch call ([#235](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/issues/235)) ([176ac5c](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/commit/176ac5c8010885e1da6a34d4ac4e1bc002fab7d4))
* round every simple-average convergence divergence stage once ([#325](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/issues/325)) ([661b532](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/commit/661b532db03a3198bce4d3df93f66f690ba42c79))
* **rsi:** seed wilder's rsi with the mean of the first length changes ([#321](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/issues/321)) ([db80c01](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/commit/db80c01c14bd5a574f1ea4e85393c8183c55741c))
* serve the four repaired arms issue [#233](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/issues/233) named ([#237](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/issues/237)) ([bb60999](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/commit/bb609997d27c0e51ca68ad0b0cef93a232b31c7b))
* **sourcegen:** keep the generator's Roslyn floor, and catch the next one in CI ([#169](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/issues/169)) ([1dca066](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/commit/1dca0664a5d97faea603d58921878d35ea5cc333))
* take every remaining dispersion consumer over its own window ([#232](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/issues/232)) ([f4b854e](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/commit/f4b854e50b7aacb1403ce411ed826b08ceca5d05))
* take historical volatility's deviation over its own window ([#205](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/issues/205)) ([d59f37f](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/commit/d59f37f7f832f98a8b79925a292d8b34f885ca8c))
* take the kase family's deviation over its own window ([#210](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/issues/210)) ([b2faa7f](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/commit/b2faa7f2f33386abb8c71737cda44ee42de87ba6))
* take the standard deviation over its window, and stamp three indicators with their own names ([#198](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/issues/198)) ([b09576c](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/commit/b09576c68d19525f7ae70553839fb7c80f4254e7))
* take three dispersion consumers' deviations over their own windows ([#231](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/issues/231)) ([0db2531](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/commit/0db25312dcb7f5ed362f7ecc1ba42457984ac512))


### Performance

* add finite single-owner batch fill for seeded adaptive average ([#302](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/issues/302)) ([70b6ff7](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/commit/70b6ff7e550deb17b840aa79fffa898a1c073a8a))
* **benchmarks:** run long trady percentile candle inputs as blocks ([#309](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/issues/309)) ([5f9d9f1](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/commit/5f9d9f112ccfcded8ef9118e001d92a920765ef2))
* compute exact windows on a significand/exponent integer ([#288](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/issues/288)) ([188df8c](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/commit/188df8cc909cd292c6aad46ef6f294d820f7b57a))
* expand shared indicator execution and reduce exact arithmetic allocations ([#255](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/issues/255)) ([532ffcf](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/commit/532ffcf71ed6f6aef876c1d970ed206ed0e84868))
* fuse an unread indicator chain into a single pass over the bars ([#234](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/issues/234)) ([c119e98](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/commit/c119e98e5d956dede9f29c744e494c8677f69f15))
* optimize BuildAsync storage and fused CPU/GPU pilots ([#250](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/issues/250)) ([00645c1](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/commit/00645c156ef727192b9c54e0b89232ff2e00b03a))
* roll out shared execution for remaining indicators ([#266](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/issues/266)) ([014b049](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/commit/014b049118dd03a54bceb0c7bfdd1372630a6523))
* share identical indicator computations in the graph ([#174](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/issues/174)) ([67d45a3](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/commit/67d45a3b93f17042b98a63e328c721973b33e5ae))


### Refactoring

* address builder outputs by published key instead of a six-slot enum ([#230](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/issues/230)) ([c933a00](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/commit/c933a008972d52cc7d0bb982549108e1bdfad233))
* remove the alpaca adapters from core ([#171](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/issues/171)) ([5210b87](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/commit/5210b87dfd677bda2a4a86569c5ec378e1ce0e5d))
* remove the legacy builder runtime and add second-source indicators ([#315](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/issues/315)) ([34a827b](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/commit/34a827b0b48c2e97d5526b39ac0290a26f57e525))
* stop emitting a compute dispatch that discards its own length ([#216](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/issues/216)) ([ffbd57f](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/commit/ffbd57f98fc00cc4eeb8ba3422a370022cec51d4)), refs [#206](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/issues/206)


### Build System

* lock nuget restores, pin ci actions and drop unused test packages ([#318](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/issues/318)) ([9b0c7ae](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/commit/9b0c7aefbe9727d0d5e4ee2f51519029e5e101cb))


### Dependencies

* Bump AiDotNet.Tensors from 0.134.4 to 0.139.0 ([#267](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/issues/267)) ([87e22bb](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/commit/87e22bb30bce31fc55f4a135c5aa4f5138cd960a))
* Bump AiDotNet.Tensors from 0.139.0 to 0.140.0 ([#269](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/issues/269)) ([0bf30c9](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/commit/0bf30c9bed829c8e422cc58e6f1f678e0a1ac7ee))
* Bump AiDotNet.Tensors from 0.151.2 to 0.152.1 ([#290](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/issues/290)) ([fe5bbe0](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/commit/fe5bbe0c4f606e0abc6ec6c81cbc51cd85f910d3))
* Bump coverlet.collector from 10.0.1 to 10.1.0 ([#247](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/issues/247)) ([9e9f284](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/commit/9e9f284c4d6e9fc11ce84a3f0e11259dd8ef19fa))
* Bump FluentAssertions from 8.10.0 to 8.11.0 ([#192](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/issues/192)) ([cb1864a](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/commit/cb1864a86d2fc3e7002b116dafd50f8500b1c1aa))
* Bump Microsoft.NET.Test.Sdk from 18.10.1 to 18.11.0 ([#261](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/issues/261)) ([4030043](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/commit/40300435244b3d13cd6f7f60b057348519885e26))
* Bump Microsoft.NET.Test.Sdk from 18.4.0 to 18.10.1 ([#193](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/issues/193)) ([b7b8131](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/commit/b7b813137dcd6b8d2055b74f1c1aa239118c9664))
* bump nuget-updates group with re-recorded local gpu evidence ([#297](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/issues/297)) ([a62535e](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/commit/a62535eacc1b0f061e1d55e28033af72ab5bfea9))
* Bump System.Text.Json from 10.0.12 to 10.0.13 ([#263](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/issues/263)) ([9ddd6a4](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/commit/9ddd6a46c2ad4cd0036329e64d3f51f2fd27ff4f))
* Bump the nuget-updates group with 1 update ([#271](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/issues/271)) ([9e41a46](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/commit/9e41a4617d8603d31f4ac57b1781e8d978e55947))
* Bump the nuget-updates group with 1 update ([#276](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/issues/276)) ([f59122a](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/commit/f59122a5bb497ef25c544792a2f0c395bb49b5aa))
* Bump the nuget-updates group with 1 update ([#277](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/issues/277)) ([bc38fbc](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/commit/bc38fbccda83a5c6b53188eff8a886cdcd87c0d8))
* Bump the nuget-updates group with 1 update ([#278](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/issues/278)) ([350d487](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/commit/350d48769e9d566802367182a9e3a0e4faeec393))
* Bump the nuget-updates group with 1 update ([#279](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/issues/279)) ([4540429](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/commit/4540429b2e32bc931fd02d240d6c3d81844cce22))
* Bump the nuget-updates group with 1 update ([#281](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/issues/281)) ([2c24e14](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/commit/2c24e142a7f90e6713b8c37bb4f10f5ff72f8804))
* Bump the nuget-updates group with 1 update ([#317](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/issues/317)) ([12afb25](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/commit/12afb2530ec4853cd391f39f97388a43d3571ce5))
* Bump the nuget-updates group with 1 update ([#327](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/issues/327)) ([5d47156](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/commit/5d4715603c1e7a111f2d6fcc7c25076268523abb))
* Bump the nuget-updates group with 1 update ([#329](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/issues/329)) ([65f5980](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/commit/65f59805a41aff3acfa04bc739d42e1e3c34d8e0))
* Bump the nuget-updates group with 2 updates ([#272](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/issues/272)) ([d3f82b7](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/commit/d3f82b7e5f75bdadea1f07c5577c161ad41fa072))
* Bump the nuget-updates group with 2 updates ([#273](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/issues/273)) ([1893828](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/commit/189382834377b446191ee52e4efd58a746f54597))
* Bump the nuget-updates group with 2 updates ([#284](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/issues/284)) ([29b0848](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/commit/29b0848372435d3ffaaf5c0ea156e65b0b2c59f9))
* Bump the nuget-updates group with 2 updates ([#286](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/issues/286)) ([dd2b1d5](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/commit/dd2b1d596f3d26b8e2915cea4a7bd88c6846884b))
* Bump the nuget-updates group with 3 updates ([#280](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/issues/280)) ([3eb1bfc](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/commit/3eb1bfc358d916c62f6089266e7f660afc38e1f8))
* Bump the nuget-updates group with 5 updates ([#295](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/issues/295)) ([538e316](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/commit/538e31654ef083d7ac48e7b5936b8e34fd6df15d))
* Bump xunit.runner.visualstudio from 4.0.0 to 4.0.1 ([#262](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/issues/262)) ([caf8333](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/commit/caf833302055d6f60ec5221af9058bdf6b13df52))


### Tests

* benchmark and cross-check every competitor ([#239](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/issues/239)) ([b492abf](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/commit/b492abfb3720a1ed7305a8e2b6b35674cbbf2b82))

## [1.1.0](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/compare/v1.0.53...v1.1.0) (2026-09-09)


### Features

* add FXMacroData macro data integration ([#136](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/issues/136)) ([2625e50](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/commit/2625e50d15924ff9d5f52f0fb0bf49a64c078574))


### Bug Fixes

* **alpaca:** tolerant account fetch — don't require pattern_day_trader ([#135](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/issues/135)) ([c9749a2](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/commit/c9749a26cc228ce2641e61a7d6a42bb28d1fe3c2))
* map nonstandard batch indicator names ([#137](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/issues/137)) ([1ee82f4](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/commit/1ee82f471dfd80158ebe19e6c55fc2b82181db1b))
* **sourcegen:** format numeric defaults with InvariantCulture ([#138](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/issues/138)) ([be48580](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/commit/be4858011a2c0268499bb0854fc53a3996226e3b))
* unblock ci, restore net461, add net8.0, and fix signal pattern and volume index defects ([#144](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/issues/144)) ([6c7618d](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/commit/6c7618dfb3ed543675da1e10e9090ca23d574007))


### Dependencies

* Bump FluentAssertions from 8.9.0 to 8.10.0 ([#153](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/issues/153)) ([cdd8d1b](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/commit/cdd8d1b02c37e45713442572530e3f14bbc28500))
* Bump Microsoft.CodeAnalysis.Analyzers and Microsoft.CodeAnalysis.CSharp ([#155](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/issues/155)) ([f4a38bf](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/commit/f4a38bf7cb513f9aecdb6062e14731207afa2c8c))
* Bump NSubstitute from 5.3.0 to 6.2.0 ([#156](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/issues/156)) ([4671158](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/commit/4671158a258b91a69082b7874757623074df3201))
* bump system.buffers to 4.6.1, restoring the net461 build ([5eb078b](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/commit/5eb078ba31c06033e5ef780b663fc0d50c9de406))
* Bump System.Linq.Async from 6.0.1 to 7.0.1 ([#158](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/issues/158)) ([2e0a4fd](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/commit/2e0a4fdd30ab27a9722c7492e8bb5fb8ab79b096))
* Bump System.Memory from 4.6.0 to 4.6.3 ([#159](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/issues/159)) ([68e945b](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/commit/68e945b6666020d4e8e1ffb422e169da5977e40d))
* Bump System.Text.Json from 6.0.11 to 10.0.12 ([#160](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/issues/160)) ([1651d76](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/commit/1651d769175669dbc987c811d745ac50aca17b1f))
* Bump xunit from 2.7.0 to 2.9.3 ([#161](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/issues/161)) ([fbd71e3](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/commit/fbd71e3d475648316889aec32369edf0c5a5e1e3))
* Bump xunit.runner.visualstudio from 2.5.7 to 4.0.0 ([#162](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/issues/162)) ([a602eb7](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/commit/a602eb706e58b81969e7b3fd58057469ebe1f5df))
* Bump Xunit.SkippableFact from 1.5.23 to 1.5.85 ([#163](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/issues/163)) ([01dc696](https://github.com/Ooples-Finance-LLC/OoplesFinance.StockIndicators/commit/01dc69621ebe8acd5c22c8377d32e4eae8fe4b22))
