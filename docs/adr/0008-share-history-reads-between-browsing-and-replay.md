# Use one history reader for browsing and replay

A trader spots a possible VWAP bounce while browsing a year of candles and asks for the trades in one minute. Later they replay the same minute to see when the setup became visible. Both views should ask for the same contract, interval and detail.

Use [one range interface](../market-data-engine.md#reading-history-in-browsing-and-replay). The engine binds the reader to its context. Browsing includes all corrections in the selected recordings. Replay and strategies see only trades, bars, corrections and coverage published through their last completed event. This lets a study ask the same question in both contexts without having to filter future information itself.

Give each data type dedicated methods on that reader. A trade request takes a time range, a bar request also needs a bar definition and a book request may require reconstruction at a particular event. Separate methods make those differences visible to callers. A generic `GetDataAsync<T>` would leave callers to work out which arguments apply to each type.

Let callers choose a **snapshot** or a **stream**. A snapshot returns the requested history in one result, useful for inspecting how far trades moved beyond VWAP during a single candle. A stream delivers bounded batches so a long scan can release data as it goes. Both preserve the same source, order, coverage and visibility for the same request.

The trader chooses an action. Inspecting the minute leaves the playhead alone. Pressing **Start** for an interactive backtest runs [preflight](0010-check-required-data-before-every-backtest.md) and warmup, then [streams events through the replay session](../market-data-engine.md#starting-an-interactive-backtest) automatically. The trader never needs to choose a delivery method.

An [explicit load request](0007-load-history-and-choose-its-source.md) authorizes automatic preparation from the chosen local inputs. Show progress and allow cancellation. A second confirmation for an uncached minute would make the trader manage the cache. Panning and zooming can reveal loaded detail but never start preparation.
