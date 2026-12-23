# Market Data Engine

The [research workspace](research-workspace.md#clock-and-navigation) implements multi-recording replay, explicit detail, bounded read-ahead and direct seeking. Its [bar and liquidity rules](research-workspace.md#display-and-bar-rules) describe the first supported subset of these proposals.

The headless .NET market data session publishes trades, bars and resting depth at completed source positions. The [Replay Inspector](replay-inspector.md) consumes these outputs for recorded replay and a simulated live feed. The [time-bar contract](time-bars.md) defines clock, coverage and correction behavior.

The workspace and Inspector share a recorded-day cache. The [history reader](local-history.md) serves Research and the command line. It shares indexed bars and trades across daily recordings and supports [exchange sessions and dated contract rolls](local-history.md#trading-sessions-and-contract-rolls). The [backtest preflight](#backtest-preflight-and-missing-data) and wider catalog below describe agreed behavior for future work. [What works in each host](platform-status.md)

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
| ATAS replay selects data according to the view. Candles support bar studies, ticks supply footprint detail, and Heatmap and SmartDOM require recorded book changes. Its replay panel also offers a one-bar step. [ATAS replay data and controls](https://atas-ltd.freshdesk.com/en/support/solutions/articles/72000662219-replay-trading-simulator-in-atas) | In task 3, advertise coverage per source and range. A trades-only fixture must show trade-derived candles and report resting depth unavailable. With book data, the inspector's **Step event** must reveal a deeper cancellation inside an unfinished candle. Research replay offers **Next candle** for this move. |
| ATAS publishes a changed price level's new total, with zero marking removal. Its individual-order interface depends on the connector and feed. [Level updates](https://docs.atas.net/en/common-api/market-data.html) · [Individual orders](https://docs.atas.net/en/chart-indicators/market-data/mbo.html) | In task 7, declare whether the feed supplies best quotes, aggregated levels or individual orders, including any depth limit. For an aggregate feed, consecutive totals of 7 then 12 leave 12 at that price. For the current MBO adapter, an add of 5 to an existing 7 also leaves 12. Only the MBO fixture can answer which order contributed the 5. A price outside supplied depth has unknown quantity. |
| ATAS's DOM Levels inspection identifies quantities at candle close. Its developer guide recommends calculating outside the draw callback and rendering visible bars. [DOM Levels](https://help.atas.net/en/support/solutions/articles/72000602241) · [Indicator rendering](https://docs.atas.net/en/chart-indicators/performance.html) | In task 6, distinguish exact quantity at the cursor from a time-bucket summary. Start a known offer level at zero. Add 12 and cancel 12 in separate completed events before the next paint. Exact quantities must read 0, 12, 0. A bucket displaying the maximum must show 12 and one displaying the closing value must show 0. A missing-depth interval must remain unavailable. |

One upstream default matters even on a liquid contract. The NautilusTrader v1 trade handler passes the tick's initialization timestamp to its bar builder. TauTick uses exchange time for time-bar membership and publishes a print at its completed source cursor. A future strategy runner must preserve that visibility. Give task 2 a trade executed just before a 15-second boundary and received just after it. Its price belongs to the earlier interval and first becomes visible at its recorded cursor. [NautilusTrader trade handler](https://github.com/nautechsystems/nautilus_trader/blob/27a8e54e7ac3c57d6cbf8891f0283dfbaee97317/nautilus_trader/data/aggregation.pyx#L409-L425)

For the live handoff in task 7, NautilusTrader's Binance adapter buffers deltas during a snapshot request and skips updates already covered by that snapshot. Its OKX adapter checks the venue's sequence linkage and enters recovery when continuity breaks. Give the simulated live feed an explicitly contiguous sequence. Buffer 99–102 while snapshot 100 loads, apply 101 and 102 once each, then deliver 104 with 103 missing. Depth becomes unavailable until reinitialized, while an independently continuous trade stream can still build candles. Use the adapter's documented continuity rule. Sequence jumps alone are expected in the single-symbol CME extract. [Binance snapshot handoff](https://github.com/nautechsystems/nautilus_trader/blob/27a8e54e7ac3c57d6cbf8891f0283dfbaee97317/nautilus_trader/adapters/binance/data.py#L431-L453) · [OKX sequence recovery](https://github.com/nautechsystems/nautilus_trader/blob/27a8e54e7ac3c57d6cbf8891f0283dfbaee97317/crates/adapters/okx/src/book_sync.rs#L122-L175)

Use invented inputs for these proposed checks. The 100× target applies only to the proposed headless strategy benchmark. Measure the achieved speed for the selected workload. [Interactive replay speeds](charting-mvp.md#replay-navigation) remain open.

### How NautilusTrader connects indicators to data

In [NautilusTrader 2.0.0rc11](https://github.com/nautechsystems/nautilus_trader/releases/tag/v2.0.0rc11), the [strategy example](https://github.com/nautechsystems/nautilus_trader/blob/94490f6e9c61db83253c19a082f45c4ab1079772/docs/concepts/strategies.md#L252-L285) registers two moving averages for a bar type, requests history and subscribes to updates. The actor updates registered indicators [before the strategy receives a bar](https://github.com/nautechsystems/nautilus_trader/blob/94490f6e9c61db83253c19a082f45c4ab1079772/crates/common/src/actor/data_actor.rs#L1075-L1094). The strategy can [check readiness](https://github.com/nautechsystems/nautilus_trader/blob/94490f6e9c61db83253c19a082f45c4ab1079772/crates/common/src/actor/indicators.rs#L328-L345) before acting.

The [bar engine](https://github.com/nautechsystems/nautilus_trader/blob/94490f6e9c61db83253c19a082f45c4ab1079772/crates/data/src/engine/bar.rs#L890-L945) can select a trade, quote or external bar subscription from a bar definition. For nested calculations, the [RSI implementation](https://github.com/nautechsystems/nautilus_trader/blob/94490f6e9c61db83253c19a082f45c4ab1079772/crates/indicators/src/momentum/rsi.rs#L116-L160) creates and updates its own two averages and checks both. These examples show automatic delivery and explicit composition. They provide no evidence of a general resolver for arbitrary custom indicators and their warmup. TauTick will [resolve those declared dependencies](#resolving-indicator-and-strategy-dependencies) before evaluation.

## Who owns what

**Proposed architecture.** The recording-to-session and Inspector paths exist, as do [recorded workspace replay groups](#recorded-workspace-replay-groups). The live provider, strategy runner, general history catalog and warmup paths show the intended design. For the actual project graph see [architecture](architecture.md).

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
    Catalog --> History["Shared range reader"]
    History -->|Warmup| Session
    History --> Inspector
    History --> Desktop
    History --> Runner
```

The host selects a source and opens a **market data session** for a contract. The session owns the cursor, processing clock, active book and requested calculations. The historical adapter reads files. A live adapter owns connection, subscription, initialization and recovery. Both provide ordered updates and source status. A live feed can supply only trades or quotes, and a recording can have depth for only part of the range. Expose availability per input, contract and range.

Consumers need three operations.

| Operation | Contract |
| --- | --- |
| Open and observe a session | Report source, contract, capabilities, current position and readiness. Once an event completes, an exact consumer sees its ordered trades, requested bar updates and book state at that cursor. Slow exact consumers apply backpressure in replay. Display consumers receive owned updates safe to retain until the next paint. |
| Read a series over a range | Ask for a contract, interval and detail. The [reader](#reading-history-in-browsing-and-replay) applies source selection and visibility rules and returns the data, provenance and coverage together. |
| Control the active source | A recording offers step, paced play, pause and unrestricted run. Seek becomes available once correct restoration exists. A live source offers connect, follow, disconnect and recovery status. The UI enables the commands the session supports. Freezing the display can hold a frame while live ingestion continues. |

One session applies each update once. Two linked views at the same replay position share the session and its book. An independently seekable view owns another cursor and mutable state. Both can reuse immutable history. The engine can run on a background worker in the inspector or entirely headless. A paint callback, a JSON serializer and a slow display subscriber must never own or mutate the book.

The headless runner advances a market clock directly to the next input or eligible timer. Paced playback adds a wall-clock wait at the host when it is ahead of the selected speed. Running unrestricted omits the wait. A paused market clock cannot expire a strategy timer. Specify how timers at an event's timestamp are ordered against that event and verify the same rule in step, replay and simulated live.

## Reading history in browsing and replay

Use [one interface](adr/0008-share-history-reads-between-browsing-and-replay.md) for a chart, study or strategy requesting the same range. The existing [in-memory session queries](time-bars.md#headless-queries) provide the reference behavior for completed events. The [multi-day catalog](local-history.md) lets a caller read history after restart without first running a replay.

Expose dedicated asynchronous methods by data type. The caller chooses how to receive the range. For example, consider ESZ6 trades on 28 October 2026 from 12:00 to 12:01 UTC.

| Delivery | Example call | What the caller receives |
| --- | --- | --- |
| Snapshot | `reader.GetTradesAsync(instrument, startUtc, endUtc, cancellationToken)` | One result with all visible trades and coverage for the minute. A study can inspect the excursion beyond VWAP without moving the playhead. |
| Stream | `reader.StreamTradesAsync(instrument, startUtc, endUtc, cancellationToken)` | The same history in bounded batches. A scan can process a much longer range without retaining all its trades. |

Both range methods capture the visibility limit when the request starts. A slow reader keeps that limit across batches even if replay advances. Changing the batch size must leave the combined trades, source positions and coverage identical to the snapshot, including for a quiet minute or a gap.

The [headless implementation](local-history.md#range-and-cursor-contract) covers trades and time bars. Use `GetBarsAsync` and `StreamBarsAsync` for candles, supplying the bar definition and a UTC range. The reader returns each whole intersecting candle. Return the coverage, closure and correction state of each interval alongside its values. The planned `GetQuotesAsync` and `GetOrderBookAsync` methods will share the same source selection, cache lookup and coverage rules.

| Part of the lookup | Contract |
| --- | --- |
| Request | Identify the dated contract, half-open UTC interval `[start, end)` and detail, such as individual trades or a particular bar definition. Use [automatic or explicit source selection](local-market-data.md#how-tautick-chooses-the-data). |
| Browsing | Read through the selected source revisions, including late corrections. Preserve any gaps or unfinished intervals. |
| Replay or strategy | The engine binds the reader to the run's inputs and completed event at the time of the request. Apply that limit to observations, coverage, bar closure and corrections, even if the read finishes after replay advances. |
| Result | Return data the caller can retain, the actual source and revision per segment, the applicable cursor and explicit coverage. Preserve source order and both clocks for trades. Distinguish [quiet, partial and missing intervals](time-bars.md#coverage-and-quiet-intervals). |

For example, a trade executed at 10:14:59.999 UTC appears in an event that completes after 10:15. Browsing the 10:14 minute includes it. A replay paused before that event closes must omit it, even with the whole day cached. Once the event closes, the same request includes the trade and any resulting bar correction. Coverage can also advance at an event with no trades. Test both cases against sequential replay.

Keep provider decoding, revision checks and file I/O in the adapter. The headless engine enforces publication and coverage rules. The host requests [preparation and shared data](local-market-data.md#what-a-load-reads-and-retains) and displays progress. Chart drawing consumes prepared results.

### Starting an interactive backtest

Opening a bookmark in replay leaves the playhead paused at the selected start. Pressing **Start** for a backtest runs [preflight](#backtest-preflight-and-missing-data) and warms up the required calculations. When ready, the session begins playback automatically. The trader can watch the selected interval unfold without first loading it all into memory.

The session reads the required inputs in bounded batches and advances the shared playhead in source order, one completed event at a time. Batch boundaries have no effect on publication. Events without trades can still change depth, confirm coverage or close a bar. A strategy requesting a one-minute snapshot during playback sees only what was known at its decision event.

**Proposed check.** Replay a minute containing a VWAP excursion and a late trade. Pause immediately before the event that publishes the late trade. Read the minute as a snapshot and in batches. Verify identical results, no late trade and an unchanged playhead. Step through the publishing event and repeat. Both new reads must now include the trade exactly once.

### Read-ahead and seeking

During playback, [read ahead automatically](adr/0012-move-the-replay-playhead-and-read-ahead.md) for the group's selected interval and active inputs. Adjust the amount buffered to playback speed and available memory. Honor a manual buffer setting within the [shared memory budget](local-market-data.md#what-a-load-reads-and-retains). A candle-only replay with suitable bars needs no MBO read-ahead. Reading ahead leaves the clock, completed event and visible market state unchanged.

The trader chooses the destination during manual backtesting. The host previews the [target time](charting-mvp.md#replay-navigation) during a drag. Crossing the visible chart edge or the end of the buffer does not trigger a seek or redirect read-ahead. The engine receives one seek for the confirmed destination within the selected replay interval. Replay controls work with or without indicators. Finding the next match for a trading rule belongs to [strategy evaluation](adr/0006-share-strategy-evaluation-between-scans-and-replay.md).

Reuse prepared inputs when available. Moving backward or forward can still require [reconstructing calculations](recorded-session-research.md#warmup-and-seeking) and [restoring depth](local-market-data.md#restoring-depth). During preparation show a loading indicator, keep the last consistent market state and discard superseded results. Publish the new position and state together across the group. Preserve the [gap policy](#backtest-preflight-and-missing-data) when required history is missing.

**Proposed check.** With linked M1 candles and a heatmap, buffer a trade that crosses VWAP. Pause before publication and verify that the candle, VWAP, depth and strategy match the same event in sequential replay. Drag beyond the visible chart and the buffer. Count zero seeks while dragging and one shared seek on confirmation. Seek back before the touch. Compare both destinations with sequential replay, including repeated timestamps. Repeat with a smaller manual buffer and measure memory and time to the first correct frame.

### Automatic replay checkpoints

**Open decision.** [Periodic saves for future seeks](adr/0012-move-the-replay-playhead-and-read-ahead.md#open-question-about-replay-checkpoints) would add work even when a trader plays a session once. The existing [bar-based VWAP](../src/TauTick.Studies/ReplayVwap.cs) already keeps cumulative totals in memory so it can update a forming bar or correct earlier values. A new seek [starts a fresh accumulation](indicators.md#extension-contracts-and-ownership).

**Proposed first test.** Reuse prepared data and advance the active calculations without adding periodic saves. Watch a VWAP touch, jump back to the approach and play through it again. Reconstruct from valid inputs on a backward seek. Compare the result with uninterrupted replay and measure the wait for the first correct frame, first with candles and trades, then with depth. Separate time spent reading and decoding from time spent rebuilding calculations. [Existing seek measurements](workspace-validation.md#native-recorded-day-workload) cover the whole operation.

If repeated reconstruction is costly, test checkpoints for the affected calculation only. Save state at completed events reached during requested work or warmup. Never extend a calculation to create checkpoints. Match source revisions, contract, session, calculation settings and relevant [action history](recorded-session-research.md#warmup-and-seeking). Restore the latest compatible state at or before the target and apply subsequent events in order. Compare the time saved with the extra work and memory during ordinary playback.

### Sharing a recording during replay

The [historical heatmap](research-workspace.md#display-and-bar-rules) is available on request. For future backtest replay, consider a trader reviewing linked M1 candles and resting liquidity for the same contract. When both use the same verified MBO recording, [share the load](local-market-data.md#sharing-a-load-in-progress) and process each event once in the replay group. Executions update the forming M1 candle. Ordered book changes update the heatmap from a valid opening book. Both views show the same completed event, including when a book change leaves the candle unchanged.

Keep trade and depth coverage separate. If the heatmap lacks [valid depth](local-market-data.md#restoring-depth), show it as unavailable while covered candles remain usable. A strategy requiring depth still follows the [gap policy](#backtest-preflight-and-missing-data). Independently seekable groups can reuse immutable inputs while keeping their own books and cursors.

## Ordering, clocks and recovery

- **Cursor and publication.** Preserve the concrete instrument, source identity, ordered position, exchange and receive nanoseconds, and quality flags. The daily CLI's one-based record number stays meaningful within its file. The [multi-file reader](local-history.md#range-and-cursor-contract) qualifies it with a recording path and revision. A live adapter supplies a position within a connection or capture generation. Equal timestamps, no-action event closures and events spanning input buffers are normal. Emit only complete events for that instrument. An event can complete several bars and the consumer receives them in order.
- **Market time and playback speed.** Use source order for applying updates. Specify the timestamp basis for each series. The implemented time bars use exchange time with UTC half-open intervals `[start, end)`. A trade exactly at the right edge opens the next bar. A boundary or end of coverage must be established before publishing a bar as final. A buffer ending or the UI pausing establishes neither. If a late print would revise a finalized interval, mark the affected series for correction and retain the input. Make the revision visible to readers. Test this policy before persisting a format.
- **Availability.** A completed initialization makes depth readable. A valid level can contain zero. Missing initialization, a reported gap or a truncated event carries an explicit unavailable state. Losing depth and losing trade coverage are separate conditions. A reconnect starts a new source generation. Resume valid depth after verified continuity or a fresh initialization and ordered catch-up. Prevent delivery of frames from a superseded session after a seek, switch or close.
- **Resource ownership.** An exact observer may inspect an in-process book synchronously at the completed cursor. A renderer gets an immutable frame or owned bounded slice. Bound queues and release each caller's requests on close. Cancel shared reads only when no consumer needs them. In live mode, if input loss is unavoidable, report the discontinuity and recover according to the affected input. A slow UI can coalesce frames. A resting-liquidity heatmap needs all relevant depth changes over time, including a level that appears and disappears between two paints. Calculate those changes before display updates are coalesced.

## Bars and the month catalog

The workspace and Inspector already share a streaming import that caches one UTC day's 15-second intervals, coverage and replay boundaries. The [workspace](workspace.md#browse-several-daily-recordings) now combines projections of selected days for historical candles. The separate [headless catalog](local-history.md) persists M1 and trades by recording, builds 15-second candles from indexed trades and combines visible contributions across UTC days. Its [Linux measurements](local-history.md#linux-validation-and-timings) cover range requests. Earlier measurements cover one production-day cache miss and a 26-file prototype. [Day import and replay](replay-inspector.md#browse-a-recording) · [Historical candle benchmark](historical-candle-generation.md)

In the headless reader, [registering a folder](local-market-data.md#registering-a-folder) reads file metadata and provider headers only. Keep the declared ranges, verified content revisions and observed market coverage distinct. An explicit load or strategy run triggers [verification and preparation](local-market-data.md#when-to-verify-a-recording) for the required recordings.

The headless implementation [chooses among registered daily MBO recordings](local-history.md#select-and-inspect-recordings) and provides [shared cache and pin management](local-history.md#share-reads-and-keep-a-range-offline). The broader [local market data library](local-market-data.md#how-tautick-chooses-the-data) will check each series against its own requirements and consider the replay group's active requests together. Return the selected source and reason to the host so the trader can see and override the choice. Use suitable bars directly for a candle-only request. Share a recording when another view already needs it and the inputs match. Keep the original recording as the reference for order-book replay.

The engine's public contract is the bar definition, provenance and coverage. Retain the actual source for each interval, whether [selected by the trader or chosen automatically](adr/0007-load-history-and-choose-its-source.md). The [storage decision](local-market-data.md#storage-decision) assigns file locations, revisions, coverage and cache metadata to SQLite. C# readers and writers use indexed binary files for bars and individual executions. The [headless comparison](local-storage-evaluation.md) measured the storage options separately.

The adapter [checks the binary header and index on open and each block on read](local-market-data.md#checking-the-binary-cache). If it detects damage, it [attempts one automatic repair](local-market-data.md#repairing-a-damaged-cache-entry) from the same recording revision and reports the outcome to the application. Keep repair failures separate from market coverage.

| Request | Suggested first implementation |
| --- | --- |
| One minute of trades | [Import one recording and reopen it in a fresh headless process](local-storage-evaluation.md#smallest-implementation-step). Locate the file through SQLite, read the indexed trades and compare them with a direct read. |
| A month of candles | Read compatible saved bars by contract, timeframe and range. Draw the visible portion. Prepare additional history when the trader requests it. |
| Five- or 15-minute candles | Roll up aligned minute bars whose clock, session, source revision, empty-interval policy and coverage match. Use the first traded open, highest traded price, lowest traded price, last traded close and summed volume. A known empty minute contributes zero volume. A missing minute makes the result incomplete. |
| 15-second candles | The [headless reader](local-history.md#finding-a-late-print) builds these on demand from ordered trades and completed-event clocks. A compatible finer time series can also supply an exact rollup. One-minute OHLCV has already lost the four subintervals. |
| 500-tick candles | Count 500 executed trade prints in source order. One 20-contract print advances the count by one and adds 20 to volume. Keep fill attribution separate from counted trades. Identify bars by their first and last contributing positions, including an ordinal within the event when necessary. |
| Footprints, profiles and resting liquidity | Use trades at price for footprints and volume profiles. Preserve unknown aggressor side. Use ordered book changes and valid starting depth for the resting-liquidity heatmap. Switching a candle to a footprint keeps its original bar membership. |

For the first ES tick series, the proposed anchor is the named exchange session open. A UTC file boundary can fall inside that session. Preserve a short final group as partial. Opening mid-session requires earlier trades from the anchor or a verified checkpoint containing the partial bar and its exact cursor. If that history is missing, expose the missing coverage. Record the calendar and its version, including holidays and daylight-saving transitions.

Key a stored series by source identity, input revision, contract, calculation version and bar definition, including price basis, clock, alignment, session and empty-interval rules. Persist exact range coverage and completion status. Build in bounded chunks and publish completed chunks atomically so a canceled import can resume. Record dependencies so replacing one input segment invalidates affected bars, through the next reset when trade counts carry forward. An in-memory cache can evict unused pages independently of the durable catalog.

Browsing may show a completed candle for the whole interval. During replay the current candle includes only trades observed through the cursor, even if its final OHLCV is already on disk. A strategy subscribing to closed bars gets that bar only when its closing condition is known. A later correction becomes observable at its own source position. Replaying an earlier decision must reproduce what was known then. The choice of bars, trades, quotes or full depth belongs to the strategy's declared inputs.

## Resolving indicator and strategy dependencies

Today's [study definition](../src/TauTick.Studies/StudyContracts.cs) names an input category and calculates over a bar dataset. [Automatic dependency resolution](adr/0011-resolve-indicator-and-strategy-dependencies.md) extends this design to built-in and custom indicators and strategies. The C# declaration format remains open.

Start with the range for which the caller needs results. Honor the trader's override. Otherwise [use the entire loaded chart](local-market-data.md#choosing-where-to-draw-an-indicator) when it supplies the indicator's inputs and the selected trading session when additional market data is needed. A backtest uses the run's requested period. Resolve warmup after establishing that range.

1. Follow each calculation's declared inputs through any nested indicators to the required market data. Derive warmup from the configured periods, anchors and initialization rules along each path. Preserve the path so preflight can explain which rule needs a missing series.
2. Resolve [compatible sources](local-market-data.md#how-tautick-chooses-the-data) and combine overlapping requests. Reuse a calculation only when its definition, settings, inputs, starting state and event history agree. Independent replay cursors keep separate mutable state.
3. At each completed event, update inputs before dependents. Propagate readiness and [recovery after gaps](#calculation-recovery-after-a-gap) along the same paths. Only required dependencies can block the strategy.

**Proposed check.** A custom indicator averages volume over 20 closed M1 bars. A custom strategy compares that result with the mean of its last three values. With continuous coverage and full windows, the indicator first produces a value at bar 20. The comparison needs the values at bars 20, 21 and 22, so preflight must find 22 completed bars for a decision at the start of the test. Verify that both uses share one update per bar. Compare readiness and values in scan and replay. Repeat with a gap and check that preflight traces it back to the missing M1 input.

**Proposed range check.** Add a moving average and exact session VWAP to a month of M1 bars. Verify that the average covers the loaded month wherever ready and that VWAP requests only the selected session's trades, even with a month of trades cached. Panning starts no new load. Restrict both indicators to ten minutes mid-session and compare their values with the corresponding part of each full calculation. Expand VWAP to the month and verify each session reset. A month-long backtest must give identical signals across chart settings.

### Conditional dependencies

Custom indicators and strategies declare conditional inputs before the run. In the first implementation, the indicator or strategy decides when to request an input using evidence visible at the completed event. The engine uses the same [range reader](#reading-history-in-browsing-and-replay), warmup and gap policy as for any required input. Keep the request and its result at that event regardless of how long loading takes.

For example, a custom indicator checks whether a closed M1 candle spans a bar-based VWAP estimate. Only then does it request that minute's trades to calculate volume at the level. A strategy can use that indicator or request the trades directly.

**Proposed check.** Supply compatible candles and trades for two minutes. Only the second candle meets the condition. Verify that only the second minute prompts a trade request. Include a trade for that minute published after the decision. Both the indicator and the strategy must exclude it at that cursor. Compare all signals and their publication positions with uninterrupted replay.

Repeat with trade coverage missing for the first minute only. With no trade warmup needed, Strict mode should warn and finish with the same valid result. Move the gap to the second minute. Strict mode should warn at preflight and stop when the rule requests that minute.

## Backtest preflight and missing data

[Check every backtest](adr/0010-check-required-data-before-every-backtest.md) before evaluation. Use the [resolved dependencies](#resolving-indicator-and-strategy-dependencies) for the selected contracts, strategy and indicators, plus any inputs needed for simulated orders. Include [warmup](recorded-session-research.md#warmup-and-seeking) before the selected range. A missing optional depth view need not block a strategy that only uses trades.

Use the catalog to report available ranges, known gaps, required preparation and estimated cost where available. Distinguish likely coverage from verified coverage. Prepare uncached inputs needed at startup automatically with [cost warnings, progress and cancellation](local-market-data.md#load-cost-and-cancellation). List conditional inputs separately and defer their preparation until requested. A missing cache file alone says nothing about market coverage. Keep the report outside the strategy's view of market events.

For a [five-year automated MBO backtest](local-market-data.md#running-a-strategy-over-five-years-of-mbo), preflight checks the catalog for the full period. The runner then verifies each required recording on first use and streams events through the evaluator in bounded batches. Preserve completed-event boundaries and carry valid state across files. Reuse compatible cached inputs. [Writing newly prepared market data to disk](local-market-data.md#disk-cache-during-automated-backtests) is optional and off by default. The cache budget limits retained data while the strategy can process the whole period.

**Apply the gap policy when the data is required.** If a known gap affects only a conditional input, warn during preflight and start without prompting. Apply the selected policy if the requested interval or its warmup reaches the gap. An unused range can carry a warning without making the run incomplete.

| Policy | When required evidence is missing |
| --- | --- |
| **Strict** (default) | Block the start or stop the running backtest. Identify the affected input and range. |
| **Interactive** | Hold the start or pause the market clock and notify the trader. Show the affected input and interval. Let the trader resume with an explicit override, skip the affected interval or cancel. Waiting for the decision consumes no market time. |
| **Permissive** | Continue with available observations and record each gap without prompting. |

Save the preflight findings, policy, affected ranges and decisions with the run, including where each decision took effect. Preserve incomplete results for inspection. Never count missing evidence as zero activity or a confirmed absence of signals.

### Calculation recovery after a gap

The [gap policy](adr/0010-check-required-data-before-every-backtest.md) determines whether processing continues. Each calculation determines which inputs it needs, whether the gap affects it and what evidence makes its value usable again. As new events arrive, keep updating unaffected calculations and rebuilding affected ones. Mark affected values unavailable until they recover. A strategy can issue signals only when all its required inputs and calculations are ready at the same completed event.

Suppose trade coverage is missing from 10:14 to 10:15 UTC and continuous afterwards. The trader chooses to continue.

| Calculation | Earliest evidence of recovery |
| --- | --- |
| Closed M1 trade bar | The 10:15–10:16 bar closes with [complete coverage](time-bars.md#coverage-and-quiet-intervals). The earlier gap stays visible. |
| Rolling five-minute trade volume | Coverage confirms the entire 10:15–10:20 window. A covered quiet minute counts toward the five minutes and contributes zero volume. |
| Exact session VWAP | A verified accumulator accounts for the missing trades, or a new session starts with complete coverage and positive traded volume. The desktop's [anchored bar approximation](indicators.md#meaning-and-numerical-limits) has its own contract. |
| Resting depth | A trade gap alone leaves independently continuous depth usable. If book updates were lost too, wait for valid book initialization and ordered catch-up. |

Test a volume rule and a rule requiring both volume and exact session VWAP against the same gap. At the event confirming five covered minutes, the volume rule can evaluate again while the second still waits for VWAP. Verify the same recovery points in scans and replay. The run stays marked incomplete and retains the original gap. How to handle pending simulated orders during a gap is still undecided.

## Inspector and live handoff

The inspector is a separate Avalonia executable. It opens on a deterministic synthetic recording and supports local daily DBN files. Play, Pause and Step operate on complete market events. The inspector shows both clocks and their quality, contract, cursor, availability, best quotes and quantities, selected-price depth, latest trade and the 15-second candle through that cursor. It uses the shared UI theme and chart control. See the [launch and fixture guide](replay-inspector.md).

The simulated-live adapter publishes normalized updates in bounded batches. The inspector follows that stream automatically and shows connection status. When switching sessions, the inspector keeps the previous frame visible until the replacement has a completed position, then switches its label and data together. A real provider connection and production workspace integration remain later milestones.

### Generated UTC days

`SyntheticRecipe.OpenDay(date)` returns a fresh, forward-only `IOrderBookSource` for SYN-GEN, instrument ID 1, with a tick size of 0.25. Version 1 initializes a SplitMix64 sequence from the seed and UTC date. The inclusive recipe dates control which days can open. A day's revision identifies the generator version, instrument, seed and selected date. Opening the same date from overlapping recipes with these inputs produces identical records. [Recipe contract](../src/TauTick.MarketData/SyntheticRecipe.cs) · [Version 1 generator](../src/TauTick.MarketData/SyntheticDayGenerator.cs)

Each day starts at record 1 with a clear and two adds. The snapshot publishes at record 3 with 12 bid at 99.75 and 16 offered at 100. Each 15-second interval contains two executions. Each execution and its two quote updates form one completed event. The source supplies exchange and receive times in Unix nanoseconds and confirms trade coverage through each published execution. A final record confirms coverage through the exclusive end of the UTC day. In all, a day has 34,564 records and 5,760 priced intervals.

For 2028-02-29 with seed 34, record 4 trades five at 100. The event closes at record 6 with 16 bid at 99.75 and 11 offered at 100. Record 7 trades two at 99.75 and publishes at record 9. The candle then has open/high 100, low/close 99.75 and volume seven. Historical import and interval replay use independent cursors on the same generated day, through `RecordedDay.Import`, `MarketDataSession` and `IntervalReplay`. [Pinned fixture](../tests/TauTick.MarketData.Tests/SyntheticRecipeTests.cs) · [Inspector workflow](replay-inspector.md#generate-synthetic-data)

## Delivery order and acceptance

Rows 1–3 describe the delivered session, time bars and Inspector and their original acceptance scenarios. Consult the [Inspector validation record](replay-inspector.md#day-comparison-and-measurements) for the actual checks. A single recorded-day cache and sequential preparation of a selected interval now exist. The [headless reader](local-history.md) delivers the month catalog and trade lookup in row 4. Inspector integration, general seeking and workspace adoption remain proposed. Their order is a design suggestion.

| Order | Deliverable | Acceptance check |
| --- | --- | --- |
| 1 | **Extract a headless market data session.** Move sequential orchestration behind a reusable interface. Give it an in-memory source and the current recording adapter. Let the CLI call the session to run to EOF, and let an inspector caller advance by one complete event. | Run the same synthetic recording through both sources. Two observers get identical complete positions and quantities, with one book application per input. Repeated stepping and running to EOF agree with the CLI. A gap, an equal timestamp and truncation remain distinguishable. |
| 2 | **Publish normalized trades and build time bars.** Implement 15-second and one-minute trade bars, their partial state and aligned five- and 15-minute rollups. | Test trade-with-fills, exact interval edges, empty minutes, missing coverage and a partially formed candle. Direct aggregation and compatible rollups agree. Moving a read-buffer boundary between tied timestamps leaves the results identical. |
| 3 | **Ship the Replay Inspector.** Open a local recording, select a price, step, play and pause on a worker. Give the inspector a simulated live source that pushes the fixture in batches and advertises follow capability. Bind both sources to one display. | At a chosen event the native inspector and CLI report the same book. See a deeper level shrink while the best quote stays unchanged. The displayed candle stops at the cursor. Switch to the simulated live session and verify identical display values at matching positions. Exercise open, step, pause, switch and close on Windows and Linux. |
| 4 | **Prepare and browse a month.** Serve saved bars to the inspector and test reusing normalized trades for a requested 15-second range. | Reopen the month from saved bars without decoding MBO again. Compare first import, cold reopen and warm range reads. Interrupt and resume a build. Gaps remain visible and completed ranges match direct calculation. |
| 5 | **Add trade-count bars and repeatable headless tests.** Implement session anchoring, partial-bar restoration and a strategy runner that can consume closed bars or ordered events. | Compare 500-tick results from session open and a mid-session restart. In the headless benchmark, verify identical strategy signals and source positions at 1×, a requested 100× and unrestricted speed. Measure actual throughput independently of rendering. |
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

Record **achieved replay speed** as covered market duration divided by elapsed processing time, alongside records/events per second, peak process memory, I/O and strategy workload. State the clock coverage used in that ratio so a weekend cannot inflate the result. Benchmark bar-only and event/depth strategies separately. For the month chart, time import, range loading, first usable frame and interaction independently. Record machine, build, input coverage and cold/warm cache state. The TAU-15 measurements establish sequential book throughput on one day. The [Inspector record](replay-inspector.md#day-comparison-and-measurements) measures specific day opens and interval preparations. The [month catalog timings](local-history.md#linux-validation-and-timings) cover headless reads. The 100× strategy run and catalog-backed UI still need their own measurements.

### Decisions to settle with fixtures

The [multi-day history reader](local-history.md#finding-a-late-print) exercises the SQLite catalog and versioned files together, including cross-day time-bar corrections. Confirm the ES session calendar before implementing session-anchored series. Measure [what makes a seek slow](#automatic-replay-checkpoints) before choosing an optimization. Choose a live provider when its timestamps, trade granularity, initialization and recovery can be checked against the same fixtures. Strategy signal evaluation comes first. Order matching, simulated fills and brokerage need their own execution design.

### Recorded workspace replay groups

The recorded subset of workspace adoption is implemented through a shared owner and
all supported timeframes from one sequential session. Event Step and UTC Seek retain
complete-event boundaries; exact saved cursors distinguish equal timestamps. See
[workspace group behavior](workspace.md#replay-groups) and its validation record.
Live group switching, generalized checkpoints and experiment storage remain proposed.
