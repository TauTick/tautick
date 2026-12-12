# Release a beta after the first backtesting milestone

The first milestone is intentionally broad because a beta release follows it. The owner is the first user and needs to be able to take a setup spotted on a chart, turn it into code, and inspect how that code behaves across recorded sessions.

The milestone is complete when the trader can:

1. Scan a day or month of recorded activity, [bookmark areas of interest](0002-bookmark-areas-of-interest.md), and revisit them to replay and inspect the order flow.
2. Add a custom indicator, write a custom strategy, and replay the saved interval to see whether and when the strategy triggers.
3. [Run code across the entire selected dataset](0003-run-across-contract-rollovers.md) and open each match on the chart. A [setup rule](0004-build-an-extensible-research-framework.md) can find examples for review before the trader has defined an entry or exit.
4. Trade a recorded session by hand. While watching replay, the trader can quickly submit a simulated market or limit order and see where and when it fills on the chart. Custom strategies can also submit simulated orders.

The beta requires simulated fills. The rules for matching orders and modeling slippage remain open. [Platform status](../platform-status.md) tracks which parts of the beta workflow are available today.
