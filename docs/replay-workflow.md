# TauTick replay and research workflow

Use the workspace to pin a price, inspect changes in resting liquidity and revisit the exact event on linked charts. The offline command below reports quantities at the same completed source records. Desktop can also generate a day offline. Later sections propose extensions to a month, strategies and live inputs. [Workspace price inspection](workspace.md#inspect-resting-liquidity) · [Generate a day](workspace.md#generate-synthetic-data-offline) · [Platform status](platform-status.md) · [Entry Trigger experiment](recorded-session-research.md)

## Offline replay command

From the repository root, build once and pass the path to a local
`GLBX.MDP3` MBO `.dbn.zst` daily file. These commands use an illustrative
path. With a single mapped raw symbol the command selects the contract automatically.

```sh
dotnet restore src/TauTick.Replay --locked-mode
dotnet build src/TauTick.Replay -c Release --no-restore
dotnet run --project src/TauTick.Replay -c Release --no-build -- "/path/to/day.mbo.dbn.zst"
```

Repeat `--at` to select exact one-based **file record numbers** and `--price`
to query both sides at exact decimal prices. Supply `--symbol` to select a raw
symbol from a multi-contract file. Add `--inspect-cursor` to include the 15-second
candle and latest trade alongside the book. The following arguments use synthetic values.

```sh
dotnet run --project src/TauTick.Replay -c Release --no-build -- "/path/to/day.mbo.dbn.zst" --symbol SYN --at 5 --at 16 --price 102 --inspect-cursor
```

Each requested event produces one JSON line in source order. The command continues
to EOF and writes a final `end` line. With prices alone it reports their final
quantities. `recordsRead` counts records across the file. `events` counts completed
events for the selected instrument. `lastComplete` identifies the closing record
and preserves the exchange and receive timestamps as integer Unix nanoseconds.
Use a JSON reader with 64-bit integer support. A position inside an event, on
another instrument, or beyond EOF produces a diagnostic and exit code 1.

With `--inspect-cursor`, every `event` and `end` line adds two fields from the
forward-only session at `lastComplete`.

- `candle` describes the 15-second UTC interval containing the closing record's exchange time.
  `startUtc` is inclusive and `endUtc` is exclusive. The observed `open`, `high`, `low`,
  `close` and `volume` use only trades published through this record. With no prints, prices
  are null. Volume is zero for complete coverage and null for partial or missing coverage.
  `coverage` is `Complete`, `Partial` or `Missing`. `isClosed` tells whether the exchange-time
  watermark has reached the interval end. A late print can revisit a closed candle.
  The whole field is null when the cursor lacks a usable exchange timestamp.
- `latestTrade` is the last print published in source order. It gives the exact decimal
  `price`, contract `size` and `aggressorSide` (`Bid` for buyer, `Ask` for seller, `None`
  for unknown). `position` identifies the original trade record and `visibleAt` identifies
  the record that closed its event. Both use the same fields and nanosecond precision as
  `lastComplete`. Before the first published print, `latestTrade` is null.

At EOF, a trailing channel gap or unfinished event can change `depth` and advance
`recordsRead`. The two inspection fields still describe `lastComplete`. Both are null
if the selected contract has no completed event.

**Event contract.** The adapter resolves the instrument ID from the UTC day's raw
symbol mapping and preserves source order. It translates each record into an order
action, size, price in billionths, quality flags and a per-instrument event boundary.
The book retains active orders and quantities by side and price. A modify replaces
the order's price and size. A cancel subtracts its reported quantity. Trade and fill
records describe executions. Only the corresponding book updates change resting size.
Consumers can read the same book synchronously after a completed event, including
one ending with a no-action record. [CME conventions](https://databento.com/docs/datasets/glbx-mdp3)

**Depth availability.** A clear establishes a known empty starting point. A snapshot
becomes readable once its event closes. A flagged receive timestamp retains its
quality flag. Sequence jumps are expected in a filtered extract. A reported channel
gap or inconsistent order invalidates depth until another clear and completed event.
When `depth` is `Available`, an empty queried level has quantity zero. Unavailable
quantities are JSON null. If the file ends inside an event, the final line reports
`IncompleteEvent` and the previous complete position. Unavailable terminal depth or
damaged input returns exit code 1. [Snapshot format](https://databento.com/docs/conventions/mbo-snapshot)

### Headless session

See [trades and time bars](time-bars.md) for completed-cursor print publication,
in-memory OHLCV queries, coverage, quiet intervals and late corrections.

`MarketDataSession` in `TauTick.MarketData` owns one source cursor and one resting
book for the selected contract. The CLI uses the same session as a caller stepping
through individual events. For a recording, keep the input stream open for the
lifetime of the session. For an in-memory replay, pass an
`InMemoryOrderBookSource(symbol, instrumentId, updates)` with normalized updates
in their original record order.

```csharp
using var file = File.OpenRead(path);
using var session = new MarketDataSession(new DatabentoMboReader(file, symbol));
session.EventCompleted += position =>
    Console.WriteLine($"{position.Record} {session.Status} {session.BestBid} {session.BestAsk}");

if (session.Step()) // Stops at the first complete event, after notifying all observers.
{
    long? bidSize = session.QuantityAt(OrderSide.Bid, priceNanos);
    Console.WriteLine(bidSize);
}
session.RunToEnd(); // Continues from the current position.
```

Drive and query the session from one thread. Each subscriber runs synchronously
at the same completed position and can query any price before replay advances.
Copy the position, quotes and desired quantities into an owned value before
handing data to another thread or retaining it for display. Advance or dispose
the session between callbacks. A read, book-application or observer exception
ends replay and releases the source.

`Step()` returns `false` at EOF, including on repeated calls. Read `Status`
after EOF to detect a trailing gap or unfinished event. `LastComplete` stays
at the last published position and is null if no event completed. `RecordsRead`
includes skipped file records, while `AppliedUpdates` counts normalized inputs
applied to this contract's book. EOF and early disposal release the source.
The caller owns the stream passed to `DatabentoMboReader`.

### Portable checks

The adapter tests generate compressed DBN from invented records. They exercise the
command through quote and depth output, including equal timestamps, interleaved
instruments, a price-changing modify, partial and full cancellation, a multi-fill
trade, no-action event closure, gaps, clear and truncation. Cursor reports are
compared with a stepped session across partial, quiet and corrected candles.
The market-data tests also cover wide level totals and repeated positions.

```sh
dotnet test tests/TauTick.MarketData.Tests -c Release
dotnet test tests/TauTick.Adapters.Databento.Tests -c Release
```

The [depth](../tests/Fixtures/depth.dbn.zst) and [trades-only](../tests/Fixtures/trades.dbn.zst) fixtures contain invented SYN events. At completed record 6 a cancellation leaves 7 bid at 99 while the best bid stays at 100. Expect a second report at EOF. [Parity tests](../tests/TauTick.Adapters.Databento.Tests/PlaybackParityTests.cs) compare the recording with bounded simulated-live batches at completed cursors. The trades-only source reports depth unavailable.

Run the CLI from the repository root. For the Python commands use the [local recording setup](sample-data/README.md#verify-a-local-daily-mbo-recording) with its pinned packages and active environment.

```sh
dotnet run --project src/TauTick.Replay -- tests/Fixtures/depth.dbn.zst --symbol SYN --at 6 --price 99
python -B -m unittest discover -s scripts/verify-candles
python -B scripts/verify-candles/verify_day.py tests/Fixtures/depth.dbn.zst SYN 2023-11-14 12:00:15 99
```

The independent decoder checks UTC starts, OHLCV and coverage for all 5,760 intervals on fresh and cached reads. The later interval's opening and ending books at 99 must match uninterrupted replay at records 6 and 10. For the [private October 28 reference](esz6-candle-verification.md), use the same command with the verified local path followed by `ESZ6 2026-10-28 12:00:00 7760.75`.

### Private reference-day verification

On the reference ES day the opening snapshot closed at record **9,378**. The
command processed **14,955,606 records** and **12,398,988 complete events**.
An independent pass with Python `databento==0.91.0` maintained active orders
by ID and summed them by side and price at seven completed positions. Both
best quotes and five queried price levels matched at every position. Checks
included the opening, the first deeper offer cancellation with unchanged best
quotes, the first multi-fill trade, a later add, modify and cancel, and EOF.
Two full runs with identical selections produced byte-identical output.

A separate Windows Release run processed the day in **3.687 s** at **4,055,918
records/s**, with a **46.37 MiB peak working set**. The machine ran Windows 11
Pro x64 (build 26200) on an AMD Ryzen 7 2700X with 32 GiB RAM, .NET SDK
10.0.302 and runtime 10.0.10. A parent process timed the built executable from
launch through exit with a monotonic clock and read Windows'
`GetProcessMemoryInfo.PeakWorkingSetSize` from the process handle. The file
was warm in the OS cache. This run included decompression, reconstruction and
the final JSON line. Build, restore and the independent decoder ran outside the
timed process.

## One dataset for browsing and replay

The first working dataset is Databento CME Globex MDP 3.0 (`GLBX.MDP3`) MBO
for the December 2026 E-mini S&P 500 contract (`ESZ6`). The requested UTC
range is `[2026-10-28T00:00:00Z, 2026-11-27T00:00:00Z)`, delivered as daily
Zstandard-compressed DBN files. The 8.10 GB download contains 26 UTC daily files. UTC file
boundaries and exchange trading session boundaries are separate. Keep the daily
files and their accompanying metadata outside Git. Local files are sufficient for
the first milestone, and a private R2 archive is an option for storage. Use
clearly labeled synthetic data in public demonstrations and shared fixtures.
[TauTick sample-data guide](sample-data/README.md) ·
[Databento CME conventions](https://databento.com/docs/datasets/glbx-mdp3)

**Proposed month workflow.** For a month, the user would open the dataset once. TauTick would stream through its trade records to
build and cache candles. Subsequent chart opens use those candles for a fast
overview, and replay reads detailed events for the selected interval and its
required preceding history. The same trade records can also supply footprints
and volume profile. Resting size and changes to the best bid and ask come from
the reconstructed order book.

The proposed chart would show candles across the month and offer MBO depth for just
the intervals where it is available. Track availability by instrument and time.
Show whether detail is being prepared or is unavailable so a gap remains
distinguishable from a valid empty book. Reconstruct depth from a valid preceding
snapshot and ordered updates. When combining precomputed candles with detail,
verify their instrument, time boundaries, provenance, and coverage. Changing
the detail shown preserves the bars and timeframe.
[Chart viewer design](charting-mvp.md#one-chart-multiple-representations)

Limit the decoded tick and order events held in memory. Keep the candle
overview available across the full month, then read detailed events in chunks
as replay and indicator warmup need them. Evict cached chunks that are no longer
in use as the cache reaches its memory budget. The files retain the full history,
and replay applies every event required for a correct book. Rendering can
coalesce intermediate updates. If event processing falls behind, playback can
slow down. Measure peak memory, seek time, and sustained replay speed before
setting a default cache budget. Count the cache across all groups. Also measure
the active books, study state, and pending work separately, since limiting
decoded history alone cannot bound total process memory.

## Replay, live viewing, and recording

The workspace implements single-chart historical replay. The following requirements also cover proposed linked charts and live viewing. Use the same chart and indicator manager across historical browsing, replay, and
future live viewing. Historical replay works offline with a local dataset.
**Play** advances the recording, **Pause** holds the chart and book at the current
position, and **Step** advances through recorded events. TauTick prepares the book
and relevant prior history before playback begins. Replay speed governs how
quickly events are presented. Indicators and strategies receive recorded time
and events in source order at every speed.

**Go Live** connects on demand for the selected chart group. Where the feed
provides a current book snapshot, initialize from that snapshot and subsequent
updates. The chart can stay usable
at its last replay position while the connection and book are prepared. Show
which source is on screen, switch the group together when ready, and preserve
its study settings. A study requiring history across an uncovered gap reports
that missing interval. Another group can continue its local replay. An older
replay interval may take time to open on its first visit. Measure local preparation
and seeking before choosing checkpoint frequency or cache size.
[Databento book snapshots](https://databento.com/docs/conventions/mbo-snapshot)

Live capture is an explicit option. A user can record the incoming feed for later
replay, including the initialization and ordering information needed to use it.
Capture can write incoming events to disk while the user reviews a local
recording. The recorder can leave book reconstruction to the consumer that needs
it. Keep live connection, recording, and replay lifecycles independent of the chart.

## Shared data and linked charts

In the proposed workspace integration, each linked chart group uses one active market-data stream and one clock. Linked charts
following the same recording share the reconstructed book. A one-minute candle
chart and a five-minute footprint chart in the same group both consume that
group's data. They keep their own timeframe, viewport, and indicator instances.

Synchronization is optional. Playing, pausing, or jumping to a time moves the
whole group together. Unlinking a chart keeps it at the current group time so it
can continue independently. Charts or groups at separate replay positions have
their own book state. They still reuse cached bars and event chunks for the same
recording, including loads already in progress.

## Indicators, strategies, and future chart trading

Today the main workspace runs each chart’s studies on the bars it displays. For a recorded MBO day, studies use the selected timeframe and see only bars available at the published cursor during replay. Desktop steps one completed event at a time. The proposed workspace integration would let a trader add or reconfigure
a study while the chart and book keep advancing. During warmup, the manager should
show progress as the study reads the required shared history and catches up in event
order. Its result must use only information available at the current replay position.
If trades, depth or preceding history are missing, the manager should identify the
missing input. [Existing indicator workflow](indicators.md)

Keep authoring effort low. An author should be able to start from a short example,
edit one source file, and see a plot or diagnostic signal against a recording.
Expose bars, trades, depth, and order events through a small documented interface
that can also run in automated tests. TauTick handles input preparation, clocks,
and publishing study results to the chart. A resting-size plot at a selected
price and a threshold-based signal are useful examples. The extension packaging
and authoring workflow can be chosen after trying those examples.

Future chart trading uses the chart to submit order requests and show orders,
fills, and positions. An execution module owns the order lifecycle and recovery.
Live order entry requires an explicit live context. A later simulation milestone
can exercise placing, moving, and canceling a limit order before adding a broker.
Strategy authors can then use the same order-request interface as the chart.

## First implementation and experiment

### ES replay acceptance scenarios

The workspace delivers the selected-price investigation for a daily MBO range. The history includes transient resting size and reported trades between paints. Its rows return independent or linked charts to the selected closing record. The study-authoring and longer-history scenarios below remain open. [Walkthrough](workspace.md#inspect-resting-liquidity) · [Reference-day measurements](workspace-validation.md#selected-price-history)

- **Revisit a change in resting size inside a candle.** Click a moment on either
  linked chart, restore the last valid book at or before it, and advance in source
  order to the target. Step then advances one complete ES market event. CME events
  can contain several records, and Databento marks the final record for the
  instrument with `F_LAST`. Save that event's position as well as its timestamp so
  a second visit lands on the same update even if times repeat. Compare the book
  and the candle so far with an uninterrupted replay. A cached candle's final
  high, low, close and volume may include trades still ahead of the cursor.
  For a drop in resting size, show the before/after quantity alongside reported
  trades and fills. A fill detail identifies an execution and does not itself
  reduce the reconstructed book. Attribute the change to an execution only
  where the recorded events support that conclusion.
  [Databento CME event conventions](https://databento.com/docs/datasets/glbx-mdp3)
- **Ask a new question while watching.** A study showing current resting size can
  start from the valid book at the cursor. A study showing how much size was
  added or canceled over the preceding five minutes also needs those events and
  their starting state. Let the study declare this requirement and let TauTick
  prepare it. Add the study during playback and compare its first ready value
  and subsequent values with a copy that had been running from the start.
  Record time until the study is ready and whether the chart keeps advancing
  and responding to input during that wait. A seek
  or second settings change during preparation must discard the superseded result.
  NinjaTrader documents a similar cost difference between starting from selected
  history and replaying the earlier tick sequence for scripts that require it.
  [NinjaTrader playback guide](https://static.ninjatrader.com/support/helpGuides/nt8/playback.htm)
- **Move two charts together without reading the day twice.** Select a bar on a
  one-minute chart and have the linked five-minute chart follow to the same event,
  even inside an unfinished bar. Count foreground reader passes, book updates,
  and peak process memory with one chart and again with both. Both runs should
  decode and apply the same events once for the group. Unlink one chart, move it
  back, and confirm the first chart continues undisturbed. Sierra Chart also
  documents linked replay groups. Group membership alone says little about
  their memory or processing costs.
  [Sierra Chart replay guide](https://www.sierrachart.com/index.php?page=doc/ReplayChart.html)

For the first timing test, record both the wait for a correct book **on the
first visit** and the wait **when revisiting the same interval** on the storage
device used for replay. Databento supplies weekday midnight UTC book snapshots.
Before adding more checkpoints, measure how much input a jump near the US open
actually reads. An intraday checkpoint needs a way to resume reading events
efficiently too. Each inspected daily file contains one Zstandard frame, so a
byte offset inside it is insufficient to restart decompression. If rereading
the file dominates seek time, try independently
decodable local chunks for that day and measure the extra disk space. The user
still imports one recording.
[Databento historical snapshots](https://databento.com/docs/conventions/mbo-snapshot) ·
[Zstandard frame format](https://www.rfc-editor.org/rfc/rfc8878#section-3.1)

### Delivery order

This sequence records the design proposal. The current implementation and its limits are described in [platform status](platform-status.md).

1. **Reconstruct and verify one ESZ6 book.** TAU-15 delivered the sequential CLI
   and source-independent book. The [reference-day verification](#private-reference-day-verification)
   records the independent checks, throughput and memory measurements.
2. **Exercise the headless engine with Desktop and the CLI.**
   The workspace supports event stepping, indicators and replay groups.
   The [engine delivery plan](market-data-engine.md#delivery-order-and-acceptance)
   covers month browsing, repeatable strategy runs, seeks and live parity.
   Retain the [ES acceptance scenarios](#es-replay-acceptance-scenarios) for integration checks.
3. **Compare TPO with volume profile.** Start with one question about an observable
   reaction around the prior session's point of control. TPO uses time brackets
   at a price. Volume profile uses traded quantity. Use the same session
   definition, price increments, and outcome rule for both. An example rule is
   whether the first touch in the next session is followed by a four-tick
   reversal before a four-tick move through the level, within a fixed time limit.
   Choose the rule before running the comparison. Keep shared levels and untouched
   levels visible in the results, and return timestamps to inspect on the chart.
   [TPO and volume profile definitions](https://www.sierrachart.com/index.php?page=doc%2FStudiesReference%2FTimePriceOpportunityCharts.html)

The first practical milestone is a replay of a real ES interval that helps
explain what happened to resting size at a selected price. Use that experience
to decide how much further to take the research and trading features, while
keeping development time compatible with discretionary trading.
