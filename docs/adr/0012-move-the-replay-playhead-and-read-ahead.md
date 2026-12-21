# Move the replay playhead directly and read ahead

In manual backtesting the trader chooses where to move the playhead. The same controls work for a VWAP touch, a price reversal or a change in resting liquidity. Keep setup-specific commands such as “next VWAP touch” out of the replay controls. The planned [setup rules and scans](0004-build-an-extensible-research-framework.md) will let traders find matches automatically.

Let the trader drag the playhead backward or forward, even beyond the visible chart, within the selected replay interval. Preview the target time while dragging. Passing over a time should never trigger a load or reconstruct the book for that position.

Once the trader confirms a destination, seek there once for the replay group. If the destination needs preparation, show a loading indicator and keep the last consistent market state until the linked charts can move together. Restore the same market state and calculations that uninterrupted replay would have produced there.

[Explain expensive preparation and keep it cancelable](../local-market-data.md#load-cost-and-cancellation).

Use [automatic read-ahead](../market-data-engine.md#read-ahead-and-seeking) during playback. Adapt the buffer to playback speed and available memory. Let the trader override its size within the shared memory budget. Reading ahead stays within the requested interval and inputs. It never advances the playhead or reveals future events to the replay charts, indicators or strategies.

For later replay work, extend the existing [Step event](../workspace.md#replay-groups) with **Next trade** and **Next candle**. Process the required events in between and publish only at completed event boundaries. These additional controls can wait until after the [first historical lookup](../local-storage-evaluation.md#smallest-implementation-step).

Whether releasing the playhead or pressing **Start** confirms the destination remains open, along with the [playhead design](../charting-mvp.md#replay-navigation) and maximum interactive speed.

## Open question about replay checkpoints

The original plan called for periodic checkpoints with an adjustable interval to speed up repeated seeks. Even during requested work, saving copies of the book or study state costs time and memory on sessions the trader may never revisit.

The [proposed first test](../market-data-engine.md#automatic-replay-checkpoints) uses cached market data and the active calculations without adding periodic saves. Measure where traders actually wait before deciding whether to add checkpoints or persist them across restarts. If introduced, create them only while processing requested data and its required warmup.
