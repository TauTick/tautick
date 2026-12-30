# Agent guidance

## Linear task target

Use this default target for issues authored for this repository when the user does not specify a different target:

- Workspace: **[Mitja Siska](https://linear.app/mitjasiska)**.
- Team: **TauTick** (key: `TAU`).
- Project: **[TauTick](https://linear.app/mitjasiska/project/tautick-dfc1f79ea8d6)**.

Resolve the team by its key and the project by its linked URL when using Linear tools. Set both on new issues. An explicitly selected issue retains its existing team and project unless a move is requested.

## Project direction

- Build a native .NET/Avalonia application for Windows and Linux, with a custom chart control using Avalonia/Skia drawing.
- Keep source adapters and market calculations independent of Avalonia. Chart drawing consumes prepared data; it does not read provider files or reconstruct market state.
- Candles and footprints share the chart viewport and interactions. Changing display detail preserves the underlying bar boundaries and timeframe.
- Agree on the relevant data contract and fixtures before splitting work across components. Keep component tasks within their ownership boundary. For an end-to-end task, trace the participating components and check their integration.

## Documentation

- Test application workflows in their owning app. Use the native gallery for shared visual states. [Where UI belongs](src/TauTick.UI/README.md#where-ui-belongs)
- Before UI work, read the relevant [library instructions](src/TauTick.UI/AGENTS.md) and [guide](src/TauTick.UI/README.md), and [gallery instructions](samples/TauTick.UI.Gallery/AGENTS.md) and [runbook](samples/TauTick.UI.Gallery/README.md).

- Before implementation, read [platform status](docs/platform-status.md), the affected contract and proposal (if any), and use the [glossary](GLOSSARY.md) for shared terms. Follow the [documentation ownership and delivery policy](docs/development.md#documentation-ownership-and-delivery) on every change. Maintain affected references with the work, review the combined outcome and report the docs changed or why none were needed. Propose operating-policy changes to the owner.
- Use the [architecture reference](docs/architecture.md) for current component boundaries and the [chart viewer design](docs/charting-mvp.md) for proposed interactions and performance checks.
- Consult the [recorded-session brief](docs/recorded-session-research.md) when working on the later replay and experiment workflow.
- Use the [platform research guide](docs/platform-research.md) when creating tasks or resolving relevant design questions. Read the applicable sections, and keep task specifications self-contained because the external research repository is private.

## Market data and validation

- Desktop’s [Data Library](docs/workspace.md#generate-synthetic-data-offline) owns generated-day workflows. The [headless replay and verification fixtures](docs/replay-workflow.md#portable-checks) live in [tests/Fixtures](tests/Fixtures).
- Follow the [sample-data guide](docs/sample-data/README.md). Keep downloaded market data, private recordings, archives and credentials outside Git. Commit instructions, source links and clearly identified synthetic fixtures.
- Preserve instrument identity, timestamp meaning and precision, source ordering, and coverage. Distinguish unavailable data from zero values; do not infer footprint detail from OHLCV bars.
- Use the [PR verification guide](docs/pr-verification.md) to choose checks before implementation and revisit them at review. Include results, outstanding checks and `Windows interaction pending` (yes/no with reason) in handoffs and PRs, even when supplying the PR body directly. Never use the owner's active Windows desktop for input, focus changes or capture without explicit permission for that session.
- Validate the behavior affected by a change. Report checks actually run, and distinguish measured performance and native UI validation from estimates or source inspection. Verify Windows and Linux behavior before claiming cross-platform acceptance.
- Keep verification proportional: use focused tests for the affected component; broaden for shared changes or explicit acceptance requirements. Documentation-only edits need link/command checks, not a full build or UI pass. Repeat checks only after relevant changes, failures or unresolved concerns.
- For native Linux UI checks, follow [the developer guide](docs/development.md#native-visual-checks-on-linux). Give each agent its own Xvfb display, D-Bus session and temporary profile. Use AT-SPI targets for ordinary controls and native input plus inspected screenshots for the custom chart. Keep fixtures, captures and disposable automation outside Git.
