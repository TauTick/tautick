# Resolve indicator and strategy dependencies automatically

A trader writing a VWAP bounce strategy can ask for exact session VWAP and a moving average of minute volume. The VWAP calculation knows it needs eligible trades from the session open. The volume average knows how many completed bars it needs. Changing the average from 20 to 30 bars should update the history request without a second change to the strategy.

Use the same rule for built-in and custom code. Each indicator or strategy declares its direct inputs and its own warmup requirements. The [headless engine](../market-data-engine.md#resolving-indicator-and-strategy-dependencies) follows those declarations through other calculations to the market data, resolves compatible sources and prepares the required history. It can reuse identical calculations for consumers at the same replay position with the same inputs and state.

Choose the [default range for a chart indicator](../local-market-data.md#choosing-where-to-draw-an-indicator) from its inputs. Use the entire loaded chart if the chart already supplies them, or the selected trading session if the indicator needs additional market data. A trader can see a moving average across a month of candles and inspect one VWAP touch without requesting a month of trades. Let traders override either default.

Resolve warmup for the chosen range and reuse compatible results where available. A backtest uses its own requested period.

Both custom indicators and strategies can declare [conditional dependencies](../market-data-engine.md#conditional-dependencies) up front. Keep the condition in the indicator or strategy. The engine handles the resulting request like any other required input. For example, a rule can scan closed M1 candles for possible bounces off a bar-based VWAP estimate and request trades only for candidate minutes. A rule that needs every trade to detect the bounce must process that stream throughout.

These declarations let [preflight](0010-check-required-data-before-every-backtest.md) explain why each input may be needed. At each completed event, update active dependencies before their consumers. Each calculation still determines its own readiness and recovery. A strategy waits only for the inputs it requires. An unrelated chart indicator waiting for depth cannot block a rule that uses trades alone.
