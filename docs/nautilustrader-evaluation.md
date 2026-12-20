# Should TauTick adopt NautilusTrader’s Rust backtester?

**Stay with TauTick’s C# engine for now.** Build one headless evaluator for scans and replay on the existing .NET session. First reproduce the same VWAP signals at the same completed events from the original recording. Then test whether a local trade index speeds up repeated searches without changing those results.

**Why keep C#?** In the [one-day benchmark](#would-rust-build-minute-candles-faster), Rust used less peak memory and its median time to build minute candles from compressed data was 4.2% lower. With the records already in memory, the medians were less than 1 ms apart. Neither prototype ran the full engine. Revisit performance if profiling shows where optimized C# misses a latency or memory budget.

NautilusTrader can run strategy callbacks between trades in a single event. Grouping by timestamp can merge distinct events. TauTick would still have to control when both the strategy and the simulated exchange may act.

**The biggest risk is the cost of maintaining order matching.** A scan for price touches can proceed without a fill model. If partial fills and linked cancellations become costly to maintain, compare a minimal C# matcher with the unmodified `nautilus-execution` matcher on [two four-print paths and one multi-print event](#proposed-matching-test). Reconsider that component if it preserves every event boundary, avoids a second order ledger and costs less to maintain through an upgrade. Packaging and licensing checks would still apply.

The C# choice is the current working direction. [ADR 0006][adr] requires the same strategy logic, inputs and starting state to produce the same triggers in both modes. It leaves the implementation language open. The [beta milestone][beta] requires simulated orders and leaves matching and slippage rules open. The trade index and example rules below are proposals. [Platform status][status] describes what runs today.

## Which components would benefit from reuse?

This comparison pairs TauTick at `1ff77f9` with the Rust crate [nautilus-backtest 0.70.0][package]. Its [published revision][vcs] is `94490f6e9c61db83253c19a082f45c4ab1079772`. The archive checksum matched the registry index. The packaged engine source, venue configuration and license matched that revision byte for byte.

The findings combine Rust source inspection, synthetic .NET runs, a storage experiment and a small C# and Rust benchmark. The benchmark covers trade publication and minute candles. The performance and maintenance costs of running NautilusTrader or porting the full TauTick engine remain open.

| Component | Evidence from the Rust source | Recommendation for TauTick |
| --- | --- | --- |
| Databento ingestion | With trades enabled, the [market-by-order (MBO) decoder][decoder] emits positive-size trades and skips Fill attribution. It sets `ts_event` from **receive** time and defaults `ts_init` to that value. A [separate buffer][buffer] preserves last-record flags for book deltas. | **Keep** the [DBN reader][reader]. Preserve the dated contract, instrument ID, sequence, quality, unknown side, exact price and size, both nanosecond clocks, source record and closing record. A delta boundary alone cannot recover a trade’s publication cursor. |
| Historical storage and range queries | The [Parquet catalog][query] offers typed results and a paged path. The [range SQL][sql] orders by `ts_init` and includes both bounds. | **Keep** the verified day cache and original recording. **Test** a [trade index](#does-local-storage-require-a-rust-engine) for range queries. Key it by revision, contract and segment. Preserve source order, publication and coverage. Filter exchange time in `[start,end)` and publication through the requested cursor separately. A time-only filter cannot separate records 3 and 4 or find every later correction. |
| Event timing | The [replay key][key] starts with `ts_init`. Ordinary trades and quotes have no source ordinal in that key. [Stream priority][ties] can break ties. [Row dispatch][dispatch] settles work between rows. | **Keep** the [session][session] as sole writer. Collect [published prints][history] in order and evaluate once on `EventCompleted`, including events without trades. Keep the exchange watermark separate from simulated arrival time. |
| Indicators | Rust [HLC3][hlc] and [VWAP][vwap] support a manually reset window and ignore zero weight. The accumulator uses `f64` and adds contributions. | **Reuse** the [checked decimal study][study] and [suffix rebuild][suffix]. Select eligible closed bars for this rule. Keep coverage alongside priced bars. Test decisions near tick boundaries before considering a numeric replacement. |
| Scan and replay | [Streaming runs][streaming] can retain state across batches, with a restriction on splitting equal timestamps. | **Build** the shared evaluator above the session. Run it unrestricted or pace it from the host. Store the matched contract, revision, segment, completed record and contributing print. Reopen by warming from the same initialization point. |
| Order matching | The [execution crate][execution] exposes a [matcher][matcher] that needs an instrument, clock, cache, account and order settings, fee and fill models. It builds its own book. | **Start in C#** when simulated fills are needed. Keep simulated positions and orders separate from recorded liquidity. Any future comparison must count the cost of synchronizing the Rust matcher’s cache and book, even for one contract. |
| .NET desktop | The [backtester][backtest] builds a Rust `rlib`. Python and persistence streaming are optional. This artifact supplies no ready-to-load .NET library. | **Keep** [chart drawing][architecture] in Avalonia, consuming prepared frames. If needed, **adapt** a single worker behind a versioned C interface or local process. Pass batches of whole events with exact integers and return cursor-tagged results. Handle cancellation, ownership, errors and stale seek results outside drawing. |

### Cost for one maintainer

| Path | Work saved | Work retained or added and what would justify it |
| --- | --- | --- |
| Existing .NET engine | Reuse the reader, book, cursor, bar corrections, studies and desktop delivery. Keep one application build and dependency update process. | Own the evaluator and fill model. Prefer this while a small explicit model covers the agreed orders. Reconsider if order lifecycle work dominates. |
| Selected crates through an adapter | Reuse matching and contingencies independently of the backtest loop. Consider storage in a separate experiment. | Pin the crate graph and features, translate events and reconcile results. Repeat the trace and replacement or relinking tests on both platforms. Require lower maintenance effort across a real dependency upgrade. |
| Unmodified Rust backtester | Reuse simulated venues, clocks, command processing and strategy dispatch together. | Replace the evaluation loop and connect user strategies, history, actions, seek and desktop control. Reconsider if a supported input path preserves event boundaries for **both** strategies and execution, including a pause within a timestamp, and removes more code than it adds. |
| Narrow fork | A change to dispatch could give a whole event one settlement boundary. | Own patch rebases, release tracking, regression fixtures and modified-source delivery. Consider only after demonstrating a single blocker, a small patch suitable for upstream, an upgrade rehearsal and a way to retire the patch. It would leave the decoder and study differences in place. |

The [upstream platform table][platforms] lists Windows and Linux x86-64. The [manifest][workspace] specifies Rust 1.100.1. A Rust trial adds a pinned toolchain, Cargo lockfile, features and [precision mode][precision] alongside .NET and NuGet. Repeat the fixtures on each update. A helper process adds serialization, startup and recovery work. An in-process native crash can take down the desktop. Neither option has been packaged here.

- On **Windows**, test an MSVC-targeted DLL or executable, runtime dependencies, loading and replacement after shutdown.
- On **Linux**, test a shared object or executable on the oldest intended libc baseline, including loader paths and permissions.
- On both, test a clean install, upgrade, rollback and a missing or incompatible native dependency.

## Does local storage require a Rust engine?

**C# can query the same files.** NautilusTrader’s [persistence crate][persistence] uses three Apache projects. Parquet stores columns on disk, Arrow carries batches in memory and DataFusion executes queries. An isolated .NET probe used DuckDB as the query engine and [streamed Arrow batches][duck] into C#. [DataFusion’s Python bindings][df] read the same data. The probe used TauTick fields and bypassed NautilusTrader’s schema and trading engine. DuckDB still adds a native library to package and update on both platforms.

### What one recorded day showed

The input matched the published SHA-256 for the [October 28 ESZ6 reference day][reference]. The probe wrote one Parquet file with all normalized updates and another with just the trades, both in record order. Each trade kept its source record, exchange and receive nanoseconds, sequence, flags, side, integer price and size, instrument, closing record and closing receive time.

| On disk | Size | What the file can answer |
| --- | ---: | --- |
| Compressed DBN | 228.18 MB | Original evidence for replay and rebuilding caches |
| All updates in Parquet | 309.24 MB | Book reconstruction from initialization and trade queries |
| Trades in Parquet | 9.00 MB | Which prints were visible by a given record |

Both Parquet sizes are **additional**. Staging the entire day in memory and writing both files once took 40.3 s with 1.85 GiB peak RSS. This probe did not isolate the cost of building just the trade file. The [later storage comparison](local-storage-evaluation.md) measures trade-only preparation with a different schema and writer. At 250 equally sized days the 9 MB trade files alone would add about 2.25 GB. That projection excludes indexes and checkpoints.

C# matched all 14,955,606 normalized updates field by field against the original reader. It also checked the publication positions of all 520,118 trades. Both query engines returned the same ordered trades for the day and for 12:00–12:05 UTC. The first trade at 9,416 was hidden through 9,421 and appeared at 9,422.

**Range lookup.** Select trades in the exchange-time range `[start,end)` whose closing record is at or before the cursor. Return them in source order. At the final cursor, C# read all 11 fields of the 1,196 noon-window trades in a median **29 ms** from the trade file and **65 ms** from the full Parquet file. Reading all trades from the trade file took **235 ms**. Each median covers nine queries after one warm-up on an open connection. These times exclude book reconstruction, strategy evaluation and rendering.

**Whole-day replay.** Both readers fed the same [cursor session][inspect], maintaining the book and 15-second candles. The original DBN took **10.16 s** versus **14.26 s** for one sequential pass over all Parquet updates with a record-order check. Median process peak RSS was **57 MiB** and **117 MiB** respectively. A separate trial sorting each page of 524,288 records by source position took a median 19.17 s over three runs. Each run reached 12,398,988 completed events and 1,535,372 contracts. Replay timings include conversion into TauTick updates. They exclude hashing, cache construction and process or connection startup.

The sequential comparison used three pairs in fresh processes with warm files, reversing the run order each pair. Replay durations are medians. GNU time measured process peak RSS. The probe ran on Ubuntu 24.04.5 x86-64, Broadwell virtual CPU, .NET SDK 10.0.116 Release, DuckDB.NET.Data.Full 1.5.6 with one query thread, Apache.Arrow 23.0.0 and Zstandard compression in groups of 65,536 rows. DataFusion 56.0.0 with PyArrow 26.0.1 checked compatibility only.

### Would Rust build minute candles faster?

Two standalone programs scanned the same [verified ESZ6 day][reference]. Both buffered non-snapshot trades until the event ended and built UTC minute OHLCV by exchange nanoseconds, breaking ties by source record. All 64 timed passes matched an independent Python check on 14,955,606 records, 12,398,988 completed events, 520,118 trades, 1,535,372 contracts and 1,380 priced minutes. Ordered checksums agreed for event boundaries, trades with publication positions and candles.

| Input and implementation | Trial 1 median | Trial 2 median | All 16 runs, median (range) | Peak RSS |
| --- | ---: | ---: | ---: | ---: |
| Compressed DBN, C# | 2,050.3 ms | 1,894.7 ms | 1,979.1 ms (1,817.0–2,402.8) | 33.7 MiB |
| Compressed DBN, Rust | 1,913.8 ms | 1,876.5 ms | 1,895.9 ms (1,732.6–2,244.3) | 5.6 MiB |
| DBN in memory, C# | 151.6 ms | 140.5 ms | 146.6 ms (131.2–171.7) | 829.7 MiB |
| DBN in memory, Rust | 150.8 ms | 142.3 ms | 145.7 ms (127.7–334.6) | 803.6 MiB |

Each trial ran eight alternating pairs after one warm-up per worker and input. Rust went first in trial 1 and C# in trial 2. Both used the same logical CPU on the shared Linux host above. C# used .NET 10.0.16 Release with tiered compilation disabled. Rust 1.100.1 used optimization level 3 and the native CPU target. Wall times exclude startup and initial JIT compilation.

Compressed passes included opening the warm file, streaming through the same native libzstd 1.5.5 reader and closing it. In-memory passes started with the raw DBN records already decompressed. Linux process peak RSS includes the runtime, warm-up and, for the memory test, a 798.7 MiB input per worker.

Rust finished first in 12 of 16 compressed pairs. Its pooled median was **4.2% lower**, though the difference between medians fell from 136.5 ms to 18.2 ms across trials. In memory the pooled gap was **under 1 ms** and the lead changed hands. Neither program rebuilt the book, tracked coverage or historical cursors, or ran strategies. These measurements give little reason to port TauTick for candle throughput alone.

### What to try next

Use a rebuildable trade index to find candidates. A trade file omits events like record 7 below that can close a candle without publishing a trade. It also lacks independent coverage changes and the resting book. Confirm matches from the original recording or a verified checkpoint with sufficient preceding state. Before trusting an accelerated scan, compare the entire trigger list with full replay, including cases with corrections and gaps. Reopening only the matches found would miss false negatives. Keep the existing day cache for chart browsing.

Consider a Rust implementation only if profiling that workload finds a persistent bottleneck. Compare the smallest expensive stage against an optimized .NET implementation on identical inputs. Include data transfer, packaging and ongoing maintenance. A result for one stage can justify moving that stage. A full rewrite would need separate evidence that the gain depends on replacing the rest of the engine.

## When can a VWAP touch fire?

Use one invented instrument `SYN`, ID 7, with a 0.25 tick. Let **T** be 2025-01-02 00:00:00 UTC. Consecutive one-minute bars A, B and C start at T−60 s, T and T+60 s. Fix the anchor at the start of A across midnight. This is a bar-based estimate, independent of the trading session calendar.

**Apply one event at a time.** Make all its prints, coverage and [bar revisions][time] visible together. A trade belongs to the UTC minute containing its exchange timestamp, including the left edge and excluding the right. The greatest non-snapshot exchange time or confirmed coverage end seen so far closes earlier minutes. Receipt time, pausing and end of input cannot close one.

**Use only complete M1 bars.** For each priced, closed, fully covered minute from A, accumulate `((high + low + close) / 3) × volume` and divide the running sum by total volume. Wait for positive volume. A fully covered quiet minute adds zero weight. Any closed minute with a gap makes this rule incomplete. The chart may display a forming bar. The rule cannot use its close.

Emit at most one setup per event, recording the first newly visible print equal to that VWAP in source order. A print correcting an already closed minute revises the calculation from its publication onward and is ineligible as a fresh touch. No order is implied. This equality test is a synthetic setup rule, independent of any entry detector.

### Input and expected trace

Read top to bottom. Times are exchange offsets from T. Receive time is exchange time plus 1,000 ns except at record 8, received at T+61 s. Sequence equals record, all prints have unknown aggressor, and there are no snapshots, book mutations or flagged quality problems. Only the stated records certify coverage. Prices are in units, quantities in contracts.

| Record | Exchange offset | Input | State visible to the rule |
| --- | --- | --- | --- |
| 1 | −30 s | 100 × 4, end | A forming. No VWAP yet. |
| 2 | 0 | 100 × 1, event continues | Cursor stays at 1. No print or closure published. |
| 3 | 0 | No action, end, cover A | A closes at 100. Print 2 belongs to B and becomes visible now. **Signal at 3**, VWAP 100. |
| 4 | 0 | 101 × 1, end | Separate event at the same time. B volume is now 2. VWAP 100, no touch. |
| 5 | +30 s | 100 × 1, event continues | Cursor stays at 4. No decision. |
| 6 | +30 s | 103 × 1, end | Publish prints 5 and 6 together. **Signal at 6** from 5 at 100. The latest print alone would miss it. |
| 7 | +60 s | No action, end, cover B | B closes with OHLC 100, 103, 100, 103 and volume 4. HLC3 is 102. VWAP is `(100×4 + 102×4)/8 = 101`. |
| 8 | −1 ns | Late 103 × 4, end | A now has HLC3 102, volume 8 and `CorrectionRecord=8`. Replace A and rebuild through B. VWAP is `(102×8 + 102×4)/12 = 102`. No new signal. |
| 9 | +120 s | No action, end, cover C | C is closed and known quiet. Prices absent, volume 0. VWAP stays 102. |
| 10 | +121 s | 102 × 1, end | **Signal at 10**. The minute starting at T+120 s stays open even at end of input. |

**Check the earlier cursor.** Even after 8, an as-of query at 7 returns A with volume 4 and no correction. Using the final A at cursor 3 would erase a real match. A match opened from a scan must stop at 3 with B volume 1, even though 4 has the same timestamp.

**Vary coverage.** Removing C’s coverage at 9 gives Missing. Covering only its first 30 seconds gives Partial. In both runs C closes with unknown volume and records 9 and 10 report incomplete. Earlier signals stand.

**The headless check passed on Linux.** A temporary .NET 10.0.116 Release harness on Ubuntu 24.04 x86-64 used `InMemoryOrderBookSource`, `MarketDataSession` with trade history and `ReplayVwap`. The harness supplied the rule. For all three coverage variants, `RunToEnd` and repeated `Step` with a pause after 3 agreed on bars, VWAP and matches. Each input prefix reproduced its completed events, including truncation after 2 or 5. This checks headless data and a sample consumer. Desktop transport, strategy timers and a production strategy runner were outside the check.

<details>
<summary>Reproduce the VWAP trace with Bash and .NET 10 from the TauTick repository root</summary>

This shorter check recomputes from the anchor at each step. The first column identifies seconds of coverage in C. A blank print means no signal.

```bash
(
set -eu
work=$(mktemp -d)
trap 'rm -rf -- "$work"' EXIT
printf '#:project %s/src/TauTick.Studies/TauTick.Studies.csproj\n' "$PWD" > "$work/Trace.cs"
cat >> "$work/Trace.cs" <<'CS'
using TauTick.MarketData;
using TauTick.Studies;

var t = DateTimeOffset.Parse("2025-01-02T00:00:00Z").ToUniversalTime();
var anchor = t.AddMinutes(-1);
const long s = 1_000_000_000;
ulong Ns(long delta) => (ulong)(t.ToUnixTimeSeconds() * s + delta);
OrderBookUpdate Row(int n, long delta, decimal? price = null, uint size = 1,
    bool end = true, TradeCoverageRange? coverage = null)
{
    var p = new ReplayPosition(n, Ns(delta), Ns(n == 8 ? 61*s : delta+1000), (uint)n, false, false);
    return new(7, p, OrderAction.None, OrderSide.None, 0, 0, 0, end, false,
        price is decimal x ? new(7, p, (long)(x*s), size, OrderSide.None) : null, coverage);
}
foreach (int seconds in new[] { 60, 30, 0 })
{
    OrderBookUpdate[] rows = [
        Row(1,-30*s,100,4), Row(2,0,100,end:false), Row(3,0,coverage:new(Ns(-60*s),Ns(0))),
        Row(4,0,101), Row(5,30*s,100,end:false), Row(6,30*s,103),
        Row(7,60*s,coverage:new(Ns(0),Ns(60*s))), Row(8,-1,103,4),
        Row(9,120*s,coverage:seconds == 0 ? null : new(Ns(60*s),Ns((60+seconds)*s))),
        Row(10,121*s,102)
    ];
    using var session = new MarketDataSession(new InMemoryOrderBookSource("SYN", 7, rows));
    var study = new ReplayVwap(new(VwapPrice.Hlc3, anchor.Ticks));
    while (session.Step())
    {
        long cursor = session.LastComplete!.Value.Record;
        var bars = session.ReadTimeBars(TimeSpan.FromMinutes(1), anchor, t.AddMinutes(3), cursor).Bars;
        var closed = bars.Where(b => b.IsClosed).ToArray();
        if (closed.Any(b => !b.IsComplete)) {
            Console.WriteLine($"{seconds}s {cursor} incomplete");
            continue;
        }
        var priced = closed.Where(b => b.Values != null).Select(b => b.Values!).ToArray();
        var v = study.Update(priced, 0)?.Values[^1];
        var hit = session.ReadTrades(cursor).FirstOrDefault(x => x.VisibleAt.Record == cursor
            && x.Print.PriceNanos / (decimal)s == v
            && !closed.Any(b => b.CorrectionRecord == cursor
                && x.Print.Position.EventNanoseconds >= (ulong)b.StartUtc.ToUnixTimeSeconds()*s
                && x.Print.Position.EventNanoseconds < (ulong)(b.StartUtc + b.Interval).ToUnixTimeSeconds()*s));
        Console.WriteLine($"{seconds}s {cursor} VWAP={v} print={hit?.Print.Position.Record}");
    }
}
CS
dotnet run --file "$work/Trace.cs" -c Release --artifacts-path "$work/out"
)
```

</details>

### Where the Rust paths agree or diverge

- **Records 2–4 and 5–6 diverge under direct row delivery.** The exchange sees each row before the data engine. The engine drains callbacks and commands and settles venue work before the next row. With one trade per row, code can act on 2 before 3 or on 5 before 6. Giving each pair one timestamp still permits those callbacks. Grouping by timestamp would also merge 3 and 4. A single custom event could hide partial input from a strategy, but [exchange routing][routing] bypasses custom rows. A separate path must still drive matching.
- **The anchor agrees given eligible inputs.** Rust VWAP has an explicit reset and no date check. With A and B supplied once at their closes it should reach 101. Resetting at midnight would give 102. Appending corrected A to the old totals gives `(808 + 816)/16 = 101.5`. Reset and replay the corrected sequence, or replace its prior contribution. The accumulator has no coverage input. Agreement on decimal thresholds, revisions and gap suppression needs an adapter test.
- **Record 8 exposes a clock mismatch.** The default Rust [trade aggregation input][aggregate] uses `ts_init`. With the decoder defaults, arrival at T+61 s would place this input in C. Its exchange time puts it in A. Sorting by exchange time instead would disclose it too early. If retaining exchange time in `ts_event`, also test the [L1 stale-trade check][stale], which can skip execution of older trades. Never let a matching filter discard a bar correction.
- **Pause and resume remain unverified in Rust.** Add a timer due at the shared receipt time of 3 and 4. For this test use virtual receipt time, source order within a tie and timers after all events at that time. Expect 3, a frozen view, 4, then the timer once. The engine [runs earlier timers first][timers] and flushes tied timers at timestamp change or input exhaustion. Ending a streaming batch at 3 risks an early flush. Test pausing inside that group with no advance, or reconstruct from initialization with the same [action and clock history][experiment]. A stored final candle cannot restore this state.

## Which exit was touched first?

Start a separate synthetic minute already long one contract at 6000.00. At 0.25 per tick the sell stop is **5997.50** (10 ticks down) and the sell limit is **6003.25** (13 ticks up). Use one completed event per one-contract print, at offsets 0, 1, 2 and 3 seconds. Keep the same tick, clock and unknown-side convention. At +60 s close with a no-action record confirming the whole minute. For a touch, compare each last trade inclusively against the two thresholds, allowing a trade through a level.

| Source order | First touch observed | Other threshold crossed |
| --- | --- | --- |
| 6000 → 6003.50 → 5997.25 → 6000 | Target at record 2 | Stop at 3 |
| 6000 → 5997.25 → 6003.50 → 6000 | Stop at record 2 | Target at 3 |

The same headless harness read both paths with `ReadTrades` and `ReadTimeBars`. Both gave **O 6000, H 6003.50, L 5997.25, C 6000, V 4**. Any fixed high-first order picks the first path twice. Visiting the extreme nearer the open first picks the second twice. With only this bar the answer is unknown.

### Proposed matching test

Use a funded margin account and an L1 book driven only by trades. Start with both one-lot, reduce-only exits accepted at the venue and linked to each other as one-cancels-the-other (OCO). Set the stop-market trigger to last price and enable venue-managed contingencies. Explicitly set `trade_execution=true` and `bar_execution=false`. The [venue builder][venue] enables both by default. With bar execution disabled, [bar matching][bar] returns immediately.

[Accepted trades][trade] update last price and drive matching. With [unknown aggressor][prices] the core uses the print for both sides. A [sell limit][limits] tests the bid, while the [chosen stop trigger][stop] uses last price.

**For a simple reference model**, assume one available lot, no competing queue, no fees, no additional slippage, zero latency and immediate cancellation on full fill. Fill the resting limit at 6003.25 on path one and the stop at the crossing print of 5997.25 on path two. Expect one fill at 2, the sibling canceled before 3 and a flat position thereafter.

**Actual fills remain unverified.** A print alone proves neither available liquidity nor queue priority. Rust checks [available quantity][liquidity] and routes [OCO after a fill][oco] to [eligible cached siblings][cancel]. Verify actual prices, quantities, event order and cancellation in a run. In a separate no-fill test, withhold liquidity at the target. A touch alone must leave the stop live.

**Vary the arrival time.** A scan for first touches needs no matcher. For a simulated order, record the decision cursor and estimate when the order reaches the venue. Model feed delay only if the input clock does not already reflect it, then add processing and routing delays. A market buy depends on asks and available size when it arrives. Without that evidence, report a touch or an explicitly modeled fill. Run several delays and report how the outcome changes.

**Check for an impossible fill.** Reuse records 5–6 from the VWAP example. Submit a sell limit at 103 in response to the touch at 100. Make a newly submitted order eligible only on a subsequent completed event. The 103 print already in the triggering event cannot fill it. An adapter may process ordered prints for previously active orders once the entire event is known. Buffer [execution notifications][handler] until that boundary and prevent reentrant decisions. Check that submitting after the event cannot match stale liquidity from that event either.

## Distribution checklist for the owner

The published `nautilus-backtest` 0.70.0 crate inherits **`LGPL-3.0-only`** from the [workspace manifest][workspace]. The [upstream license][lgpl] incorporates [GNU GPL version 3][gpl] with additional permissions. TauTick’s [own declaration][license] says “To be determined.” This assessment leaves it open. Confirm the actual combination and distribution terms with counsel before shipping.

- [ ] **Inventory dependencies before redistribution.** Internal use without conveying copies does not require public release (GPL §2). Inventory every shipped crate, native library, feature and modification. Check each license independently, including [feature-specific terms][other]. Preserve [Nautech Systems’ copyright][notice], other notices and warranty disclaimers. Supply both license texts when redistributing the library, including unmodified source (GPL §4).
- [ ] **If publishing modified library source**, identify changes and dates prominently, retain notices, keep the modified library as a whole under LGPLv3 and check interactive notice obligations (GPL §5). For a modified facility relying on application-supplied functions or data beyond call arguments, make a good-faith effort to preserve meaningful operation when those inputs are absent or evaluate LGPL §2’s GPL-only alternative.
- [ ] **For library binaries, even unchanged**, provide matching machine-readable Corresponding Source including modifications and necessary build scripts under GPL §6. For downloads, one route is equivalent access at no extra charge beside the binary, with clear directions and maintained availability (§6d). Archive the actual release inputs. A link to a moving branch is insufficient.
- [ ] **For a linked application**, LGPL §4 allows application terms of your choice subject to conditions. Give prominent notice of library use and coverage, include both licenses, and add library copyright and license pointers wherever runtime copyright notices appear. Terms must allow modifying the library portions and reverse engineering to debug those changes. Check incorporated header material (§3) and combined libraries (§5) where applicable. Provide installation information if required under LGPL §4(e) and GPL §6. Choose and test a §4(d) route for each linkage.
  - **Relink (§4d0).** Supply Minimal Corresponding Source plus Corresponding Application Code in a form and under terms permitting recombination with a modified library. Provide suitable objects or source, required data, tools and instructions through GPL §6. Prove a recipient can actually relink the Rust parts.
  - **Replace (§4d1).** Dynamically use a library present on the user’s system and support an interface-compatible modified replacement. Test a rebuilt DLL and shared object. A replaceable wrapper can itself statically link the Rust crates. Assess that inner combination too.
- [ ] **Resolve product terms with the owner.** Choose TauTick’s source license, redistribution and contributor terms, which application materials can ship for relinking, and who maintains source access and replacement tests. Check signing, installer, store and EULA restrictions. Determine which parts qualify as an independent application, a library modification or a combined work. A process boundary alone does not settle that question.

[persistence]: https://github.com/nautechsystems/nautilus_trader/blob/94490f6e9c61db83253c19a082f45c4ab1079772/crates/persistence/Cargo.toml#L66-L81
[reference]: https://github.com/TauTick/tautick/blob/1ff77f99aab315afaabc30c0b3f959543a2c67e4/docs/esz6-candle-verification.md#L1-L28
[inspect]: https://github.com/TauTick/tautick/blob/1ff77f99aab315afaabc30c0b3f959543a2c67e4/src/TauTick.MarketData/MarketDataSession.cs#L17-L25
[duck]: https://github.com/Giorgi/DuckDB.NET/blob/e28f086d7bc0abe26353b0ef4185d8ded1bdc917/DuckDB.NET.Data/DuckDBCommand.cs#L116-L158
[df]: https://github.com/apache/datafusion-python/blob/4a42fb05aff3e9fe579cf841b4a5e4d59f8939f5/README.md#L17-L56
[package]: https://docs.rs/crate/nautilus-backtest/0.70.0
[vcs]: https://docs.rs/crate/nautilus-backtest/0.70.0/source/.cargo_vcs_info.json
[workspace]: https://github.com/nautechsystems/nautilus_trader/blob/94490f6e9c61db83253c19a082f45c4ab1079772/Cargo.toml#L57-L76
[backtest]: https://github.com/nautechsystems/nautilus_trader/blob/94490f6e9c61db83253c19a082f45c4ab1079772/crates/backtest/Cargo.toml#L1-L77
[execution]: https://github.com/nautechsystems/nautilus_trader/blob/94490f6e9c61db83253c19a082f45c4ab1079772/crates/execution/Cargo.toml#L18-L49
[platforms]: https://github.com/nautechsystems/nautilus_trader/blob/94490f6e9c61db83253c19a082f45c4ab1079772/README.md#L17-L22
[precision]: https://github.com/nautechsystems/nautilus_trader/blob/94490f6e9c61db83253c19a082f45c4ab1079772/README.md#L224-L244
[other]: https://github.com/nautechsystems/nautilus_trader/blob/94490f6e9c61db83253c19a082f45c4ab1079772/README.md#L678-L685
[decoder]: https://github.com/nautechsystems/nautilus_trader/blob/94490f6e9c61db83253c19a082f45c4ab1079772/crates/adapters/databento/src/decode/market_data.rs#L148-L217
[buffer]: https://github.com/nautechsystems/nautilus_trader/blob/94490f6e9c61db83253c19a082f45c4ab1079772/crates/adapters/databento/src/decode/market_data.rs#L228-L262
[aggregate]: https://github.com/nautechsystems/nautilus_trader/blob/94490f6e9c61db83253c19a082f45c4ab1079772/crates/data/src/aggregation.rs#L82-L100
[query]: https://github.com/nautechsystems/nautilus_trader/blob/94490f6e9c61db83253c19a082f45c4ab1079772/crates/persistence/src/backend/parquet/catalog/query.rs#L392-L485
[sql]: https://github.com/nautechsystems/nautilus_trader/blob/94490f6e9c61db83253c19a082f45c4ab1079772/crates/persistence/src/common/datafusion.rs#L548-L595
[key]: https://github.com/nautechsystems/nautilus_trader/blob/94490f6e9c61db83253c19a082f45c4ab1079772/crates/data/src/replay/iterator.rs#L708-L776
[ties]: https://github.com/nautechsystems/nautilus_trader/blob/94490f6e9c61db83253c19a082f45c4ab1079772/crates/backtest/src/data_iterator.rs#L36-L52
[dispatch]: https://github.com/nautechsystems/nautilus_trader/blob/94490f6e9c61db83253c19a082f45c4ab1079772/crates/backtest/src/engine.rs#L1136-L1182
[routing]: https://github.com/nautechsystems/nautilus_trader/blob/94490f6e9c61db83253c19a082f45c4ab1079772/crates/backtest/src/engine.rs#L2087-L2127
[timers]: https://github.com/nautechsystems/nautilus_trader/blob/94490f6e9c61db83253c19a082f45c4ab1079772/crates/backtest/src/engine.rs#L2182-L2248
[streaming]: https://github.com/nautechsystems/nautilus_trader/blob/94490f6e9c61db83253c19a082f45c4ab1079772/crates/backtest/src/engine.rs#L749-L765
[hlc]: https://github.com/nautechsystems/nautilus_trader/blob/94490f6e9c61db83253c19a082f45c4ab1079772/crates/indicators/src/support/mod.rs#L36-L38
[vwap]: https://github.com/nautechsystems/nautilus_trader/blob/94490f6e9c61db83253c19a082f45c4ab1079772/crates/indicators/src/average/vwap.rs#L36-L103
[matcher]: https://github.com/nautechsystems/nautilus_trader/blob/94490f6e9c61db83253c19a082f45c4ab1079772/crates/execution/src/matching_engine/mod.rs#L186-L225
[handler]: https://github.com/nautechsystems/nautilus_trader/blob/94490f6e9c61db83253c19a082f45c4ab1079772/crates/execution/src/matching_engine/mod.rs#L304-L312
[venue]: https://github.com/nautechsystems/nautilus_trader/blob/94490f6e9c61db83253c19a082f45c4ab1079772/crates/backtest/src/config.rs#L470-L530
[bar]: https://github.com/nautechsystems/nautilus_trader/blob/94490f6e9c61db83253c19a082f45c4ab1079772/crates/execution/src/matching_engine/mod.rs#L1481-L1503
[stale]: https://github.com/nautechsystems/nautilus_trader/blob/94490f6e9c61db83253c19a082f45c4ab1079772/crates/execution/src/matching_engine/book.rs#L508-L545
[trade]: https://github.com/nautechsystems/nautilus_trader/blob/94490f6e9c61db83253c19a082f45c4ab1079772/crates/execution/src/matching_engine/mod.rs#L1927-L1957
[prices]: https://github.com/nautechsystems/nautilus_trader/blob/94490f6e9c61db83253c19a082f45c4ab1079772/crates/execution/src/matching_engine/mod.rs#L1977-L2029
[limits]: https://github.com/nautechsystems/nautilus_trader/blob/94490f6e9c61db83253c19a082f45c4ab1079772/crates/execution/src/matching.rs#L418-L447
[stop]: https://github.com/nautechsystems/nautilus_trader/blob/94490f6e9c61db83253c19a082f45c4ab1079772/crates/execution/src/matching.rs#L594-L610
[liquidity]: https://github.com/nautechsystems/nautilus_trader/blob/94490f6e9c61db83253c19a082f45c4ab1079772/crates/execution/src/matching_engine/mod.rs#L4323-L4374
[oco]: https://github.com/nautechsystems/nautilus_trader/blob/94490f6e9c61db83253c19a082f45c4ab1079772/crates/execution/src/matching_engine/mod.rs#L5882-L5904
[cancel]: https://github.com/nautechsystems/nautilus_trader/blob/94490f6e9c61db83253c19a082f45c4ab1079772/crates/execution/src/matching_engine/mod.rs#L6028-L6050
[notice]: https://github.com/nautechsystems/nautilus_trader/blob/94490f6e9c61db83253c19a082f45c4ab1079772/crates/backtest/src/engine.rs#L1-L14
[lgpl]: https://github.com/nautechsystems/nautilus_trader/blob/94490f6e9c61db83253c19a082f45c4ab1079772/LICENSE
[gpl]: https://www.gnu.org/licenses/gpl-3.0.en.html
[license]: https://github.com/TauTick/tautick/blob/1ff77f99aab315afaabc30c0b3f959543a2c67e4/README.md#L55-L57
[adr]: https://github.com/TauTick/tautick/blob/1ff77f99aab315afaabc30c0b3f959543a2c67e4/docs/adr/0006-share-strategy-evaluation-between-scans-and-replay.md
[beta]: https://github.com/TauTick/tautick/blob/1ff77f99aab315afaabc30c0b3f959543a2c67e4/docs/adr/0001-first-backtesting-milestone.md
[roll]: https://github.com/TauTick/tautick/blob/1ff77f99aab315afaabc30c0b3f959543a2c67e4/docs/adr/0003-run-across-contract-rollovers.md
[status]: https://github.com/TauTick/tautick/blob/1ff77f99aab315afaabc30c0b3f959543a2c67e4/docs/platform-status.md
[architecture]: https://github.com/TauTick/tautick/blob/1ff77f99aab315afaabc30c0b3f959543a2c67e4/docs/architecture.md#L45-L56
[reader]: https://github.com/TauTick/tautick/blob/1ff77f99aab315afaabc30c0b3f959543a2c67e4/src/TauTick.Adapters.Databento/DatabentoMboReader.cs#L202-L238
[time]: https://github.com/TauTick/tautick/blob/1ff77f99aab315afaabc30c0b3f959543a2c67e4/docs/time-bars.md#L8-L48
[session]: https://github.com/TauTick/tautick/blob/1ff77f99aab315afaabc30c0b3f959543a2c67e4/src/TauTick.MarketData/MarketDataSession.cs#L112-L159
[history]: https://github.com/TauTick/tautick/blob/1ff77f99aab315afaabc30c0b3f959543a2c67e4/src/TauTick.MarketData/SessionTradeHistory.cs#L20-L63
[study]: https://github.com/TauTick/tautick/blob/1ff77f99aab315afaabc30c0b3f959543a2c67e4/docs/indicators.md#L13-L33
[suffix]: https://github.com/TauTick/tautick/blob/1ff77f99aab315afaabc30c0b3f959543a2c67e4/src/TauTick.Studies/ReplayVwap.cs#L17-L46
[experiment]: https://github.com/TauTick/tautick/blob/1ff77f99aab315afaabc30c0b3f959543a2c67e4/docs/recorded-session-research.md#L62-L90
[previous]: https://github.com/TauTick/tautick/blob/1ff77f99aab315afaabc30c0b3f959543a2c67e4/docs/historical-candle-generation.md#L5-L18

## Proposed follow-up work and acceptance checks

1. **Establish the C# reference scan.** Agree on the trace before implementing the shared evaluator. Record revision, concrete contract, segment, ordered print and event positions, clocks, coverage, corrections, indicator inputs, settings, actions and signals. Fix seeds and starting state. Require the three synthetic matches at records 3, 6 and 10, both incomplete variants and both first touches. Compare unrestricted, paused, stepped and reconstructed runs at each cursor, including the timer tie. Stop at the first discrepancy.
2. **Test the index against full replay.** Include events without trades, watermark and coverage changes, late corrections and same-time events. Verify revision changes invalidate stale entries. Compare every signal and reopened cursor against the full scan. Measure index build cost, bytes, seek latency and break-even reuse count. Keep the simpler path if the index misses a signal or saves too little time.
3. **Test simulated orders separately.** When fills are needed, run the proposed matching cases in C#. Record order events separately from signals. Include no-fill, partial-fill, delayed arrival and cancellation cases with explicit policies. If maintenance costs justify the Rust comparison, count engineering time, duplicated state, dependencies, packaging and one upgrade on Windows and Linux. Require a reproducible build and successful license and replacement or relinking checks before proposing shipment.
4. **Compare the two C# paths on one verified day.** Use the [ESZ6 reference recording][reference] for both the original and indexed scans. Freeze the byte hash, record count, initialization, coverage, workload and output checks. Compare Release builds on the same host per OS, with identical worker limits. First measure evaluator cost on the same in-memory sequence of completed events. Then time both paths from compressed bytes through verification, preparation, closed M1 VWAP, scan, result materialization and replay of the same selected matches. Include conversion, process and book reconstruction costs wherever incurred. For any matcher comparison, run a separate workload with identical orders. Require equal traces and counts before comparing speeds. [Past cache timings][previous] measured different work.
5. **Measure latency and peak memory.** Agree on budgets before the run. Separate cold preparation from verified cache hits and record OS cache conditions. Record hardware, OS, SDKs, feature flags and revisions. Warm up once, then alternate candidates for at least five pairs.
   - Report individual totals, median time to first usable candle and first match, total scan time and completed events per second. Sample the same early, middle and late seeks repeatedly. Report median and p95 from request to usable paused frame and from step to committed frame, with sample counts.
   - Record process peak RSS on Linux or peak working set on Windows and sample the simultaneous process-tree total at a fixed reported interval. Include native allocations and helpers, identify shared-page double counting and possible missed peaks. Compare within each OS. Track implementation and upgrade time separately from runtime costs.
6. **Scale only after parity and budget checks.** Repeat on a month, then a year with bounded queues and retained history. Preserve the anchor across file boundaries where required. Include gaps, corrections, canceled and restarted imports and [contract rolls][roll] under an explicit roll policy. Reopen sampled matches on their original contract and event. Require the same triggers and fills, stable memory within budget and measured end-to-end times before changing the recommendation.
