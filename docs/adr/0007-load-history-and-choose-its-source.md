# Let traders load history on demand and choose its source

Adding a folder [catalogs metadata only](../local-market-data.md#registering-a-folder). Tell the trader that TauTick leaves recordings in place and loads selected data on demand. Warn against trying to import the whole archive into a chart. A trader can register years of recordings without waiting for every file to be hashed, decoded or cached.

The trader chooses the instrument, interval and detail to load. Panning or zooming can reveal detail already loaded. It must not start preparing new history. A trader can scroll across a year in seconds, and following every move with a load could exhaust memory. Offer **Load data** where the trader needs more detail. Keep the [overview and replay position](0005-browse-candles-as-soon-as-ready.md) independent of that request.

An [automated strategy run](../local-market-data.md#running-a-strategy-over-five-years-of-mbo) is also an explicit request. It can process five years of market-by-order data in batches without requiring the full period to fit in memory or the shared disk cache.

**Automatic** considers what the trader currently needs across the replay group. Use the simplest compatible source for each series. A trader opening a year of M15 candles can use suitable bars without decoding market-by-order (MBO) recordings. When a linked heatmap needs MBO, [share that recording](../market-data-engine.md#sharing-a-recording-during-replay) with the candle chart if its trades meet the candle definition.

Tell the trader which source TauTick chose and why when the load starts. Let them override **Automatic** for a series. For example, the same provider may supply M1 candles and the MBO records from which TauTick can calculate its own M1 bars. Both are valid choices. Honor an explicit choice and show gaps in its coverage. Silently filling them from the other source would undermine a later quality comparison.

[Warn about expensive loads](../local-market-data.md#load-cost-and-cancellation) without requiring another confirmation. Explain what data the calculation needs and why. The trader can cancel at any point. Keep the application responsive and preserve the requested calculation. Substituting an M1 approximation for trade-based VWAP could change which setups qualify.

Keep the actual inputs identifiable even when TauTick chose them. A trader reviewing a [scan result in replay](0006-share-strategy-evaluation-between-scans-and-replay.md) needs the data that produced it. The [local market data library proposal](../local-market-data.md) describes the workflow and options for storage and retrieval.
