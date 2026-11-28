# October 28 ESZ6 candle verification

**PASS.** On Windows, both readers reached EOF at record 14,955,606 of the
October 28, 2026 GLBX.MDP3 MBO recording. The production session matched the
independent Python decoder on candle presence, all four prices and volume at
every 15-second UTC interval start.

| Measurement | Result |
| --- | ---: |
| Raw symbol / instrument ID | ESZ6 / 10252 |
| Intervals checked | 5,760 |
| Priced candles matched | 5,499 |
| Known quiet intervals (absent prices, zero volume) | 261 |
| Empty intervals with unavailable volume | 0 |
| Total observed volume | 1,535,372 contracts |
| Differing intervals | 0 |

At completed cursor 9,415, the session had neither a latest trade nor a priced
candle for 00:00:00 UTC. The Python decoder found the first Trade at record 9,416,
three contracts at 7760.75. One engine step advanced to 9,422, where the latest
trade referred to 9,416 and the candle had OHLC 7760.75 and volume 3.

The engine revision was `fc1867e0423b46e1371ed028772a59305f7c94bb`.
The run used Windows 11 Pro, .NET SDK 10.0.302, Python 3.12.10,
`databento==0.91.0` and `databento-dbn==0.75.0`. The compressed input
`glbx-mdp3-20261028.mbo.dbn.zst` had SHA-256
`83fbaa55f35cba1290552b413c68b7bd1569a20909d4e2f2d0a93646f2e27b79`.

## Reproduce on Windows

From the repository root, use the [.NET SDK specified by the project](../README.md#installation-and-quick-start)
and Python 3.12. Install the measured decoder versions once.

```powershell
py -3.12 -m pip install "databento==0.91.0" "databento-dbn==0.75.0"
```

Set `$recording` to the full path of the local compressed file and run the measured command.

```powershell
py -3.12 -B scripts/verify-candles/verify_candles.py "$recording" ESZ6 2026-10-28
```

The same command accepts another daily recording, its raw symbol and UTC date.
The driver checks the compressed hash for this reference symbol and date. It builds
the headless verifier in Release with locked NuGet dependencies and compares its
`MarketDataSession.ReadTimeBars` results in memory. Allow several GB of available
memory for the production session's completed-event history on the reference day.

Python reads the DBN separately. It publishes selected non-snapshot Trades at
the instrument's event boundaries and aggregates by integer exchange nanoseconds.
Source record number breaks timestamp ties. Fill records add no volume. For
empty intervals it derives coverage from completed events and channel gaps
according to the [time-bar contract](time-bars.md#coverage-and-quiet-intervals).
At a mismatch the driver exits nonzero and prints the first differing UTC start,
expected and actual OHLCV in wire units (prices in billionths), and source record
positions. Keep recordings and redirected diagnostics [outside Git](sample-data/README.md).

## Synthetic regression

Run the regression with the same dependencies.

```powershell
py -3.12 -B -m unittest discover -v -s scripts/verify-candles
```

The checked-in `depth.dbn.zst` fixture produces two priced candles, six contracts
and 5,758 intervals with unavailable volume. The negative test changes the second
candle's volume after the engine returns it. The comparison exits 1 and identifies
12:00:15 UTC on November 14, 2023, expected volume 4, actual 5, and records 7–10.
Further checks reject an interval shifted by one .NET tick (100 ns) and a file ending
with an unfinished event for the selected instrument. Another instrument's closing
record may follow the last complete selected event.
