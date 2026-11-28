# Replay Inspector

From the repository root on Windows or Linux, launch the native inspector with:

```sh
dotnet run --project src/TauTick.ReplayInspector
```

The window opens paused on the first completed event of the invented SYN recording. **Step event** advances to the next completed event for this contract. **Play** advances one event about every 400 ms for inspection. **Pause** lets a step already in progress finish. The status reads **Finishing event** until that cursor is published and stepping becomes available. Enter a decimal price and press Enter or **Apply price** to inspect resting bid and offer quantities at the displayed cursor.

For a local daily GLBX.MDP3 MBO recording, enter its raw symbol if the file maps multiple contracts, then choose **Open recording…** and select the compressed DBN file. The source label, contract ID and observation switch together when the first complete event is ready. **Close session** releases the recording. Use any source button to reopen. Exchange and receive clocks are Unix nanoseconds. The snapshot and receive-time quality indicators come from the closing record. The 15-second candle uses the UTC exchange interval containing that record, includes only published prints and reports its trade coverage. When the closing record has no exchange time, the inspector reports that the candle interval is unavailable. The latest published trade stays visible and can precede the displayed interval.

The inspector opens the engine in cursor inspection mode. At each complete event the engine publishes the latest trade and a 15-second candle. It retains one aggregate per traded interval and the merged trade coverage ranges, so late prints can update their original intervals. Selecting another price reuses the published candle and reads the two resting quantities from the book.

## Native checks

Use the same sequence on Windows and Linux. The [depth fixture](../src/TauTick.ReplayInspector/Fixtures/depth.dbn.zst) and [trades-only fixture](../src/TauTick.ReplayInspector/Fixtures/trades.dbn.zst) are tiny synthetic DBN v3 recordings. They use invented prices, order IDs and symbol mappings, with contract SYN mapped to ID 7.

1. Open **Synthetic replay** and inspect price 99. The snapshot closes at record 4. The best bid is 5 at 100, the best offer is 7 at 101, and the bid at 99 is 12.
2. Step to record 5. The latest print is 2 at 100. At record 6 a cancellation drops the bid at 99 to 7. The best quotes and the forming candle stay the same. Select 98 to see zero resting quantity on both sides.
3. Step to record 9. The trade from record 7 and its fill attribution have now completed. The new candle opens at 101 with volume 3. At record 10 the tied-time print of 1 at 99 lowers the candle low and close to 99 and increases volume to 4.
4. Reopen **Synthetic replay**, play and pause. Check that the cursor, latest trade and candle hold steady while paused. Switch to **Simulated live** during playback. The feed follows incoming batches, disables replay commands and ends at the same record 10 values. Reopen replay and check that its paused snapshot stays at record 4.
5. Open **Trades only**. The first print produces a candle with volume 2 and the selected resting quantities read “unavailable”. Close the session, enter raw symbol SYN and open the local depth fixture through the file chooser. Compare its record 6 with the CLI, then close the window during playback.

```sh
dotnet run --project src/TauTick.Replay -- src/TauTick.ReplayInspector/Fixtures/depth.dbn.zst --symbol SYN --at 6 --price 99
dotnet test tests/TauTick.ReplayInspector.Tests
```

The CLI emits the requested event followed by an end-of-file observation. For native Linux input and chart inspection see the [private display and session setup](development.md#native-visual-checks-on-linux).
