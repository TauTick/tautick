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

## Quick start

In the desktop workspace, follow **Choose instrument… → Data Library… → Import MBO or CSV…**. Under `tests/TauTick.Desktop.Tests/Fixtures` in your checkout, open the synthetic market-by-order (MBO) recording. [replay-price-history.mbo.dbn.zst](tests/TauTick.Desktop.Tests/Fixtures/replay-price-history.mbo.dbn.zst)

1. **Replay a candle.** Select contract **ESZ2023** and timeframe **M1**. Choose **Select range**, click the **12:00 UTC** candle, then press **Play**. [Workspace guide](docs/workspace.md#replay-a-recorded-range)
2. **Inspect a price.** Open the **Inspect price** pin, enter **99**, press Enter and open **Inspect price history**. Select record **5** to see 12 contracts bid there. Dismiss the pin popup and press **Step event** (in **…** on narrow charts) once to see the bid drop to zero at record **6**. [Sample events](docs/workspace-validation.md#tied-closes-executions-and-missing-depth)

Choose **+ → New Tab** for one full-width widget chooser. Select **Chart**, then **+ → New Widget → Chart** to add a second chart on the right. Click **×** on either chart to give the other the full width. Use **Menu → Save workspace…** and **Load workspace…** to switch between complete window arrangements. [Workspace guide](docs/workspace.md#save-and-load-workspaces)

On your own daily Databento MBO recording, use **Indicators…** to add an anchored, bar-based VWAP estimate. Replay a touch or link charts to follow the same event across timeframes. For historical Bid × Ask quantities, right-click the chart, choose **Load footprint detail** and zoom in. For a [multi-day candle chart](docs/workspace.md#browse-several-daily-recordings), select daily MBO files together. The workspace also accepts a single minute CSV. [VWAP](docs/indicators.md) · [Replay groups](docs/workspace.md#replay-groups) · [Sample CSV](docs/sample-data/README.md#download-the-bars-locally)

For a [calendar selection](docs/workspace.md#open-a-chart-by-date), press **Ctrl+O** or click a chart’s symbol. Use **Data Library…** to add a folder of daily MBO recordings. Return to the selector and search by symbol or name. Click one UTC date, drag across dates or Shift+click a second date. Choose the timeframe and **Open chart**. Use **Menu → Data Library…** to [rescan after a download](docs/workspace.md#manage-recording-folders) or [check, clear or rebuild cached chart data](docs/workspace.md#manage-cache).

For a historical investigation, choose **Menu → Research & replay…**. Use recordings from the shared catalog or register the desktop fixtures folder, load a month of one-minute candles and drill into a selection. Save a note or an exact event and open it paused on synchronized charts. [Research walkthrough](docs/research-workspace.md)

## Replay Inspector

Replay Inspector is a standalone tool for testing TauTick’s replay engine. Step through a recording one completed market event at a time to check how the engine updates the order book, the latest trade, and the forming candle.

Run it from the repository root. The Inspector opens paused on its own synthetic recording, **SYN**.

```powershell
dotnet run --project src/TauTick.ReplayInspector
```

Enter price **99**, choose **Apply price**, then press **Step event** twice. At record 6, a cancellation reduces the resting bid at 99 from 12 to 7 while the best bid stays at 100. You can check the same record with the offline replay command. [Inspector walkthrough and command](docs/replay-inspector.md#native-checks)

To explore a full day, open a daily MBO recording or generate a synthetic day. Click a 15-second candle or enter a UTC time, then choose **Replay this interval**. [Inspector guide](docs/replay-inspector.md#browse-a-recording)

## Explore the project

- [Backtesting milestone for the beta release](docs/adr/0001-first-backtesting-milestone.md)
- [Platform status and validation](docs/platform-status.md)
- [Read cached candles and trades from the command line](docs/local-history.md)
- [Offline replay command and examples](docs/replay-workflow.md#offline-replay-command)
- [Architecture](docs/architecture.md) · [Developer guide](docs/development.md) · [Glossary](GLOSSARY.md)
- [Market data engine design](docs/market-data-engine.md) · [Proposed backtesting workflow](docs/recorded-session-research.md)

## License

To be determined.
