# TauTick decision records

## What we have agreed

The trader chooses the history period and candle timeframe independently, saves bookmarks in the database, and can set a usual replay lead-in with individual overrides. Any historical chart can supply an interval for inspecting liquidity. The trader can update an existing historical chart or open a new one to compare intervals. A trader can keep several detail charts visible and can load or unload detail for part of the history. Candle-only replay remains usable when an MBO view reports missing coverage. [Bookmarks](0002-bookmark-areas-of-interest.md) · [Chart browsing and replay](0005-browse-candles-as-soon-as-ready.md)

[Registering a folder](../local-market-data.md#registering-a-folder) catalogs metadata only. An explicit load verifies and prepares the recordings it needs. An [automated strategy run](../local-market-data.md#running-a-strategy-over-five-years-of-mbo) can stream five years of MBO in batches without importing the archive into a chart. It reuses existing cached data by default. Traders can [enable disk caching of newly prepared data](../local-market-data.md#disk-cache-during-automated-backtests) for a run.

The trader explicitly requests new history. Scrolling and zooming only change the view. **Automatic** considers the replay group's current needs, shows the chosen source and explains why. Traders can override the choice for each series. Preparation starts automatically with a warning for expensive loads. Traders can cancel at any time. Browsing and replay share one reader with dedicated snapshot and streaming methods. Inspecting a snapshot leaves the playhead in place. Pressing **Start** for an interactive backtest runs the checks and warmup, then streams events as the playhead advances. [Loading and source selection](0007-load-history-and-choose-its-source.md) · [Reading history](0008-share-history-reads-between-browsing-and-replay.md)

The [local market data library](../local-market-data.md#storage-decision) will use indexed binary files for candles and individual executions. SQLite will catalog files, revisions and coverage. Charts and backtests share compatible data and loads already in progress. Closing one chart leaves work needed by other consumers running. TauTick will automatically attempt to repair damaged cache entries and notify the trader. Traders can pin selected ranges on disk, change the **100 GB** default cap and override automatic memory management. [Cache and pins](0009-share-market-data-and-pin-selected-ranges.md) · [Storage measurements](../local-storage-evaluation.md)

Explicitly opening a bookmark in replay starts paused. Charts that replay together can span windows and keep their own settings. The historical overview stays available. Manual backtesting will use the [same playhead controls for every setup](0012-move-the-replay-playhead-and-read-ahead.md). Traders can override the automatic read-ahead buffer size. Workspace restoration already recovers saved replay positions paused. Current workspace event replay requires MBO input. The agreed candle-only replay and planned heatmap extend that behavior. [Current workspace playback](../workspace.md#replay-groups) · [Current inputs](../workspace.md#replay-a-recorded-range) · [Restoration](../workspace.md#automatic-persistence-restoration-and-migration)

The beta also includes custom indicators, setup rules, strategies, and simulated manual and strategy orders. Dataset scans and replay use the same strategy evaluation, with the same triggers given the same inputs and starting state. A scan can span contract rollovers and each result leads back to the underlying contract. [Beta workflow](0001-first-backtesting-milestone.md) · [Rollovers](0003-run-across-contract-rollovers.md) · [Strategy evaluation](0006-share-strategy-evaluation-between-scans-and-replay.md)

Built-in and custom indicators and strategies declare their direct inputs. The engine [resolves their dependencies automatically](0011-resolve-indicator-and-strategy-dependencies.md), including the history needed to warm up nested calculations. Both indicators and strategies can declare [conditional dependencies](../market-data-engine.md#conditional-dependencies) and request detail only when their rule needs it.

Chart indicators [default to the entire loaded chart](../local-market-data.md#choosing-where-to-draw-an-indicator) when it already supplies their inputs. If they need additional market data, they default to the selected trading session. Traders can override either range.

Every backtest checks data and warmup automatically. Preflight warns about gaps affecting only conditional inputs. The gap policy applies when a calculation needs the missing range. By default, missing required evidence blocks or stops a run. Traders can opt to pause for a decision or continue with incomplete results. Each calculation determines when it recovers. Strategies wait for all required inputs and calculations before issuing signals again. [Backtest preflight and gap handling](0010-check-required-data-before-every-backtest.md) · [Recovery examples](../market-data-engine.md#calculation-recovery-after-a-gap)

## What still needs a decision

Continue the discussion one question at a time. A selection can open in a new historical chart, on the source chart, or in another open historical chart. Replay is a separate action. Should the selection offer **Open in new chart** directly so the trader can keep the overview visible in one step? For an in-place drill-down, restoring the previous timeframe, position and zoom with **Back** remains a proposal.

| Area | Open decisions |
| --- | --- |
| Historical detail charts | Which heatmap receives a selection when several are open? Should a companion footprint follow the new interval or stay on the previous observation for comparison? A shared time marker across different bar types and a heatmap layer behind candles are proposals. |
| Opening and leaving replay | Which charts participate when the trader opens a bookmark in replay? What identifies the end of replay when a bookmark supplies only a moment and a lead-in? Decide what happens to an active simulated trade when the trader seeks backward or opens the next bookmark. |
| Playback and data coverage | Should [dragging the playhead](../charting-mvp.md#replay-navigation) trigger a seek on release or wait for **Start**? Settle the speed controls. Defer details of [event, trade and candle stepping](0012-move-the-replay-playhead-and-read-ahead.md), including when M15 may incorporate the next M1 bar. Decide what the trader sees when selected depth is still loading or covers only part of the interval. |
| Bookmarks and annotations | Can a note or news marker exist independently of a replay bookmark? When should it appear during replay? What can the trader reopen when all source data for a saved bookmark is missing? The owner prefers to keep the bookmark visible. Also choose the initial history shown before an opened scan result or fill. |
| Shared cache | How should the library store a pin smaller than a daily file? How should it size the automatic RAM budget and choose among files eligible for eviction? [Pinning and releasing data](../local-market-data.md#pinning-and-releasing-data) |
| Custom code and simulated trading | Choose a first worked example that runs as both a scan and a replay. What should the C# declarations for inputs, warmup and recovery look like? What happens to open simulated orders across a gap? Decide whether manual and strategy orders use identical fill rules, what evidence permits a fill, and how to represent ambiguous bar-only outcomes and slippage. [Framework](0004-build-an-extensible-research-framework.md) · [Strategy evaluation](0006-share-strategy-evaluation-between-scans-and-replay.md) |
| Beta acceptance | Agree on the representative instrument, recording, machine and acceptable waits for first usable candles, timeframe changes, opening detail and seeking across bookmarks. Include repeat visits, fast playback and peak memory with several intervals open. Limiting simultaneous replays was suggested and remains undecided. [Platform status](../platform-status.md) · [Memory measurements](../replay-workflow.md#one-dataset-for-browsing-and-replay) |

Settle range-bar construction and price-row grouping when specifying those charts. Four ticks per NQ footprint row was an example. Rollover mechanics remain open. Measure the [combined catalog and file lookup](../local-storage-evaluation.md#smallest-implementation-step). Whether repeated seeks justify [periodic replay checkpoints](0012-move-the-replay-playhead-and-read-ahead.md#open-question-about-replay-checkpoints) remains open. The later detector experiment has its own questions about inputs, warmup and saved results. [Recorded-session experiment](../recorded-session-research.md#decisions-still-open)

## Decisions so far

- [0001 — Beta milestone and acceptance workflow](0001-first-backtesting-milestone.md)
- [0002 — Bookmark an observation before choosing its replay interval](0002-bookmark-areas-of-interest.md)
- [0003 — Run one strategy across contract rollovers](0003-run-across-contract-rollovers.md)
- [0004 — Build an extensible research framework for advanced traders](0004-build-an-extensible-research-framework.md)
- [0005 — Browse candles immediately and manage detail by interval](0005-browse-candles-as-soon-as-ready.md)
- [0006 — Share strategy evaluation between scans and replay](0006-share-strategy-evaluation-between-scans-and-replay.md)
- [0007 — Load history on demand and choose its source](0007-load-history-and-choose-its-source.md)
- [0008 — Use one history reader for browsing and replay](0008-share-history-reads-between-browsing-and-replay.md)
- [0009 — Share cached market data and let traders pin selected ranges](0009-share-market-data-and-pin-selected-ranges.md)
- [0010 — Check required data before every backtest](0010-check-required-data-before-every-backtest.md)
- [0011 — Resolve indicator and strategy dependencies automatically](0011-resolve-indicator-and-strategy-dependencies.md)
- [0012 — Move the replay playhead directly and read ahead](0012-move-the-replay-playhead-and-read-ahead.md)
