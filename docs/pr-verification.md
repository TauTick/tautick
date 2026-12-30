# TauTick PR verification

Before implementation, choose checks for each changed behavior and affected host. Plan where they can run and when they are due. At review, revisit the plan against the diff and applicable requirements. See the [developer guide](development.md#plan-whole-project-verification) for commands and fixtures.

## Choose checks by behavior

Combine rows as needed. For documentation alone, check claims, links, commands and formatting.

| What changed? | What to verify | Where |
| --- | --- | --- |
| Calculations, state, bindings or commands | Run focused automated tests and affected integrations. Avalonia.Headless exercises behavior and routed events. Its default drawing backend cannot verify pixels. | Unattended, including Windows builds and tests. |
| Layout, labels or drawing | Render a known fixture with headless Skia. Open the image and inspect clipping and alignment at relevant sizes and scales. Pixel assertions alone leave visual inspection pending. | No desktop needed. [Chart tests](../tests/TauTick.Charting.Tests/ChartRenderingTests.cs) rasterize in memory. Export a copy outside Git to inspect it. |
| Visible UI, dialogs, window management or input | Exercise the affected layout, picker, focus, window transfer or gesture with real keyboard or pointer input. Inspect native captures for visual changes. | Interactive session on each relevant OS, even for automated input. Use native Windows when required by the task or to accept the affected behavior on Windows. |
| Physical display transitions or GPU performance | Drag between physical monitors at the specified scales. For GPU claims, measure the target presentation path and record the workload, GPU, driver and timings. | Matching hardware. Simulated scaling and software redraw times cannot establish these results. |

Use [Where UI belongs](../src/TauTick.UI/README.md#where-ui-belongs) to choose the host. Exercise application commands in their owning app and its tests. For example, check a new workspace menu command in Desktop. For shared visual changes, keep the [shared UI](../src/TauTick.UI/AGENTS.md) tests, affected application integrations and [native gallery](../samples/TauTick.UI.Gallery/README.md#native-inspection-and-session-isolation) input, capture and reload checks. Follow the [isolated Linux procedure](development.md#native-visual-checks-on-linux). Neither Linux captures nor headless passes establish native Windows acceptance. Verify both platforms before claiming cross-platform acceptance.

## Windows access

Prefer an isolated interactive Windows session. A VM or dedicated machine can satisfy a native check if it reproduces the required conditions. Flag any remaining need for the owner's PC and explain why. Batch checks by environment and deadline.

**Never switch to the owner's active desktop automatically.** Get explicit permission for that session before sending input, changing focus (including launching a window) or taking captures. Task or PR approval grants no desktop access. Without suitable access, leave the check pending.

## Handoff and PR

Use the [PR template](../.github/pull_request_template.md) for human and agent-authored PRs, including bodies supplied directly. Keep the same record in the handoff even without a PR.

- Under **Validation**, write `Windows interaction pending: yes` or `Windows interaction pending: no` with a short reason. Use **yes** while any interactive Windows run or recheck remains, even on an isolated machine. Unattended work alone means **no**.
- Group checks by tested revision (SHA or identifiable working snapshot), environment and fixture. Give the command or scenario and mark **passed**, **failed**, **pending** (including blocked or skipped) or **inapplicable**. Include observations, accessible evidence links or reasons. Keep captures and logs outside Git.
- Under **Unresolved review items**, list each outstanding scenario once. Give the fixture, steps, expected result, required environment, verifier, deadline and evidence needed. Reference results by name.
- Update the item, evidence and Windows field after verification. When the change invalidates a result, reopen the check, update the field and retest. Retain applicable results and the history of failures and resolutions.

Honor existing task, review, publication and merge requirements. Every unmet required check stays open and blocks merge, even after review approval. With blockers, publish only as a draft and only when already permitted. If publication is blocked, keep the actionable list in the handoff. Defer only where existing requirements allow it and name the later checkpoint.

## Worked examples

The revisions and results below are fictional.

### Footprint calculation

After a Release build, use the [synthetic footprint](time-bars.md#footprint-for-one-time-bar).

```md
## Validation

Windows interaction pending: no — only volume attribution changed.

- Passed at a1b2c3d on Ubuntu 24.04, Release, synthetic footprint.
  `dotnet test tests/TauTick.MarketData.Tests -c Release --no-build --filter FullyQualifiedName~TimeBarTests`
  Two bought, three sold and one unknown totaled six. The fill added nothing.
- Inapplicable — no drawing or native input changed.
```

### Chart layout

Use the [Cases fixture and native chart host](chart-control.md#reproducible-checks).

```md
## Validation

Windows interaction pending: no — the isolated Windows VM covered resizing.

Revision b2c3d4e, Release, Cases fixture.

- Passed on Ubuntu 24.04 — ChartRenderingTests preserved the 09:33 UTC gap.
- Passed on Ubuntu 24.04 — inspected the 900×500 headless Skia image at 100%.
  Price labels fit the gutter and the gap was empty.
- Passed on Linux Xvfb and in a Windows 11 VM, both at 100%. Pressed F7 then
  F8 and inspected native captures at each size. No labels overlapped or clipped.
```

### Mixed-DPI content tab drag

Suppose the task requires a [workspace transfer](workspace.md#controls-and-acceptance-walkthrough) before publication. Keep this in the handoff while blocked.

```md
## Validation

Windows interaction pending: yes — physical mixed-DPI drag still needed.

- Passed at c3d4e5f on Ubuntu 24.04, Release. WindowWorkspaceTests preserved
  sibling order on insertion.

## Unresolved review items

- [ ] **Required before merge** — Physical drag due before publication.
  Pending access to the owner's PC, the only machine with both monitors.
  The owner or a verifier with explicit permission for this session can
  check c3d4e5f on Windows 11, Release. In Desktop put tabs A, B in one
  window at 100% and C, D in another at 200%. Drag B between C and D.
  Inspect captures for a blue marker at the drop point and final order
  A / C, B, D. Record both observations.
```

After verification, update the Windows line and close the item with evidence. Carry the updated handoff into any authorized PR.

```md
Windows interaction pending: no — the owner verified the physical transfer.

- [x] **Required before merge** — Physical drag passed before publication.
  At c3d4e5f, Windows 11, Release, physical 100% → 200%, the owner dragged
  B between C and D. Inspected captures showed the marker at that boundary,
  then A alone in the first window and C, B, D in the second.
```
