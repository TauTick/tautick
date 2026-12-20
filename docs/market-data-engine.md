# Market Data Engine

The headless .NET market data session publishes trades, bars and resting depth at completed source positions. The [Replay Inspector](replay-inspector.md) consumes these outputs for recorded replay and a simulated live feed. The [time-bar contract](time-bars.md) defines clock, coverage and correction behavior.

The Inspector caches one recording's UTC day for interval selection. The month catalog, real provider connection, main-workspace integration and strategy workflow below are proposals. [What works in each host](platform-status.md)

## Starting point

| Delivered today | What to build on it |
| --- | --- |
| The daily Databento reader translates MBO records, resolves the selected contract and preserves the source position and both timestamps. | Keep DBN, compression and CME flag interpretation in the adapter. Use the [trade/bar fixtures](time-bars.md#scope-and-verification) when changing normalization. [Reader](../src/TauTick.Adapters.Databento/DatabentoMboReader.cs) |
| The headless session owns the source cursor and book. The CLI and other consumers can observe quotes and quantities at each completed event. | Keep completed-event publication consistent across headless callers and the Inspector. [Session contract](replay-workflow.md#headless-session) · [CLI](../src/TauTick.Replay/ReplayCommand.cs) |
| The chart, CSV importer and current bar-based studies use fixed-duration bars. A `BarDataset` requires unique, increasing UTC starts and a common positive interval. | Reuse this representation for compatible historical time bars. A tick bar can share a timestamp with the next bar, so it needs source-position identity. Keep the existing CSV and study contracts usable. [Bar dataset](../src/TauTick.MarketData/BarDataset.cs) · [Study contract](../src/TauTick.Studies/StudyContracts.cs) |

The [architecture reference](architecture.md) inventories shipped code. The [replay workflow](replay-workflow.md) contains the command, reference-day measurements and the trader-facing scenarios. The design below extends those delivered contracts. Its scenarios describe proposed acceptance wherever the corresponding integration is still open.

## Practices from NautilusTrader and ATAS

TauTick will keep its C# engine for now. The [evaluation of NautilusTrader’s Rust backtester](nautilustrader-evaluation.md) compares four adoption options and reports a one-day C# and Rust benchmark for minute candles. The next proposed check is to reproduce each VWAP signal at the same completed event in a scan and in replay, then test whether a local trade index speeds up searches without changing the signals.

NautilusTrader’s release 1.231.0 documents how its headless engine handles sessions and historical data. ATAS’s public product and SDK guides describe what a trader can inspect and which inputs each view requires. The right column specifies TauTick’s proposed behavior and the fixtures that will verify it.

| Observed platform behavior | TauTick decision and acceptance check |
| --- | --- |
| NautilusTrader shares a common core across backtest and live adapters. ATAS can drive several replay windows from one clock. [NautilusTrader environments](https://github.com/nautechsystems/nautilus_trader/blob/27a8e54e7ac3c57d6cbf8891f0283dfbaee97317/docs/concepts/architecture.md#L230-L248) · [ATAS multi-window replay](https://atas-ltd.freshdesk.com/en/support/solutions/articles/72000662219-replay-trading-simulator-in-atas) | Give each session one cursor and one writer. In tasks 1 and 3, drive the same normalized fixture from a file and a simulated live source with different batch sizes. Compare every completed cursor, trade, bar and selected depth level. Adding a second observer must leave the number of book updates unchanged. |
| NautilusTrader has a bounded recent-bar cache, a separately writable historical catalog and an option to retain a partially built bar after a historical request. [Recent cache](https://github.com/nautechsystems/nautilus_trader/blob/27a8e54e7ac3c57d6cbf8891f0283dfbaee97317/docs/concepts/cache.md#L120-L130) · [Catalog writes](https://github.com/nautechsystems/nautilus_trader/blob/27a8e54e7ac3c57d6cbf8891f0283dfbaee97317/docs/concepts/data/index.md#L780-L805) · [Historical handoff](https://github.com/nautechsystems/nautilus_trader/blob/27a8e54e7ac3c57d6cbf8891f0283dfbaee97317/nautilus_trader/common/actor.pyx#L3976-L3987) | Store ordered trades and commonly reused bars. In tasks 4–5, open saved minute candles, request a new tick series, then reopen the minute series without rebuilding it. Warm up a 100-tick series with 150 trades from its anchor. The first streamed close must be trade 200, matching an uninterrupted run. |
| NautilusTrader distinguishes trade input from bar-to-bar aggregation. ATAS exposes individual prints and a cumulative trade that can receive further updates. [NautilusTrader bar inputs](https://github.com/nautechsystems/nautilus_trader/blob/27a8e54e7ac3c57d6cbf8891f0283dfbaee97317/docs/concepts/data/index.md#L150-L162) · [ATAS trade callbacks](https://docs.atas.net/en/chart-indicators/market-data/cumulative-trades.html) | In task 2, count each normalized print once for volume, tick count and footprint totals. The existing trade-with-fills fixture must count the trade once. If a later adapter supplies only grouped executions, declare that granularity. Exact print-count bars require individual prints. |
| ATAS replay selects data according to the view. Candles support bar studies, ticks supply footprint detail, and Heatmap and SmartDOM require recorded book changes. Its replay panel also offers a one-bar step. [ATAS replay data and controls](https://atas-ltd.freshdesk.com/en/support/solutions/articles/72000662219-replay-trading-simulator-in-atas) | In task 3, advertise coverage per source and range. A trades-only fixture must show trade-derived candles and report resting depth unavailable. With book data, the inspector's **Step event** must reveal a deeper cancellation inside an unfinished candle. A future **Next bar** command can advance the same session repeatedly. |
| ATAS publishes a changed price level's new total, with zero marking removal. Its individual-order interface depends on the connector and feed. [Level updates](https://docs.atas.net/en/common-api/market-data.html) · [Individual orders](https://docs.atas.net/en/chart-indicators/market-data/mbo.html) | In task 7, declare whether the feed supplies best quotes, aggregated levels or individual orders, including any depth limit. For an aggregate feed, consecutive totals of 7 then 12 leave 12 at that price. For the current MBO adapter, an add of 5 to an existing 7 also leaves 12. Only the MBO fixture can answer which order contributed the 5. A price outside supplied depth has unknown quantity. |
| ATAS's DOM Levels inspection identifies quantities at candle close. Its developer guide recommends calculating outside the draw callback and rendering visible bars. [DOM Levels](https://help.atas.net/en/support/solutions/articles/72000602241) · [Indicator rendering](https://docs.atas.net/en/chart-indicators/performance.html) | In task 6, distinguish exact quantity at the cursor from a time-bucket summary. Start a known offer level at zero. Add 12 and cancel 12 in separate completed events before the next paint. Exact quantities must read 0, 12, 0. A bucket displaying the maximum must show 12 and one displaying the closing value must show 0. A missing-depth interval must remain unavailable. |

One upstream default matters even on a liquid contract. The NautilusTrader v1 trade handler passes the tick's initialization timestamp to its bar builder. TauTick uses exchange time for time-bar membership and publishes a print at its completed source cursor. A future strategy runner must preserve that visibility. Give task 2 a trade executed just before a 15-second boundary and received just after it. Its price belongs to the earlier interval and first becomes visible at its recorded cursor. [NautilusTrader trade handler](https://github.com/nautechsystems/nautilus_trader/blob/27a8e54e7ac3c57d6cbf8891f0283dfbaee97317/nautilus_trader/data/aggregation.pyx#L409-L425)

For the live handoff in task 7, NautilusTrader's Binance adapter buffers deltas during a snapshot request and skips updates already covered by that snapshot. Its OKX adapter checks the venue's sequence linkage and enters recovery when continuity breaks. Give the simulated live feed an explicitly contiguous sequence. Buffer 99–102 while snapshot 100 loads, apply 101 and 102 once each, then deliver 104 with 103 missing. Depth becomes unavailable until reinitialized, while an independently continuous trade stream can still build candles. Use the adapter's documented continuity rule. Sequence jumps alone are expected in the single-symbol CME extract. [Binance snapshot handoff](https://github.com/nautechsystems/nautilus_trader/blob/27a8e54e7ac3c57d6cbf8891f0283dfbaee97317/nautilus_trader/adapters/binance/data.py#L431-L453) · [OKX sequence recovery](https://github.com/nautechsystems/nautilus_trader/blob/27a8e54e7ac3c57d6cbf8891f0283dfbaee97317/crates/adapters/okx/src/book_sync.rs#L122-L175)

Use invented inputs for these proposed checks. The 100× target requires an achieved-speed measurement for the selected TauTick workload.

## Who owns what

**Proposed architecture.** The recording-to-session and Inspector paths exist. The live provider, shared workspace sessions, strategy runner, general history catalog and warmup paths show the intended design. For the actual project graph see [architecture](architecture.md).

```mermaid
flowchart LR
    File["Recording adapter"] --> Session["Market data session"]
    Live["Live adapter"] --> Session
    Session --> Ordered["Every completed event"]
    Ordered --> Runner["Headless studies and strategy tests"]
    Session --> Frames["Prepared display updates"]
    Frames --> Inspector["Replay Inspector"]
    Frames --> Desktop["TauTick workspace"]
    Session --> Catalog["History writer and local catalog"]
    Catalog --> History["Historical range reader"]
    History -->|Warmup| Session
    History --> Inspector
    History --> Desktop
    History --> Runner
```

The host selects a source and opens a **market data session** for a contract. The session owns the cursor, processing clock, active book and requested calculations. The historical adapter reads files. A live adapter owns connection, subscription, initialization and recovery. Both provide ordered updates and source status. A live feed can supply only trades or quotes, and a recording can have depth for only part of the range. Expose availability per input, contract and range.

Consumers need three operations. These are use cases for the interface, independent of its eventual .NET spelling.

| Operation | Contract |
| --- | --- |
| Open and observe a session | Report source, contract, capabilities, current position and readiness. Once an event completes, an exact consumer sees its ordered trades, requested bar updates and book state at that cursor. Slow exact consumers apply backpressure in replay. Display consumers receive owned updates safe to retain until the next paint. |
| Read a series over a range | Request a contract, bar definition, range and source revision. Return bars in order plus coverage, including preparation, known quiet intervals and missing inputs. A chart can browse a whole month without allocating a month's orders. A replay or strategy query also supplies an **as-of cursor** that limits what it can see. |
| Control the active source | A recording offers step, paced play, pause and unrestricted run. Seek becomes available once correct restoration exists. A live source offers connect, follow, disconnect and recovery status. The UI enables the commands the session supports. Freezing the display can hold a frame while live ingestion continues. |

One session applies each update once. Two linked views at the same replay position share the session and its book. An independently seekable view owns another cursor and mutable state. Both can reuse immutable history. The engine can run on a background worker in the inspector or entirely headless. A paint callback, a JSON serializer and a slow display subscriber must never own or mutate the book.

The headless runner advances a market clock directly to the next input or eligible timer. Recorded-pace or 100× playback adds a wall-clock wait at the host when it is ahead of schedule. Running unrestricted omits the wait. A paused market clock cannot expire a strategy timer. Specify how timers at an event's timestamp are ordered against that event and verify the same rule in step, replay and simulated live.

## Ordering, clocks and recovery

- **Cursor and publication.** Preserve the concrete instrument, source identity, ordered position, exchange and receive nanoseconds, and quality flags. The daily CLI's one-based record number stays meaningful within its file. A multi-file cursor also needs a recording and segment identity. A live adapter supplies a position within a connection or capture generation. Equal timestamps, no-action event closures and events spanning input buffers are normal. Emit only complete events for that instrument. An event can complete several bars and the consumer receives them in order.
- **Market time and playback speed.** Use source order for applying updates. Specify the timestamp basis for each series. The implemented time bars use exchange time with UTC half-open intervals `[start, end)`. A trade exactly at the right edge opens the next bar. A boundary or end of coverage must be established before publishing a bar as final. A buffer ending or the UI pausing establishes neither. If a late print would revise a finalized interval, mark the affected series for correction and retain the input. Make the revision visible to readers. Test this policy before persisting a format.
- **Availability.** A completed initialization makes depth readable. A valid level can contain zero. Missing initialization, a reported gap or a truncated event carries an explicit unavailable state. Losing depth and losing trade coverage are separate conditions. A reconnect starts a new source generation. Resume valid depth after verified continuity or a fresh initialization and ordered catch-up. Prevent delivery of frames from a superseded session after a seek, switch or close.
- **Resource ownership.** An exact observer may inspect an in-process book synchronously at the completed cursor. A renderer gets an immutable frame or owned bounded slice. Bound queues and cancel outstanding reads on close. In live mode, if input loss is unavoidable, report the discontinuity and recover according to the affected input. A slow UI can coalesce frames. A resting-liquidity heatmap needs all relevant depth changes over time, including a level that appears and disappears between two paints. Calculate those changes before display updates are coalesced.

## Bars and the month catalog

The workspace and Inspector already share a streaming import that caches one UTC day's 15-second intervals, coverage and replay boundaries. The [workspace](workspace.md#browse-several-daily-recordings) now combines projections of selected days for historical candles. The wider catalog below would persist series across days and answer range requests. Measurements cover one production-day cache miss and an earlier 26-file prototype. [Day import and replay](replay-inspector.md#browse-a-recording) · [Historical candle benchmark](historical-candle-generation.md)

The [local market data library](local-market-data.md) would resolve each requested series independently. A month of M1 bars and ordered trades is one useful test case. A trader with only M15 bars could open those directly. Build missing ranges on request and reuse compatible results. Keep the original recording as the reference for order-book replay.

The engine's public contract is the bar definition, provenance and coverage. Retain the actual source for each interval, whether [selected by the trader or chosen automatically](adr/0007-load-history-and-choose-its-source.md). The [storage decision](local-market-data.md#storage-decision) assigns file locations, revisions, coverage and cache metadata to SQLite. C# readers and writers use indexed binary files for bars and individual executions. The [headless comparison](local-storage-evaluation.md) measured the storage options separately.

| Request | Suggested first implementation |
| --- | --- |
| A month of candles | Read compatible saved bars by contract, timeframe and range. Draw the visible portion. Prepare additional history when the trader requests it. |
| Five- or 15-minute candles | Roll up aligned minute bars whose clock, session, source revision, empty-interval policy and coverage match. Use the first traded open, highest traded price, lowest traded price, last traded close and summed volume. A known empty minute contributes zero volume. A missing minute makes the result incomplete. |
| 15-second candles | Build from ordered trades and save the requested range if useful. A compatible finer time series can also supply an exact rollup. One-minute OHLCV has already lost the four subintervals. |
| 500-tick candles | Count 500 executed trade prints in source order. One 20-contract print advances the count by one and adds 20 to volume. Keep fill attribution separate from counted trades. Identify bars by their first and last contributing positions, including an ordinal within the event when necessary. |
| Footprints, profiles and resting liquidity | Use trades at price for footprints and volume profiles. Preserve unknown aggressor side. Use ordered book changes and valid starting depth for the resting-liquidity heatmap. Switching a candle to a footprint keeps its original bar membership. |

For the first ES tick series, the proposed anchor is the named exchange session open. A UTC file boundary can fall inside that session. Preserve a short final group as partial. Opening mid-session requires earlier trades from the anchor or a verified checkpoint containing the partial bar and its exact cursor. If that history is missing, expose the missing coverage. Record the calendar and its version, including holidays and daylight-saving transitions.

Key a stored series by source identity, input revision, contract, calculation version and bar definition, including price basis, clock, alignment, session and empty-interval rules. Persist exact range coverage and completion status. Build in bounded chunks and publish completed chunks atomically so a canceled import can resume. Record dependencies so replacing one input segment invalidates affected bars, through the next reset when trade counts carry forward. An in-memory cache can evict unused pages independently of the durable catalog.

Browsing may show a completed candle for the whole interval. During replay the current candle includes only trades observed through the cursor, even if its final OHLCV is already on disk. A strategy subscribing to closed bars gets that bar only when its closing condition is known. A later correction becomes observable at its own source position. Replaying an earlier decision must reproduce what was known then. The choice of bars, trades, quotes or full depth belongs to the strategy's declared inputs.

## Inspector and live handoff

The inspector is a separate Avalonia executable. It opens on a deterministic synthetic recording and supports local daily DBN files. Play, Pause and Step operate on complete market events. The inspector shows both clocks and their quality, contract, cursor, availability, best quotes and quantities, selected-price depth, latest trade and the 15-second candle through that cursor. It uses the shared UI theme and chart control. See the [launch and fixture guide](replay-inspector.md).

The simulated-live adapter publishes normalized updates in bounded batches. The inspector follows that stream automatically and shows connection status. When switching sessions, the inspector keeps the previous frame visible until the replacement has a completed position, then switches its label and data together. A real provider connection and production workspace integration remain later milestones.

### Generated UTC days

`SyntheticRecipe.OpenDay(date)` returns a fresh, forward-only `IOrderBookSource` for SYN-GEN, instrument ID 1, with a tick size of 0.25. Version 1 initializes a SplitMix64 sequence from the seed and UTC date. The inclusive recipe dates control which days can open. A day's revision identifies the generator version, instrument, seed and selected date. Opening the same date from overlapping recipes with these inputs produces identical records. [Recipe contract](../src/TauTick.MarketData/SyntheticRecipe.cs) · [Version 1 generator](../src/TauTick.MarketData/SyntheticDayGenerator.cs)

Each day starts at record 1 with a clear and two adds. The snapshot publishes at record 3 with 12 bid at 99.75 and 16 offered at 100. Each 15-second interval contains two executions. Each execution and its two quote updates form one completed event. The source supplies exchange and receive times in Unix nanoseconds and confirms trade coverage through each published execution. A final record confirms coverage through the exclusive end of the UTC day. In all, a day has 34,564 records and 5,760 priced intervals.

For 2028-02-29 with seed 34, record 4 trades five at 100. The event closes at record 6 with 16 bid at 99.75 and 11 offered at 100. Record 7 trades two at 99.75 and publishes at record 9. The candle then has open/high 100, low/close 99.75 and volume seven. Historical import and interval replay use independent cursors on the same generated day, through `RecordedDay.Import`, `MarketDataSession` and `IntervalReplay`. [Pinned fixture](../tests/TauTick.MarketData.Tests/SyntheticRecipeTests.cs) · [Inspector workflow](replay-inspector.md#generate-synthetic-data)

## Delivery order and acceptance

Rows 1–3 describe the delivered session, time bars and Inspector and their original acceptance scenarios. Consult the [Inspector validation record](replay-inspector.md#day-comparison-and-measurements) for the actual checks. A single recorded-day cache and sequential preparation of a selected interval now exist. Rows 4–8 retain the broader proposals, including catalog-backed month browsing, general seeking and workspace adoption. Their order is a design suggestion.

| Order | Deliverable | Acceptance check |
| --- | --- | --- |
| 1 | **Extract a headless market data session.** Move sequential orchestration behind a reusable interface. Give it an in-memory source and the current recording adapter. Let the CLI call the session to run to EOF, and let an inspector caller advance by one complete event. | Run the same synthetic recording through both sources. Two observers get identical complete positions and quantities, with one book application per input. Repeated stepping and running to EOF agree with the CLI. A gap, an equal timestamp and truncation remain distinguishable. |
| 2 | **Publish normalized trades and build time bars.** Implement 15-second and one-minute trade bars, their partial state and aligned five- and 15-minute rollups. | Test trade-with-fills, exact interval edges, empty minutes, missing coverage and a partially formed candle. Direct aggregation and compatible rollups agree. Moving a read-buffer boundary between tied timestamps leaves the results identical. |
| 3 | **Ship the Replay Inspector.** Open a local recording, select a price, step, play and pause on a worker. Give the inspector a simulated live source that pushes the fixture in batches and advertises follow capability. Bind both sources to one display. | At a chosen event the native inspector and CLI report the same book. See a deeper level shrink while the best quote stays unchanged. The displayed candle stops at the cursor. Switch to the simulated live session and verify identical display values at matching positions. Exercise open, step, pause, switch and close on Windows and Linux. |
| 4 | **Prepare and browse a month.** Serve saved bars to the inspector and test reusing normalized trades for a requested 15-second range. | Reopen the month from saved bars without decoding MBO again. Compare first import, cold reopen and warm range reads. Interrupt and resume a build. Gaps remain visible and completed ranges match direct calculation. |
| 5 | **Add trade-count bars and repeatable headless tests.** Implement session anchoring, partial-bar restoration and a strategy runner that can consume closed bars or ordered events. | Compare 500-tick results from session open and a mid-session restart. A sample strategy reports the same signals and source positions at 1×, 100× requested speed and unrestricted replay. Measure actual throughput independently of rendering. |
| 6 | **Inspect resting liquidity through time and seek.** Daily workspace replay delivers one price per chart with bounded event history and an exact return to the book and candle. Longer investigations may need checkpoints or independently readable chunks. [Delivered workflow](workspace.md#inspect-resting-liquidity) | Transient levels and gaps survive display throttling. Compare first visits, revisits and uninterrupted replay at the same event. [Recorded measurements](workspace-validation.md#selected-price-history) |
| 7 | **Connect the first read-only live feed.** Extend the inspector's simulated-live fixture with disconnect, recovery and stale queued frames. Implement the chosen provider's initialization and continuity rules in its adapter. | Both transports produce the same completed state for equivalent normalized inputs. A disconnect invalidates affected coverage and recovery establishes a valid book. Replaying a captured test interval reproduces the observed state at selected positions. |
| 8 | **Adopt sessions in the production workspace.** Bind an existing chart group to the inspector-tested session outputs. This can start with the recording and simulated-live sources once task 3 is ready. | Switch the group between replay and live, preserve its settings, reject stale frames and leave another group's cursor independent. Two linked charts and a newly attached study agree with the uninterrupted reference at the same cursor. |

### First fixture and performance record

Extend the existing [synthetic MBO fixture](../tests/TauTick.Adapters.Databento.Tests/SyntheticMboFile.cs). Include a complete snapshot, a deeper cancellation, two complete events sharing a timestamp, a trade with several fills, a no-action close, a gap and reinitialization. In the bar fixture, place trades immediately before and exactly on a 15-second boundary, leave one known quiet minute and one uncovered minute, and end a session with fewer than the tick threshold. Keep expected positions, quantities, bar membership and availability hand-checkable. Compare every consumer against those expected values independently of which source supplied them.

For example, use these invented trades at three successive completed cursors. Each row is a separate event. Let the second event also contain two fills attributed to its single three-contract trade.

| Cursor | UTC time | Print | Expected result through that cursor |
| --- | --- | --- | --- |
| A | 12:00:14.999999999 | 2 at 100 | The first 15-second bar has volume 2. A two-tick bar has one print so far. |
| B | 12:00:15.000000000 | 3 at 101 | The next 15-second bar opens at 101 with volume 3. The two-tick bar closes at 101 with volume 5. |
| C | 12:00:15.000000000 | 1 at 99 | The same 15-second bar now has low 99 and volume 4. The next two-tick bar has one print. |

A replay stopped at B must show the state in row B even if a cached candle already includes C. Split the recording between B and C, deliver them together from simulated live, and repeat with both delivered before a single UI paint.

Record **achieved replay speed** as covered market duration divided by elapsed processing time, alongside records/events per second, peak process memory, I/O and strategy workload. State the clock coverage used in that ratio so a weekend cannot inflate the result. Benchmark bar-only and event/depth strategies separately. For the month chart, time import, range loading, first usable frame and interaction independently. Record machine, build, input coverage and cold/warm cache state. The TAU-15 measurements establish sequential book throughput on one day. The [Inspector record](replay-inspector.md#day-comparison-and-measurements) measures specific day opens and interval preparations. The 100× strategy run and month catalog still need their own measurements.

### Decisions to settle with fixtures

Before publishing catalog-wide reusable series, confirm the ES session calendar and how the [implemented time-bar correction rules](time-bars.md) carry across days. Test the SQLite schema and versioned binary layout together on the [first range lookup](local-storage-evaluation.md#smallest-implementation-step). Choose checkpoint spacing from measured read, write, seek and storage costs. Choose a live provider when its timestamps, trade granularity, initialization and recovery can be checked against the same fixtures. Strategy signal evaluation comes first. Order matching, simulated fills and brokerage need their own execution design.

### Recorded workspace replay groups

The recorded subset of workspace adoption is implemented through a shared owner and
all supported timeframes from one sequential session. Event Step and UTC Seek retain
complete-event boundaries; exact saved cursors distinguish equal timestamps. See
[workspace group behavior](workspace.md#replay-groups) and its validation record.
Live group switching, generalized checkpoints and experiment storage remain proposed.
