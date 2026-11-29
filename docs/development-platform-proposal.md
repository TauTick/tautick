# Windows release and Aquila development proposal

Status: intention under discussion, 2026-11-29. The proposed direction is to support Windows for the first release, use the Linux Aquila VPS for most implementation and review, and defer a supported Linux release. This records the intended workflow and the changes needed to adopt it; it does not replace the current [agent guidance](../AGENTS.md) or [development procedures](development.md).

## Intended outcome

Repeated native checks on the owner's Windows workstation interrupt other work. Repeating full Windows and Linux walkthroughs during implementation and review also consumes time before the product's first workflow is stable.

Aquila would handle focused automated tests and native visual checks in isolated virtual desktops. Windows would remain the release acceptance platform. Linux compatibility would be maintained sufficiently for that development environment, while Linux distribution coverage, packaging and broader desktop acceptance would wait for a later milestone. A Linux defect that blocks the Aquila workflow could still justify a bounded fix.

Automated input on the owner's active Windows desktop would require explicit authorization for that session. Routine implementation or review would not imply desktop access. Required Windows interaction would use a dedicated Windows test machine or VM with an interactive session, or a batch of checks explicitly arranged with the owner.

## Existing code to retain

No production-code refactor is needed to begin this approach:

- [The shared target framework](../Directory.Build.props) is portable `net10.0`. [Desktop](../src/TauTick.Desktop/Program.cs) and [Replay Inspector](../src/TauTick.ReplayInspector/Program.cs) already select the native Avalonia platform at startup. Keep Avalonia/Skia and the current [component boundaries](architecture.md#current-ownership).
- [UI tests](../tests/TauTick.UI.Tests/PresentationTests.cs) and [desktop tests](../tests/TauTick.Desktop.Tests/TestAppBuilder.cs) use Avalonia.Headless for behavior. Their default drawing backend does not establish pixel correctness. [Chart tests](../tests/TauTick.Charting.Tests/TestAppBuilder.cs) and [Inspector window tests](../tests/TauTick.ReplayInspector.Tests/InspectorWindowTests.cs) already enable Skia drawing in headless mode.
- The [native gallery](../samples/TauTick.UI.Gallery/README.md) uses production controls, synthetic scenes and markup reload. The [Linux procedure](development.md#native-visual-checks-on-linux) provides private Xvfb displays, D-Bus sessions and profiles. Its tools and the [inspection helper](../samples/TauTick.UI.Gallery/tools/inspect-linux.py) can support remote visual work without controlling the owner's desktop.
- Keep existing platform-specific handling: [Linux window dragging](../src/TauTick.UI/WindowDragRegion.cs), [Windows system-menu and window restoration behavior](../src/TauTick.UI/WindowHeader.axaml.cs), and [Unix temporary-file permissions](../src/TauTick.Desktop/CsvInputReference.cs). Their existence does not require expanding Linux release support or introducing a new platform abstraction.

Keep the Linux launchers and fixtures. Changing the framework to a Windows-only target or deleting working Linux behavior would undermine the proposed development environment. Market-data contracts, calculations, chart boundaries and saved formats would remain unchanged.

## Proposed verification scope

Each task would state its verification scope before implementation and review, including any separate Windows acceptance work.

| Changed behavior | Normal work on Aquila | Windows obligation |
| --- | --- | --- |
| Documentation | Check affected claims, links and commands. | No native pass. |
| Market processing, adapters, studies or state logic | Focused component and integration tests; use the affected host's tests when wiring changes. | No routine desktop interaction unless the change affects OS behavior. |
| Shared controls, chart layout or interaction | Focused headless tests, existing raster checks, and affected native scenarios under Xvfb with inspected captures. | Consolidated acceptance of the affected feature on Windows at a named checkpoint. |
| Window chrome, native dialogs, OS integration, monitor/DPI behavior or rendering performance | Implement and run checks applicable on Linux. | Targeted Windows evidence before the affected Windows behavior is accepted. Physical-monitor and GPU claims require suitable hardware checks. |

Linux native checks exercise the shared implementation and Linux backend. They do not prove Windows input, window management, dialogs, physical DPI or GPU presentation performance. A headless test likewise does not establish native behavior.

Windows build and automated test checks can run without desktop input. Native Windows scenarios would be collected by feature and rerun after relevant changes, failures or unresolved concerns. For each pending scenario, the handoff would name the behavior, required environment and completion checkpoint. Missing Windows access would leave required acceptance pending; it would not turn an unverified scenario into a pass. A task explicitly requiring Windows evidence would remain incomplete until that evidence exists. Product acceptance would not be claimed from a Linux-only pass.

## Review independence

Reviewers would independently inspect the change and run useful focused checks within the task's stated scope. A fresh review would not automatically require repeating every platform walkthrough.

The installed `execute-task` review contract inspected for this proposal excludes implementation reports and claimed test results from fresh reviewer briefs. Environment constraints, desktop-access limits and required verification belong in the specification supplied to every reviewer. The coordinator can consolidate applicable results for delivery, while reviewers establish their own evidence. Sharing implementer reports with those reviewers would require a separate change to that external workflow; this proposal does not assume it is allowed.

## Minimal adoption changes

1. **Align the operating documents after the direction is agreed.** Update [root guidance](../AGENTS.md), [UI guidance](../src/TauTick.UI/AGENTS.md), [gallery guidance](../samples/TauTick.UI.Gallery/AGENTS.md), the [developer guide](development.md) and [gallery runbook](../samples/TauTick.UI.Gallery/README.md). Define the default development host, desktop-access boundary, review scope and Windows acceptance checkpoints. Reconcile [platform status](platform-status.md), the [README](../README.md), [architecture platform description](architecture.md#reading-the-diagram) and [chart proposal](charting-mvp.md) so a Linux development host is not presented as an accepted Linux product release. Preserve historical validation records.
2. **Try one bounded task on Aquila using existing tools.** Verify its prerequisites, focused tests, isolated native gallery where relevant, and delivery of captures/logs outside Git. Record the actual environment and remaining Windows scenarios. No Aquila provisioning or successful pilot is established by this proposal.
3. **Add small tooling only if the pilot identifies repeated friction.** A reusable isolated-session launcher could handle profiles, readiness, captures and cleanup. Add focused rendered UI regression coverage when an actual gap warrants it; retain lightweight behavioral tests. A new test framework, broad screenshot suite or production service layer is not a prerequisite.

## Choices still to settle

- Which feature checkpoint completes deferred Windows UI acceptance, and which OS-sensitive changes require it before merge? Explicit task requirements continue to govern until a replacement policy is adopted.
- Which isolated Windows environment is available? If none is available, agree on bounded desktop sessions rather than assuming access to the owner's workstation.
- What Linux version and toolchain actually run on Aquila? Select one reproducible development baseline before considering wider Linux product support.

The first implementation step would therefore be an agreed documentation and task-specification change. Production changes would follow only from a demonstrated obstacle in the Aquila pilot or a particular feature's Windows requirements.
