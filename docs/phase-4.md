# Phase 4 — Desktop interface evidence

Implemented on 2026-12-01; the full manual exit gate remains pending.

## Delivered behavior

The WPF composition root wires the existing coordinator and Windows adapters into four dark MVVM pages. Profile CRUD, icon/accent editing, exact-path application rules, launch arguments, working directories, existing power plans and supported priorities are editable. Running/installed discovery and a native executable/shortcut picker feed the same validation boundary. Saved changes do not mutate an active snapshot; active deletion is blocked. Saving does not activate anything.

Activate/Deactivate expose warnings and pending restoration. Closing the window currently performs bounded exit cleanup; tray behavior belongs to Phase 5. Settings exposes the initially enabled closing veto, default-profile selection and configuration recovery instructions. Enabling the veto takes effect immediately; disabling it requires a successful save. Startup activation remains unimplemented.

Activity is limited to 1,000 visible entries and two rotating files totaling at most 5 MiB. Arguments are omitted. File access, discovery and native operations run off the UI thread; awaited continuations update observable state. No additional package dependencies were introduced.

## Priority decision and adapter hardening

The maintainer requested removing High on 2026-12-01. AboveNormal is now the maximum. High was removed from the model and native mappings, preventing editor selection, JSON persistence and native writes. The shared validator rejects the former numeric value as well. Native High/Realtime originals are unsupported reads, so priority mutation is skipped rather than creating an unrestorable baseline. Existing High JSON is preserved for explicit repair, not silently rewritten.

This follows [Microsoft's guidance](https://learn.microsoft.com/en-us/windows/win32/procthread/scheduling-priorities) to reserve High for time-critical work. One-process exclusivity would not bound how long that process could monopolize scheduling.

Running-picker inspection also exposed Windows components. The adapter now conservatively excludes Windows-directory executables from discovery, launching and managed process eligibility. This includes system utilities such as the Windows copy of Notepad. It supplements same-user/session, critical-process, exact-path and PID/creation-time checks.

## Automated evidence

- Local SDK: pinned .NET 10.0.404. Build succeeded with zero warnings and zero errors.
- `dotnet test SetupSwitch.sln --no-build`: 121 passed, zero failed/skipped after the picker follow-up. Default tests use fake OS adapters and test-owned files.
- Opted-in disposable-helper suite using `tests/integration.runsettings`: 10 passed, zero failed/skipped. No real power-plan switch, startup or hotkey changes were performed.
- New desktop tests cover invalid edits, failed persistence, immutable active edits, duplication/deletion/default semantics, all three discovery boundaries, corrupt-file read-only recovery, immediate closing veto, argument-free/deduplicated activity and log rotation. Follow-up regressions prove picker isolation from background commands, cancellation/navigation rejecting late enumeration results, and declined discard/delete/reload preserving unsaved edits.
- Priority regressions reject High/numeric High JSON, reject the former value before native access, preserve the current profile on invalid activation, and verify exactly four selectable priority values plus Leave unchanged. Existing transition/restoration tests now use supported priorities.
- Windows adapter regressions cover system-target rejection and absence of launch/priority/close effects.

## Desktop smoke observations

The real WPF window was inspected without activating profiles or changing host settings. Overview and new-profile layouts, icon/power dropdown rendering, running discovery, installed discovery, native file-picker open/cancel, Settings and empty Activity were checked. Alt+P, Alt+A and Alt+S navigate to their respective pages; visible button focus was observed. Installed discovery remains best effort, and executable availability alone does not guarantee a successful direct launch.

Screenshots from the initial layout pass: [Overview](screenshots/phase-4-overview.png), [Profiles](screenshots/phase-4-profiles.png). Subsequent fixes improve dropdown arrow contrast and make the application picker opaque. Screenshots are visual evidence, not proof of native activation/restoration.

Follow-up keyboard check (2026-12-01): opening Running places the caret in Search. Shift+Tab reaches Cancel; another Shift+Tab wraps to the candidate list inside the overlay. Escape closes the picker, preserves the untouched draft and returns focus to Running. Background editing, selection, activation and reload commands are disabled while the picker is open. Cancelling or navigating away clears the candidates and rejects late results even when platform enumeration finishes after cancellation. No profile was saved or activated during this check; normal close completed.

## Pending checks and limitations

- Full manual create/save/restart/edit/duplicate/delete and corrupt-file recovery flows, including cancel/discard branches.
- Complete keyboard-only traversal across all editor/settings controls, narrow-window and DPI checks; the standard Windows title bar follows OS appearance. Picker focus, reverse-tab containment and Escape are verified above.
- UI activation/partial-failure/deactivation with disposable targets and explicit local power opt-in. Fake view-model tests do not establish this manual gate.
- Real save dialogs, tray/hotkeys/startup (Phase 5), import/export (Phase 6), clean-checkout CI and resource measurements.

Reviewed against AC-01, AC-12, AC-18 and UI portions of AC-20. These acceptance rows remain pending until the manual/native portions above are verified. No crash-restoration or performance claim is made.
