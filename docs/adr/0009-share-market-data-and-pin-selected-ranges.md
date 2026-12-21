# Share cached market data and let traders pin selected ranges

When two charts inspect the same trades, prepare them once. Charts, studies, replay and backtests share compatible immutable data on disk and in memory. If the second request arrives [while the first is loading](../local-market-data.md#sharing-a-load-in-progress), both wait for the same work. Closing one chart releases only its request. Cancel the underlying load when the last consumer leaves.

An M1 chart and a liquidity heatmap can [replay the same recording](../market-data-engine.md#sharing-a-recording-during-replay). Sharing the recording saves a second read and decode while each view keeps its own calculation and coverage.

Set a **100 GB** hard limit on the shared disk cache by default. Traders can raise or lower it. At the [measured ES activity level](../local-storage-evaluation.md#storage-eviction-and-the-ssd-budget), three years of executions for one comparable stream would take about 41 GB. A 100 GB budget leaves more room than 50 GB for other instruments and quick revisits. Original recordings stay outside this limit.

When an interactive chart requests one minute and finding it requires decoding a whole daily recording, cache that contract's executions for the day if space permits. Keep only the requested detail loaded for browsing. Set the memory budget for market data automatically and let the trader override it.

[Automated backtests](../local-market-data.md#disk-cache-during-automated-backtests) reuse compatible cached data and stream uncached inputs without adding new market data to the disk cache by default. This protects the trader's working history during a long scan. Traders expecting to repeat a run can enable caching for that run within the same limits.

[Verify the file header and index on open](../local-market-data.md#checking-the-binary-cache) and each block as it is read. This keeps a one-minute lookup from scanning the whole day. Damage in other blocks can go unnoticed until they are read or the trader runs **Check integrity**.

If the original recording is unavailable, [keep valid cached data accessible](../local-market-data.md#when-to-verify-a-recording) for its previously verified revision. Notify the trader that the original is unavailable and identify which recording to reconnect for uncached detail or fresh verification.

If a cached file is damaged, [repair it automatically](../local-market-data.md#repairing-a-damaged-cache-entry) from the same verified recording revision. Share one repair attempt across waiting charts and notify the trader of progress and the outcome. If repair fails, explain why and stop retrying that load.

Let the trader pin a time range for a specific source, contract and type of data. For candles, include the timeframe. Pinning a month of M1 bars protects those bars from automatic disk eviction across restarts. The trader can still unload them from RAM and choose a different period for trades or depth. A single pin for every kind of detail could consume the budget on data the trader rarely uses.

Show [what is available, cached, pinned and loaded](../local-market-data.md#from-a-year-of-candles-to-one-minute-of-trades) so traders can make these choices across charts. [Cache limits and memory management](../local-market-data.md#what-a-load-reads-and-retains)
