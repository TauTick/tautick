# Let traders load history on demand and choose its source

The trader chooses the instrument, interval and detail to load. Panning or zooming can reveal detail already loaded. It must not start preparing new history. A trader can scroll across a year in seconds, and following every move with a load could exhaust memory. Offer **Load data** where the trader needs more detail. Keep the [overview and replay position](0005-browse-candles-as-soon-as-ready.md) independent of that request.

By default TauTick chooses an economical source that can answer the request. A trader can open a year of M15 candles without managing daily files, loading M1 or importing a year of market-by-order (MBO) history when suitable candles exist.

The trader can inspect where a series came from and override **Automatic**. For example, the same provider may supply M1 candles and the MBO records from which TauTick can calculate its own M1 bars. Both are valid choices. Honor an explicit choice and show gaps in its coverage. Silently filling them from the other source would undermine a later quality comparison.

Keep the actual inputs identifiable even when TauTick chose them. A trader reviewing a [scan result in replay](0006-share-strategy-evaluation-between-scans-and-replay.md) needs the data that produced it. The [local market data library proposal](../local-market-data.md) describes the workflow and options for storage and retrieval.
