# Check required data before every backtest

A trader testing a VWAP bounce needs to know whether a missed setup means the rule never fired or the recording lacks evidence. Check the required inputs and warmup automatically before every backtest, including reruns. Continue without a prompt when everything is ready. A trader browsing the same interval can still inspect partial history.

Use **Strict** by default. A gap in required data blocks the start or stops a running backtest. A trader can instead choose **Interactive** to pause for a decision, or **Permissive** to continue with the available evidence. Apply the [same policy during preparation and execution](../market-data-engine.md#backtest-preflight-and-missing-data).

For a gap affecting only a [conditional input](0011-resolve-indicator-and-strategy-dependencies.md), warn during preflight and let the run start. Apply the selected policy only if a request needs the missing range, including for warmup. A gap in unused data leaves the result valid.

If the run continues, [each calculation determines when it recovers](../market-data-engine.md#calculation-recovery-after-a-gap). Invalidating the whole session would discard usable results. Resuming every calculation at the next trade could give a false VWAP signal. Affected values stay unavailable until their own requirements are met. A strategy can issue signals again once all its required inputs and calculations are ready.

Record gaps, the effective policy and each override with the [run](../recorded-session-research.md#what-a-saved-experiment-must-retain). If the trader proceeds with missing required evidence, keep the affected intervals visible and mark the result incomplete. A covered minute with no trades is valid evidence of a quiet market.
