# Trades and time bars

The headless `MarketDataSession` publishes normalized prints and serves in-memory
15-second, M1, M5, 15-minute, M30, H1 and H4 exchange-time bars. It uses the
same completed cursor as resting depth. The adapter supplies `OrderBookUpdate.Trade`
and source-confirmed `TradeCoverage`; calculations do not interpret provider actions.

## Publication and clocks

A print retains its instrument ID, one-based source record, both Unix-nanosecond
timestamps, source sequence, quality, exact price and size, and aggressor side
(including unknown). `PublishedTrade.VisibleAt` identifies the event's closing
record. Until that record arrives, none of the event's prints or coverage is
visible. Fill attribution does not add another print.

Intervals are UTC-aligned and half-open `[start, end)`. Membership uses exchange
nanoseconds without rounding: a trade one nanosecond before the edge belongs to
the earlier bar. OHLC uses exchange-time order, with source-record order breaking
ties. This also makes direct aggregation and minute rollups agree for late prints
across minute boundaries. `ReadTrades` preserves publication/source order.

At each completed event the session advances a monotonic exchange-time watermark
to the greatest non-snapshot timestamp seen in that event, or an explicit confirmed
coverage end. The watermark closes preceding intervals. Receive time, read-buffer
boundaries, wall time, pausing and EOF do not advance it. Thus the final candle at
EOF normally remains unfinished. A closed interval is complete only if coverage
also spans the whole interval. Snapshot timestamps do not close trade bars.
A channel gap notice between events contributes its exchange timestamp at the
next completed event, even when that event comes from the next recording.
The notice itself neither closes a candle nor confirms coverage.

A later print can correct a closed interval. `CorrectionRecord` is the most recent
completed cursor containing such a print for that interval. Earlier as-of queries
retain their original prices, coverage and correction status. A correction to a
minute inside an open five-minute bar does not mark that five-minute bar corrected.

## Coverage and quiet intervals

Coverage is independent of book readiness. `TradeCoverageRange` certifies a
half-open exchange-time range at its enclosing completed cursor. In-memory sources
must explicitly supply those ranges; the absence of trades alone proves nothing.
Overlapping and adjacent ranges are merged only after applying the as-of limit.

The version 1 synthetic day source explicitly confirms contiguous coverage at each completed trade event. Its final no-action record confirms the rest of the UTC day. The Inspector can therefore show partial coverage at an interval's ending replay cursor and complete coverage in the historical day. [Generated source contract](market-data-engine.md#generated-utc-days)

`TimeBarInterval.Coverage` is Complete, Partial or Missing. `IsClosed` describes
clock progress and `IsComplete` requires both closure and complete coverage.
An interval with complete coverage and no prints is `IsKnownQuiet`: its volume is
zero and its prices are absent. With no prints and incomplete coverage, volume is
unknown (`null`). With observed prints, volume is the observed sum even if coverage
is incomplete. Never carry a previous close forward to invent quiet-interval prices.

For the selected Databento daily extract, coverage starts at metadata's requested
start and advances through completed, non-snapshot exchange-time boundaries.
It describes the supplied extract as observed, subject to late corrections; it is
not a guarantee that a provider has no delayed trades. A channel gap conservatively
leaves the entire span since the preceding boundary uncovered, including when the
gap flag occurs on another instrument. Before the selected instrument's first record,
the adapter retains gap boundaries by channel and applies the matching channel's
boundary when discovered; unrelated channel gaps do not affect its coverage. Continuous events
after the gap establish new ranges; a book reset cannot fill the missing range.
The gap remains outstanding through snapshots and older-timestamp events until a
non-snapshot completed event advances the coverage boundary at or beyond the gap's
known exchange timestamp. Pre-gap timestamps
inside an unfinished event cannot establish that recovery boundary.
Neither metadata's requested end nor EOF proves coverage through the end of a bar. A later receive timestamp from another instrument extends the workspace’s file axis while leaving this instrument’s trade coverage at its observed boundary.

The adapter emits one print for each non-snapshot Trade record, preserves unknown
aggressor side, and ignores Fill records for trade totals. These are the provider's
[CME normalization rules](https://databento.com/docs/datasets/glbx-mdp3#trade-events)
and [MBO side semantics](https://databento.com/docs/schemas/mbo).

## Headless queries

For 15-second candles from indexed executions and M1 or higher candles from saved minute versions, see the [local history reader](local-history.md#range-and-cursor-contract). It uses the same publication and coverage rules across files. The [multi-day merge](local-history.md#finding-a-late-print) uses recording order before the file-local record to break exchange-time ties and identifies the recording and revision of a correction. The session examples below query in-memory history.

```csharp
using var session = new MarketDataSession(new DatabentoMboReader(file, symbol));
session.Step();
long cursor = session.LastComplete!.Value.Record;
var prints = session.ReadTrades(cursor);
var bars = session.ReadTimeBars(TimeSpan.FromSeconds(15), startUtc, endUtc, cursor);
var rollup = session.ReadTimeBars(TimeSpan.FromMinutes(5), alignedStartUtc,
    alignedEndUtc, cursor, rollupFromMinutes: true);
```

Request nonempty UTC ranges aligned to the requested interval. Omit the cursor for
the latest publication; zero reads the empty initial state. A record inside an event
selects the preceding completed event. A cursor beyond the latest published event is
rejected. A future time range can be requested, but its unobserved intervals remain
missing and open. Queries are safe inside synchronous `EventCompleted` callbacks;
drive and query the session on one thread. Results own their data and may be retained.

Rollups use only this session's minute series at the same cursor, ensuring identical
instrument, source, clock, UTC alignment and empty-interval policy. Quiet minutes
add zero volume; the first priced minute supplies the open. Any missing portion
makes the rollup incomplete. Arbitrary external minute datasets are not accepted.

`TimeBarSeries.ToBarDataset` projects priced intervals into existing `Bar` and
`BarDataset` contracts for charts/studies. Supply the matching instrument and source
provenance. Keep the series alongside the projection: `BarDataset` does not encode
quiet intervals, source coverage, finalization or corrections. Existing CSV readers
and bar-based studies retain their contracts.

## Footprint for one time bar

`session.ReadFootprint(interval, startUtc, asOfRecord)` returns one aligned UTC
bar and its executed volume by price. The session takes both from the same
contract's normalized trade history. The result carries the symbol, instrument ID,
resolved publication cursor (`AsOf`) and `TimeBarInterval` (`Bar`).
The footprint and time-bar series carry the originating `MarketDataSession.SessionId`.
Use it to match retained results to one replay. Opening another session, even on the
same recording, gives it a new ID.
Use the same interval, start and cursor as the candle. Each print belongs to the
half-open bar containing its exchange timestamp and becomes visible on its event's
closing record. A late print revises the earlier bar and its levels together.

`Levels` lists observed prices in ascending order. `PriceNanos` preserves the
original integer billionths of a price unit. At each price, `BuyVolume` counts
buyer-initiated contracts (`OrderSide.Bid`), `SellVolume` counts seller-initiated
contracts (`OrderSide.Ask`), and `UnknownVolume` counts contracts whose aggressor
is unknown. Fill attribution contributes no additional print. With executions,
the three quantities summed across all levels equal `Bar.Volume`, including
when coverage is Partial or Missing. With no executions, the level list is empty.
Complete coverage then gives zero volume, while Partial or Missing gives `null`.

The [synthetic footprint fixture](../samples/TauTick.SyntheticData/SyntheticFootprint.cs)
includes two bought and three sold at 100, one unknown at 101, and a fill record.
Its two levels reconcile to six contracts. The [headless tests](../tests/TauTick.MarketData.Tests/TimeBarTests.cs)
also exercise nanosecond boundaries, unfinished events, late publication and coverage.

## Recorded-day and replay footprints

The workspace projects the selected UTC day to M1, M5, M30, H1 or H4. H4 starts at 00:00 and every four hours thereafter. The recorded-day cache stores the event before each 15-second boundary for exclusive playback and, since version 7, the event that first crossed it. A trade published in the crossing event can correct a closed child interval while its parent is still forming. A parent correction must have a record strictly after its own crossing. Version 6 stored correction records for M5 only. Version 8 added the selected contract’s exchange activity bounds for [maturity checks](historical-candle-generation.md#multi-day-workspace-import). Version 9 applies the largest exchange time of any initial same-channel gap notices at the first completed publication. This can move a boundary before that first event and turn a later print into a correction. Opening a recording builds a separate v9 entry once and leaves earlier entries on disk.

For [multi-day historical browsing](workspace.md#browse-several-daily-recordings), each day's projection retains its own coverage, watermark and file-local correction records. A later day cannot close a prior day's final interval. Missing days contribute no intervals or prices. The chart keeps their elapsed UTC time and reports unavailable coverage.

For a single recording, historical detail is a second, cancellable streaming read of the verified recording. An ordered UTC grid of 1,440 minutes retains executed quantities at their exact billionth-unit prices. Higher timeframes sum each side at each price. Per-chart projections share the minute basis. Bars and coverage come from the same verified day. Footprint grids identify the revision, symbol, instrument ID, interval, UTC origin and completed publication cursor.

Workspace replay warms candle and level indexes for all five supported timeframes alongside one opening book. Each completed event updates the affected exchange-time buckets. The worker transfers the changed bars and immutable levels together when the event is due, and each chart consumes its own timeframe projection. Previously published frames retain their rows. Stop restores the opening frame, the exclusive end displays the last eligible event, and Overview selects the historical grid. The workspace holds bounded interval and price aggregates without a raw event history.

## Scope and verification

The [October 28 ESZ6 candle verification](esz6-candle-verification.md) compares every
15-second interval from a complete Windows replay against an independent DBN decode.
It includes the command for another local recording and a portable synthetic regression.

This implementation retains completed-event metadata, normalized trades and coverage
in memory and calculates requested bars from the visible history. Query work grows
with that history; this is not the month catalog or a measured performance result.
For book-only streaming, `retainTradeHistory: false` disables retention and makes
trade/bar queries unavailable. The replay CLI uses that mode by default.
Its `--inspect-cursor` option uses forward-only cursor inspection for the latest
published trade and 15-second candle. [Offline replay command](replay-workflow.md#offline-replay-command)

Synthetic tests cover the 2-at-100 / 3-at-101 / 1-at-99 boundary fixture, fill
attribution, tied timestamps, buffers of 1/2/3/1024 records, adapter/session parity,
quiet and missing minutes, direct/rolled five- and 15-minute equality, as-of
visibility, EOF, and late corrections. Run:

```sh
dotnet test tests/TauTick.MarketData.Tests --configuration Release
dotnet test tests/TauTick.Adapters.Databento.Tests --configuration Release
```

For downstream compatibility with bar-based studies, run the desktop indicator
tests. They exercise VWAP, indicator management and restoring study settings with
their chart.

```sh
dotnet test tests/TauTick.Desktop.Tests --configuration Release --filter FullyQualifiedName~IndicatorTests
```

The [Inspector](replay-inspector.md) and [workspace](workspace.md#replay-a-recorded-range) share recorded-day replay boundaries. The Inspector maintains 15-second cursor buckets. The workspace publishes candles and Bid × Ask rows at each chart’s selected timeframe and supports seeking within the selected UTC interval. Tick bars and strategy execution remain proposed. Native platform acceptance and recording-based measurements are tracked in the [workspace validation record](workspace-validation.md#replay-groups).

## Shared replay projections

`MarketDataSession.ForReplayGroup` uses one source and book, publishing each completed
event to incremental M1/M5/M30/H1/H4 aggregates. Each timeframe independently computes
its closure, correction and coverage semantics; it does not roll up a finished
historical overview. Desktop copies all changed intervals and price levels before
advancing its public cursor. The decoded next event stays private until eligible.
Owned frames retain the recording revision and worker generation as well as the
complete source position. Seeking reconstructs sequentially from initialization.
