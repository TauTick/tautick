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

Follow the [local recording setup](sample-data/README.md#verify-a-local-daily-mbo-recording) for the SDK
and pinned Python dependencies. From the repository root, set `$recording` to the full path of the
October 28, 2026 ESZ6 reference file. Use the Python executable from that setup.

```powershell
& $python -B scripts/verify-candles/verify_candles.py "$recording" ESZ6 2026-10-28
```

The driver checks the compressed SHA-256 before applying the reference assertions for ESZ6 on October
28, 2026. To select the reference file by filename, add `--from-databento-dir` and pass the filename
in place of `"$recording"`. Use `--general` for a data-driven comparison on any suitable daily file.
The driver builds the headless verifier in Release with locked NuGet dependencies and compares its
`MarketDataSession.ReadTimeBars` results in memory. Allow several GB of available memory for the
production session's completed-event history on the reference day.

Python reads the DBN separately. It publishes selected non-snapshot Trades at
the instrument's event boundaries and aggregates by integer exchange nanoseconds.
Source record number breaks timestamp ties. Fill records add no volume. For
empty intervals it derives coverage from completed events and channel gaps
according to the [time-bar contract](time-bars.md#coverage-and-quiet-intervals).
At a mismatch the driver exits nonzero and prints the first differing UTC start,
expected and actual OHLCV in wire units (prices in billionths), and source record
positions. Keep recordings and redirected diagnostics [outside Git](sample-data/README.md).

## Linux comparison on two recording dates

On November 29, 2026, the Bash procedure ran in a fresh clone of
`4b9a75b69c77f20b5339960696c80799a5157953` with the TAU-24 verifier changes applied. The clone used
Ubuntu 24.04.5 x86-64, .NET SDK 10.0.115, Python 3.12.3, `databento==0.91.0` and
`databento-dbn==0.75.0`. `TAUTICK_DATABENTO_DIR` pointed to a directory path containing spaces.
The clone had no local Git recording setting.

```bash
python -B scripts/verify-candles/verify_candles.py --from-databento-dir --general glbx-mdp3-20261028.mbo.dbn.zst ESZ6 2026-10-28
python -B scripts/verify-candles/verify_candles.py --from-databento-dir --general glbx-mdp3-20261102.mbo.dbn.zst ESZ6 2026-11-02
```

Both files' DBN metadata identified `GLBX.MDP3` MBO, mapped ESZ6 to instrument 10252 and requested
midnight UTC through the following midnight. October 28 matched the compressed hash above. November 2
had SHA-256 `bb5255fc79c1a1fb4da6b335940357ebcd9cd13e39f308b00e26becb49588eeb`.

Both comparisons passed through EOF. The independent decoder and TauTick agreed on the first trade
publication, last completed cursor and all 5,760 UTC interval starts and OHLCV values for each file.
These are observed results from the two inputs.

| UTC date | EOF / last completed record | Priced intervals | Known quiet | Unavailable volume | Observed contracts | Mismatches |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| 2026-10-28 | 14,955,606 | 5,499 | 261 | 0 | 1,535,372 | 0 |
| 2026-11-02 | 18,359,954 | 5,506 | 254 | 0 | 1,924,969 | 0 |

The exact reference check also passed on Linux, including the compressed hash and first-publication assertions.

```bash
python -B scripts/verify-candles/verify_candles.py --from-databento-dir glbx-mdp3-20261028.mbo.dbn.zst ESZ6 2026-10-28
```

The PowerShell setup awaits execution on Windows.

## Synthetic regression

Run the regression with the same dependencies.

```powershell
& $python -B -m unittest discover -v -s scripts/verify-candles
```

The checked-in `depth.dbn.zst` fixture produces two priced candles, six contracts
and 5,758 intervals with unavailable volume. The negative test changes the second
candle's volume after the engine returns it. The comparison exits 1 and identifies
12:00:15 UTC on November 14, 2023, expected volume 4, actual 5, and records 7–10.
Further checks reject an interval shifted by one .NET tick (100 ns) and a file ending
with an unfinished event for the selected instrument. Another instrument's closing
record may follow the last complete selected event.
The suite also checks setup and quoting guidance and verifies that both commands
keep local paths and filenames out of their diagnostics. On POSIX it checks that both
decoders open the same file when its path traverses a directory symlink and `..`.

The mismatch and end-of-file cases run the Python driver in the test process and
share one locked Release build. Each replay launches the .NET verifier on its own
input. Privacy checks run the commands in subprocesses and capture both output
streams, including diagnostics from loggers created during import. Include all
verifier builds when timing the suite and record their duration separately for
[suite comparisons](test-suite-validation.md).
