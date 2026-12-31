# TauTick

**TauTick is an order flow backtesting platform for discretionary futures traders who want to turn the setups they spot into rules they can test.** Find a VWAP touch on the chart, step inside the candle, and replay the orders and trades that shaped the bounce. We’re building TauTick so you and your coding agents can work directly with market-by-order data, draw custom indicators, and write strategies that find the same setup across many sessions.

Live trading is outside TauTick’s scope.

> [!WARNING]
> TauTick is in active development ahead of its first public release. You can replay recorded markets today. Support for running your own strategies across sessions is planned.

## Installation

```powershell
git clone https://github.com/TauTick/tautick.git
cd tautick
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\run.ps1
```

Requires Git and a stable .NET 10 SDK (10.0.114 or later in the 10.0 line). [SDK download](https://dotnet.microsoft.com/en-us/download/dotnet/10.0)

On Linux, run `bash ./run.sh` from the repository root. [Linux requirements](docs/development.md#build-test-and-launch)

Each launch builds Desktop and its dependencies in a fresh Debug directory.
Closing Desktop removes that build by default. Your saved workspaces stay in
your profile. For faster repeated builds, use the [incremental SDK commands](docs/development.md#build-test-and-launch).
See [temporary verification and retention](docs/development.md#temporary-builds) to run tests or keep a build for inspection.

## Quick start

Choose **Menu → Appearance → Light** or **Dark** in any workspace window.
Desktop remembers your choice across workspaces. [Appearance and chart colors](docs/workspace.md#change-appearance)

The walkthrough uses UTC, the default. Choose **Menu → Settings → Time zone…** to [change chart and replay times](docs/workspace.md#display-time-zone) across all windows. The 12:00 UTC candle below appears at 07:00 EST in New York.

In the desktop workspace, follow **Choose instrument… → Data Library… → Import MBO or CSV…**. Under `tests/TauTick.Desktop.Tests/Fixtures` in your checkout, open the synthetic market-by-order (MBO) recording. [replay-price-history.mbo.dbn.zst](tests/TauTick.Desktop.Tests/Fixtures/replay-price-history.mbo.dbn.zst)

1. **Replay a candle.** Select contract **ESZ2023** and timeframe **M1**. Choose **Select range**, click the **12:00 UTC** candle, then press **Play**. [Workspace guide](docs/workspace.md#replay-a-recorded-range)
2. **Inspect a price.** Open the **Inspect price** pin, enter **99**, press Enter and open **Inspect price history**. Select record **5** to see 12 contracts bid there. Dismiss the pin popup and press **Step event** (in **…** on narrow charts) once to see the bid drop to zero at record **6**. [Sample events](docs/workspace-validation.md#tied-closes-executions-and-missing-depth)

Wheel over a candle or footprint to zoom around the pointed time and price. Drag from anywhere in the plot to pan beyond loaded history. Right-click for **Mouse wheel** settings or choose **Fit** to restore the full view. [Chart navigation](docs/workspace.md#navigate-loaded-candles)

Choose **+ → New Tab** for one full-width widget chooser. Select **Chart**, then **+ → New Widget → Chart** to add a second chart on the right. Drag the six dots beside the instrument to [move one chart](docs/workspace.md#dock-a-chart-or-tab), or drop a tab on another tab’s header to tile their layouts. Click **×** on either chart to give the other the full width. Use **Menu → Save workspace…** and **Load workspace…** to switch between complete window arrangements. [Workspace guide](docs/workspace.md#save-and-load-workspaces)

On your own daily Databento MBO recording, use **Indicators…** to add an anchored, bar-based VWAP estimate. Replay a touch or link charts to follow the same event across timeframes. For historical Bid × Ask quantities, right-click the chart, choose **Load footprint detail** and zoom in. For a [multi-day candle chart](docs/workspace.md#browse-several-daily-recordings), select daily MBO files together. The workspace also accepts a single minute CSV. [VWAP](docs/indicators.md) · [Replay groups](docs/workspace.md#replay-groups) · [Sample CSV](docs/sample-data/README.md#download-the-bars-locally)

For a [calendar selection](docs/workspace.md#open-a-chart-by-date), press **Ctrl+O** or click a chart’s symbol. Use **Data Library…** to add a folder of daily MBO recordings. Return to the selector and search by symbol or name. Click one UTC date, drag across dates or Shift+click a second date. Choose the timeframe and **Open chart**. Use **Menu → Data Library…** to [rescan after a download](docs/workspace.md#manage-recording-folders) or [check, clear or rebuild cached chart data](docs/workspace.md#manage-cache).

For a historical investigation, choose **Menu → Research & replay…**. Use recordings from the shared catalog or register the desktop fixtures folder, load a month of one-minute candles and drill into a selection. Save a note or an exact event and open it paused on synchronized charts. [Research walkthrough](docs/research-workspace.md)

## Try a generated market offline

In Desktop, choose **Menu → Data Library… → Synthetic data… → Generate synthetic data…**. Enter **2028-03-30** and seed **314**, then choose **Generate → Choose date…**. Select **M1** and **Open chart**. Try **Indicators…**, right-click **Load footprint detail**, or select the **11:00 UTC** candle and play or step through its events.

You can also save a month or an inclusive range and open any one day directly. Choose **SYN-GEN** by seed and date range in the regular instrument selector. [Recipes, existing files and restart](docs/workspace.md#generate-synthetic-data-offline) · [Headless fixture checks](docs/replay-workflow.md#portable-checks)

## Explore the project

- [Backtesting milestone for the beta release](docs/adr/0001-first-backtesting-milestone.md)
- [Platform status and validation](docs/platform-status.md)
- [Read cached candles and trades from the command line](docs/local-history.md)
- [Offline replay command and examples](docs/replay-workflow.md#offline-replay-command)
- [Architecture](docs/architecture.md) · [Developer guide](docs/development.md) · [Glossary](GLOSSARY.md)
- [Market data engine design](docs/market-data-engine.md) · [Proposed backtesting workflow](docs/recorded-session-research.md)

## License

To be determined.
