# Phase 5 — Tray and single-instance slice

Status: Implementation in place with local verification on 2026-12-02. Real hotkey/login/logout/manual checks and the phase exit gate remain pending.

## Implemented

- Window close hides to the notification area without discarding editor changes or stopping the coordinator. Explicit Exit in the window or tray runs the existing bounded restoration path, then disposes the tray icon/menu. If tray creation fails, closing exits rather than hiding an unreachable window.
- Tray actions: Open, activate a saved profile, Deactivate and Exit. The menu shows the current active name/status and refreshes available profiles when opened. Activation uses the shared coordinator and preserves unsaved editor changes; missing profile IDs and busy/picker states cannot trigger activation.
- A named mutex and auto-reset event enforce a primary instance in the current Windows user/session. .NET 10 NamedWaitHandleOptions restrict both objects to that scope. Only the primary constructs the coordinator/window. Interactive second launches signal Open and exit; duplicate `--startup` invocations exit silently. Signals never carry profile IDs or request activation.
- Ownership is released on the same UI thread that acquired the mutex. The event listener marshals window opening to the dispatcher; shutdown suppresses queued callbacks and unregisters the listener. Abandoned mutex ownership can be acquired on a later launch without replaying runtime restoration data.

The App now uses the built-in Windows Forms NotifyIcon inside WPF. This requires UseWindowsForms, but adds no NuGet dependency or production architectural layer. The standard application icon is used for this slice.

## Evidence

- Pinned .NET SDK 10.0.404: restore succeeded; build succeeded with zero warnings/errors.
- Default deterministic suite: 122 passed, zero failed/skipped. Added regression coverage proves tray activation uses the saved snapshot without discarding or selecting over an unsaved draft, and rejects missing or temporarily unavailable targets.
- Explicitly opted-in Windows integration suite: 11 passed, zero failed/skipped. The added synchronization test uses unique test-owned names and a separate thread. It verifies primary ownership, no signal from duplicate startup, retained interactive notification before the listener starts, and reacquisition after disposal. Existing native helper tests remain isolated from real power switching, startup and hotkey registration.
- Desktop smoke checks from 2026-12-01: normal close removed the visible window while its process remained; an interactive relaunch reopened the same window and process; a duplicate `--startup` launch left that instance hidden and did not add another process.
- Resumed desktop check on 2026-12-02: the inactive preview opened normally, explicit Exit through Alt+X completed, and process enumeration confirmed no SetupSwitch preview process remained. No profile was activated and no real power/priority/startup/hotkey settings were changed.

The first restore attempt was interrupted by an approval-review usage-limit error. It was rerun successfully on 2026-12-02; the interruption is not outstanding.

## Remaining work

- Run the opted-in native hotkey fixture and manually verify external conflicts, held-key behavior, hidden-window activation and exit release. The implementation and deterministic checks below do not prove these native behaviors.
- Real startup enable/disable, moved-installation repair and Windows login/minimized-tray verification. The implemented behavior is covered by fakes below, not by an actual login test.
- Manual verification of best-effort logout/shutdown handling. Implementation and focused tests are recorded below.
- Full tray menu interaction with disposable active targets, restoration failures and unsaved editor prompts; Explorer restart and taskbar placement checks. Existing coordinator tests do not establish native tray activation or active desktop cleanup.
- Complete Phase 4's recorded manual checks and the cross-phase acceptance matrix. No release or performance claim is made.

## Global hotkey follow-up — 2026-12-02

The profile editor now accepts an optional shortcut and displays registration status. Loading valid profiles registers their shortcuts; conflicts are reported individually without disabling unrelated bindings. Recovery-mode profiles are never registered. Tray and hotkeys activate the same saved profile definitions through the serialized coordinator and preserve unsaved editor changes.

Replacement reserves the new Windows registration while retaining the old binding. Only successful atomic persistence commits the replacement; registration refusal or failed/cancelled persistence retains the old binding. Clearing/deleting a shortcut unregisters it. Native IDs are never reused during a session, so delayed messages for removed bindings cannot activate another profile. Failed unregistration disables dispatch immediately, reports a warning and retains the handle ID for a later cleanup attempt. Exit unregisters before coordinator shutdown and window destruction.

The native adapter uses RegisterHotKey with MOD_NOREPEAT and a WPF WM_HOTKEY handler, without keyboard hooks. Busy/picker/recovery/shutdown states reject dispatch; repeated messages during a transition are dropped rather than queued. Shared validation now excludes F12 as well as Alt+F4, bare keys and Windows-key combinations, following [Microsoft's RegisterHotKey contract](https://learn.microsoft.com/en-us/windows/desktop/api/winuser/nf-winuser-registerhotkey). Existing JSON with F12 is preserved and rejected for explicit repair; it is not silently rewritten.

Restore succeeded and the build passed with zero warnings/errors. The deterministic suite passed 134 tests, including native argument mapping without OS calls, conflict isolation, replacement rollback, stale-message rejection, release retry, persisted edit behavior, recovery without registration, and repeated activation during a controlled transition. No package was added. The earlier 11 integration tests concern the tray/instance/adapters slice, not native hotkey delivery.

A separate Category=OSChanging, Feature=Hotkeys fixture checks registration/conflict/unregistration with a test-owned message window and Ctrl+Alt+Shift+F24. It does not send keys or activate a profile. It was added and compiled but not run. It requires SETUPSWITCH_HOTKEY_TESTS=1 and tests/hotkeys.runsettings. The existing power settings file now selects only Feature=Power. Finally cleanup releases test registrations and destroys the window; OS termination or a blocked native call can prevent managed cleanup. A pre-existing owner of the test combination causes a test failure instead of being overridden.

## Startup follow-up — 2026-12-02

Settings now offers per-user startup with a required existing default when enabling. The Windows adapter manages only the SetupSwitch REG_SZ value under HKCU\Software\Microsoft\Windows\CurrentVersion\Run. It quotes a validated, available SetupSwitch.App.exe path and appends the fixed internal --startup flag, within Microsoft's 260-character Run command limit. A dotnet-hosted development launch cannot enable startup; launch the installed application executable instead. [Microsoft Run key contract](https://learn.microsoft.com/en-us/windows/win32/setupapi/run-and-runonce-registry-keys).

Read, write and path checks run off the UI thread. An unrecognized command/value type is preserved. An owned entry pointing to an old installation is reported and may be repaired by an explicit Settings save, or removed even if its old executable no longer exists. The adapter rechecks the entry before mutation, but registry and configuration changes are not a transaction and external registry writers are not locked out.

Settings persistence precedes registry updates. Failed persistence causes no registry write. A subsequent registry failure leaves the saved preference intact and reports incomplete registration with a retry action. In particular, a persisted disabled preference prevents automatic activation even if removing a stale startup entry fails. Loading configuration or importing profiles does not create startup entries.

The first --startup instance begins minimized without taskbar activation, creates the tray icon, and hides. It activates the saved default at most once only when startup is enabled, configuration is valid and the registration matches this executable. Disabled, missing-default, mismatched-registration, recovery and partial-activation cases remain inactive or partial as appropriate and reveal the window with details. Normal launches do not activate automatically; duplicate startup invocations still exit before constructing the coordinator.

Validation: build succeeded with zero warnings/errors; the focused StartupRegistrationTests and DesktopViewModelTests selection passed 29 tests. Coverage includes command quoting/bounds, idempotent enable/disable, unknown-value preservation, moved/missing executable handling, denied access/cancellation, saved-preference ordering, disabled stale entries and one-time/default activation. Tests used fake registry/platform boundaries and test-owned files. The unrelated full suite and earlier native tests were not rerun. No new package, duplicated evidence file, real registry mutation or login check was introduced.

## Session-ending follow-up — 2026-12-02

The WPF SessionEnding handler stops presentation updates, disposes the tray, removes the hotkey message hook and starts the same cleanup task used by explicit Exit. It does not cancel logout/shutdown, display confirmation/warning dialogs, automatically save drafts, or block the UI thread waiting for OS work. Repeated requests share one task, avoiding duplicate cancellation/disposal/logging.

Hotkeys are released and new actions are rejected synchronously on the UI thread. Coordinator cleanup starts on the thread pool; its continuation and bounded log append do not require a live dispatcher. Session cleanup failures are observed without a shutdown dialog. The existing coordinator deadline remains 10 seconds, with up to one additional second for logging when the process remains alive. These are application bounds, not time Windows promises to grant.

WPF proceeds with shutdown after an uncancelled SessionEnding event. The process may exit before any or all restoration or logging completes. There is deliberately no artificial process keep-alive or claim of guaranteed logout restoration. Use explicit Exit and let cleanup finish before logging out when restoration matters. [WPF SessionEnding contract](https://learn.microsoft.com/en-us/dotnet/api/system.windows.application.sessionending?view=windowsdesktop-10.0).

Validation: build passed with zero warnings/errors; 12 selected shutdown/coordinator-concurrency tests passed. New tests verify shared cleanup during an in-flight transition, early shortcut release, no implicit draft persistence, repeated calls after completion, and independence from the calling synchronization context. Existing selected tests cover cancellation, draining and bounded restoration. No real logout/shutdown or unrelated suite was run. Phase 5 remains awaiting its native/manual exit gate rather than being marked complete.

## Separate-process relaunch verification — 2026-12-02

Added a disposable probe mode to the existing test helper, reusing the built executable without copying build files. A separate process now proves that an existing primary retains ownership, a startup relaunch produces no Open signal, and an interactive relaunch leaves an Open signal available for the primary. The existing thread-based check covers callback delivery and replacement after normal disposal. Both tests use unique, test-owned named synchronization objects and never construct the application coordinator or register desktop hotkeys/startup entries.

Validation: solution build passed with zero warnings/errors; only the two SingleInstanceTests were run, and both passed. The probes exited normally without termination calls. No unrelated suite or host setting changes were performed. This verifies the process boundary, not real login or logout; those manual gates remain pending.
