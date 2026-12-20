# TauTick decision records

## What we have agreed

The trader chooses the history period and candle timeframe independently, saves bookmarks in the database, and can set a usual replay lead-in with individual overrides. Any historical chart can supply an interval for inspecting liquidity. The trader can update an existing historical chart or open a new one to compare intervals. A trader can keep several detail charts visible and can load or unload detail for part of the history. Candle-only replay remains usable when an MBO view reports missing coverage. [Bookmarks](0002-bookmark-areas-of-interest.md) · [Chart browsing and replay](0005-browse-candles-as-soon-as-ready.md)

The trader explicitly requests new history. Scrolling and zooming only change the view. TauTick chooses a compatible source automatically, and the trader can inspect or override that choice without managing individual files. [Loading and source selection](0007-load-history-and-choose-its-source.md)

The [local market data library](../local-market-data.md#storage-decision) will use indexed binary files for candles and individual executions. SQLite will catalog files, revisions and coverage. [Storage measurements](../local-storage-evaluation.md)

Explicitly opening a bookmark in replay starts paused. Charts that replay together can span windows and keep their own settings. The historical overview stays available. Workspace restoration already recovers saved replay positions paused. Current workspace event replay requires MBO input. The agreed candle-only replay and planned heatmap extend that behavior. [Current workspace playback](../workspace.md#replay-groups) · [Current inputs](../workspace.md#replay-a-recorded-range) · [Restoration](../workspace.md#automatic-persistence-restoration-and-migration)

The beta also includes custom indicators, setup rules, strategies, and simulated manual and strategy orders. Dataset scans and replay use the same strategy evaluation, with the same triggers given the same inputs and starting state. A scan can span contract rollovers and each result leads back to the underlying contract. [Beta workflow](0001-first-backtesting-milestone.md) · [Rollovers](0003-run-across-contract-rollovers.md) · [Strategy evaluation](0006-share-strategy-evaluation-between-scans-and-replay.md)

## What still needs a decision

Continue the discussion one question at a time. A selection can open in a new historical chart, on the source chart, or in another open historical chart. Replay is a separate action. Should the selection offer **Open in new chart** directly so the trader can keep the overview visible in one step? For an in-place drill-down, restoring the previous timeframe, position and zoom with **Back** remains a proposal.

| Area | Open decisions |
| --- | --- |
| Historical detail charts | Which heatmap receives a selection when several are open? Should a companion footprint follow the new interval or stay on the previous observation for comparison? A shared time marker across different bar types and a heatmap layer behind candles are proposals. |
| Opening and leaving replay | Which charts participate when the trader opens a bookmark in replay? What identifies the end of replay when a bookmark supplies only a moment and a lead-in? Decide what happens to an active simulated trade when the trader seeks backward or opens the next bookmark. |
| Playback and data coverage | With only M1 bars, what does Step reveal and when may M15 incorporate the next minute? With trades or depth, distinguish stepping a trade, a price change and a complete book event. Recorded pace and fast playback are the usual workflow. Decide what the trader sees when selected depth is still loading or covers only part of the interval. |
| Bookmarks and annotations | Can a note or news marker exist independently of a replay bookmark? When should it appear during replay? What can the trader reopen when all source data for a saved bookmark is missing? The owner prefers to keep the bookmark visible. Also choose the initial history shown before an opened scan result or fill. |
| Custom code and simulated trading | Choose a first worked example that runs as both a scan and a replay. Specify required inputs and behavior across gaps. Decide whether manual and strategy orders use identical fill rules, what evidence permits a fill, and how to represent ambiguous bar-only outcomes and slippage. [Framework](0004-build-an-extensible-research-framework.md) · [Strategy evaluation](0006-share-strategy-evaluation-between-scans-and-replay.md) |
| Beta acceptance | Agree on the representative instrument, recording, machine and acceptable waits for first usable candles, timeframe changes, opening detail and seeking across bookmarks. Include repeat visits, fast playback and peak memory with several intervals open. Limiting simultaneous replays was suggested and remains undecided. [Platform status](../platform-status.md) · [Memory measurements](../replay-workflow.md#one-dataset-for-browsing-and-replay) |

Settle range-bar construction and price-row grouping when specifying those charts. Four ticks per NQ footprint row was an example. Rollover mechanics remain open. Measure the [combined catalog and file lookup](../local-storage-evaluation.md#smallest-implementation-step) and decide how much history to prepare per request. Replay checkpoint spacing remains open. The later detector experiment has its own questions about inputs, warmup and saved results. [Recorded-session experiment](../recorded-session-research.md#decisions-still-open)

## Decisions so far

- [0001 — Beta milestone and acceptance workflow](0001-first-backtesting-milestone.md)
- [0002 — Bookmark an observation before choosing its replay interval](0002-bookmark-areas-of-interest.md)
- [0003 — Run one strategy across contract rollovers](0003-run-across-contract-rollovers.md)
- [0004 — Build an extensible research framework for advanced traders](0004-build-an-extensible-research-framework.md)
- [0005 — Browse candles immediately and manage detail by interval](0005-browse-candles-as-soon-as-ready.md)
- [0006 — Share strategy evaluation between scans and replay](0006-share-strategy-evaluation-between-scans-and-replay.md)
- [0007 — Load history on demand and choose its source](0007-load-history-and-choose-its-source.md)
