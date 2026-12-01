# TauTick

**A native workspace for traders and developers investigating futures order flow.** Pin a price on a recorded chart to see how much size was waiting there, when it changed, and how much traded there in the same event. Select a history row to pause at that exact event and step forward. [Inspect resting liquidity](docs/workspace.md#inspect-resting-liquidity)

TauTick is an early .NET prototype for Windows and Linux. Today you can:

- **Study a chart.** Open a Databento daily MBO recording or minute CSV, choose an MBO timeframe from one minute to four hours, zoom into Bid × Ask footprints, replay a selected range at exchange speed, and compare anchored bar-based VWAP estimates across independent charts. Your windows, chart settings and local input references restore on restart. [Workspace guide](docs/workspace.md)
- **Replay a recorded interval.** In the standalone Inspector, select a 15-second candle by chart click or UTC time from a local day of CME market-by-order data and choose **Replay this interval**. The chart shows the historical candle for context. Step through events to see the candle’s prices and volume so far in the readout, alongside the size bid or offered at your chosen price. To try it offline, open the included synthetic recording or choose **Generate synthetic data…** to create repeatable days for a date range of your choice. [Replay Inspector](docs/replay-inspector.md)
- **Inspect a recorded event from a terminal.** The offline replay command reports best quotes and resting quantities at completed records. Add `--inspect-cursor` to see the 15-second candle and latest published trade at the same record. [Command and example](docs/replay-workflow.md#offline-replay-command)

The longer-term goal is to turn a chart observation into a repeatable experiment on the same market events. Saved experiments, Entry Trigger and a connection to a live provider are still proposed. For the capabilities and limits of each host, see [platform status](docs/platform-status.md).

## Installation and quick start

Clone the source and enter the checkout:

```sh
git clone https://github.com/TauTick/tautick.git
cd tautick
```

Install a stable **.NET 10.0 SDK, version 10.0.114 or newer in the 10.0 line**, and make sure `dotnet` is on your path. Windows needs a graphical desktop and the included Windows PowerShell. Linux needs Bash, X11 or XWayland and the native libraries listed in the developer guide. [SDK downloads](https://dotnet.microsoft.com/en-us/download/dotnet/10.0) · [Setup and Linux packages](docs/development.md#build-test-and-launch)

**Try replay with the included fixture.** Run the following from the checkout. The Inspector opens paused on a synthetic order book. Enter price **99**, apply it and step twice. The bid there falls from 12 to 7 while the best bid and offer stay at 100 and 101. [Inspector walkthrough](docs/replay-inspector.md#native-checks)

```sh
dotnet run --project src/TauTick.ReplayInspector
```

**Open a chart in the main workspace.** Launch with the command for your platform. It restores locked packages, builds in Debug and opens the desktop application.

Windows PowerShell:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\run.ps1
```

Linux Bash:

```bash
bash ./run.sh
```

Download the public minute CSV outside the checkout. Choose **Open Databento file…** on the first chart and select the CSV. The 960 supplied minutes form 192 five-minute candles. For event replay, open a daily MBO recording, choose **Select range**, click its first and last candles, then choose **Play**. Hover to inspect a candle. Drag the price labels to stretch its height, wheel to zoom around its time, or drag the plot to pan. Choose **Fit** to return to the full overview. [Sample download and verification](docs/sample-data/README.md#download-the-bars-locally)

## Explore the project

| If you want to… | Start here |
| --- | --- |
| See what works today and where it has been checked | [Platform status](docs/platform-status.md) |
| Work with charts or data | [Chart controls](docs/chart-control.md) · [Indicators](docs/indicators.md) · [Databento inputs](src/TauTick.Adapters.Databento/README.md) · [Trade and time-bar semantics](docs/time-bars.md) |
| Understand or contribute to the implementation | [Architecture and diagram](docs/architecture.md) · [Developer guide and verification routes](docs/development.md) · [Shared terminology](GLOSSARY.md) |
| Explore proposed research workflows | [Chart and footprint design](docs/charting-mvp.md) · [Market data engine design](docs/market-data-engine.md) · [Recorded-session experiments](docs/recorded-session-research.md) |

## License

To be determined.

Recorded charts can join a named [replay group](docs/workspace.md#replay-groups)
to share playback, event stepping and UTC seeking while keeping their own timeframe
and viewport. Saved replay positions reopen paused. See the [validation record](docs/workspace-validation.md#replay-groups) for platform limits.
