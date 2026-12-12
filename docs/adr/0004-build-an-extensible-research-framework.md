# Build an extensible research framework for advanced traders

TauTick serves discretionary futures traders who want to investigate their own setups and are comfortable writing or adapting some code. The platform supplies the market-data and replay engine. Users can write rules to find setups, build custom indicators, and develop strategies that test entries and exits. The interface should give them enough guidance to try that workflow with a first example.

A setup can be worth studying before the trader has a trading rule. For example, code can find VWAP touches across a month and let the trader [review each match in replay](0006-share-strategy-evaluation-between-scans-and-replay.md). The trader can stop there, use the matches to test an exit, or build a strategy once they understand the pattern. Finding a setup requires no simulated order.

Engine correctness and responsiveness take priority. Traders should be able to [browse candles as soon as they are ready](0005-browse-candles-as-soon-as-ready.md), inspect market-by-order (MBO) data, and work with both together. The beta's performance targets and the datasets used to measure them remain open.
