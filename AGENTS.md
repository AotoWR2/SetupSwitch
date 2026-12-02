# SetupSwitch contributor and coding-agent instructions

## Purpose and source of truth

Build the Windows utility defined by [SPEC.md](SPEC.md), one bounded milestone from [ROADMAP.md](ROADMAP.md) at a time. SPEC defines product behavior; this file defines implementation discipline; ROADMAP defines sequencing and completion evidence. Read all three before changing code. Later explicit maintainer decisions take precedence; update the affected documents together when requirements change.

These documents do not authorize starting implementation by themselves. Begin only when the maintainer requests a phase or task. Do not mark planned functionality as implemented or claim tests have run without evidence.

## Pragmatic architecture

Use this layout without creating extra production layers:

```text
src/
  SetupSwitch.App/       # WPF views, view models, themes, assets, composition
  SetupSwitch.Core/      # Models, validation, coordinator, platform interfaces
  SetupSwitch.Windows/   # Power, processes, applications, hotkeys, startup
tests/
  SetupSwitch.Tests/     # xUnit unit tests and separated Windows integration tests
docs/
.github/workflows/
SetupSwitch.sln
README.md
SPEC.md
AGENTS.md
ROADMAP.md
LICENSE
```

Dependency direction: App → Core and Windows; Windows → Core; Core must not reference WPF or concrete Windows APIs. Core owns sequencing and restoration bookkeeping. Windows owns OS calls and handle lifetime. App owns presentation and wires dependencies in one composition root. Keep JSON persistence in a small concrete service; do not create a repository framework.

Use MVVM with thin view code. A modest MVVM helper package is acceptable if justified. Prefer simple classes and constructor injection; add interfaces at external/test boundaries, not for every class. No microservices, event bus, CQRS, generic workflow engine, plugin system, service locator or speculative abstraction. A single coordinator plus small focused services is sufficient.

## Coding practices

- C#, WPF, System.Text.Json and xUnit are defaults. Select and pin the supported SDK/package versions in Phase 1 and record why. Do not silently upgrade major versions mid-feature.
- Enable nullable reference types. Use clear names, small cohesive methods, async/cancellation where operations can block, and safe disposal for processes/native handles.
- Keep process enumeration, file access and OS waits off the UI thread. Marshal observable UI state updates to the dispatcher. Avoid `async void` except UI event handlers and avoid fire-and-forget work without observed failures.
- Represent operation outcomes explicitly, including skipped and partial outcomes. Catch expected platform errors near their boundary; do not swallow exceptions or replace all results with a boolean.
- Serialize transitions. Stop and drain monitoring before restoring; reject stale generations. Make shutdown bounded and dispose tray/hotkey/monitor resources.
- Use one immutable active profile snapshot. Saving editor changes does not mutate a running transition. Keep restoration state separate from stored profile definitions.
- Use structured native APIs where practical. Do not construct shell commands from profile data. If a native command is unavoidable, document and test fixed executable selection, argument separation, exit-code handling and cancellation.
- Keep new dependencies few, supported and license-compatible with MIT. Explain each nontrivial dependency in the change description.

## Non-negotiable safety invariants

1. Never force-close or kill an application, terminate process trees, dismiss save dialogs or simulate user confirmation. Graceful close refusal is a supported result.
2. Respect both closing toggles and exact executable targeting. Profile exit alone never closes launched applications. Repeated scanning never replays launch/close actions.
3. Never set High or Realtime priority. AboveNormal is the maximum; skip priority mutation when the original priority is unsupported. Run without elevation, privileged tasks, services or access bypasses. Skip inaccessible/ambiguous targets.
4. Track process identity by PID plus creation time, verified on the handle used for the operation. Never restore by PID alone or broad process name.
5. Read the original priority before changing it. Preserve it until restoration succeeds or the identity exits. Never replace an unresolved baseline with a value SetupSwitch applied.
6. Preserve the power baseline from before first activation across switches/reactivations. No baseline read means no power mutation. Never fabricate a replacement for a deleted plan.
7. Do not claim transactional rollback for launching/closing applications. Log partial failure and continue only independent safe work.
8. Importing JSON must never execute applications, change power/priority, assign startup/default settings or register imported hotkeys. Preview and confirm before atomic persistence.
9. Persistent configuration contains no runtime restoration snapshots or reusable PID instructions. v0.1 does not promise restoration after crashes.
10. Do not change the host's real power, priority, startup or hotkey state as part of ordinary tests/builds. OS-changing tests must be explicitly opted in and use safe fixtures with cleanup.

## Validation and persistence

Implement the SPEC contract centrally so UI, import and storage share validation and bounds. Reject ambiguous duplicate fields/rules and unsupported versions. Treat imported paths and arguments as untrusted data; validate syntax and show machine-specific warnings. Do not invoke a shell or infer a target from a display name.

Use atomic file replacement and preserve the last valid configuration when writes fail. Preserve corrupt files for diagnosis. Avoid secrets and full command-line arguments in logs; cap retention and rate-limit repeated denials. Prefer built-in icon identifiers and a fixed schema over arbitrary serialized object graphs.

## Test expectations

Write behavior-focused tests for risky boundaries, not tests that merely mirror private implementation methods. Use fake power/process/launcher/clock adapters to prove call ordering and absence of forbidden effects. No real delays in timeout unit tests.

Required regression coverage includes:

- Initial activation, A → B → C, same-profile activation, deactivation, explicit exit and invalid incoming profiles.
- Original priority retention; failed restores followed by new rules; exited/reused PIDs; access-denied and unreadable creation times; stale monitor callbacks and process exit races.
- Power capture failure, Leave unchanged, unavailable destination and deleted baseline, external changes, pending restoration across a new activation.
- Both closing toggles, timeout/refusal/save-dialog behavior, exact matching, duplicate-launch prevention, literal launch arguments and no continuous launch/close replay.
- Cancellation/transition overlap, repeat hotkeys, registration conflict/edit rollback, startup default validation and second-instance paths.
- Import bounds/schema/enums/duplicate properties, cancelled preview, zero import side effects, ID remapping/hotkey clearing, round-trip semantics and write failure/corrupt recovery.

Separate deterministic unit tests from Windows integration tests using categories/traits. Integration fixtures may touch only disposable helper processes and explicitly test-owned data. Always clean up in `finally` and document when OS termination can prevent cleanup. Power-plan/startup mutation is excluded from default CI and requires explicit local opt-in. Manually verify desktop-only behavior on Windows 11 using the ROADMAP release checklist.

## Working and completion discipline

Keep changes focused on the requested phase. Do not add deferred features, reorganize unrelated code, regenerate unrelated assets or introduce speculative extensibility. Preserve user changes. If a genuine requirement conflict blocks safe work, explain the concrete conflict; routine implementation choices should be resolved using SPEC and documented judgment.

Before completing a code task:

1. Review the diff against the relevant SPEC acceptance IDs and safety invariants.
2. Build the solution and run relevant deterministic tests; run the full suite before a phase is marked complete.
3. Run applicable opted-in/manual checks or explicitly record them as pending. Do not present mocks as proof of Windows integration.
4. Check for resource leaks, UI blocking, unbounded logs and misleading success messages where relevant.
5. Update ROADMAP checkboxes and evidence only for completed work. Explain changes, validation actually performed and remaining limitations.

Expected commands after Phase 1 creates the solution are `dotnet restore SetupSwitch.sln`, `dotnet build SetupSwitch.sln --no-restore` and `dotnet test SetupSwitch.sln --no-build` on Windows. Establish test filtering so these commands never run opt-in OS-changing tests. Pin the SDK in `global.json`; make CI use the same SDK. If commands cannot run, report that rather than claiming success.

Do not publish releases, push commits or modify external services unless requested. Keep README instructions reproducible, describe crash-restoration and matching limitations honestly, and never advertise unmeasured performance or electricity savings.
