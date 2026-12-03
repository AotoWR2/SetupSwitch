# SetupSwitch v0.1 roadmap

Status: Phases 1–3 implemented with local verification. Clean-checkout CI and Phase 2 real-power/manual checks remain pending. Phase 4 is implemented with local tests and a partial desktop smoke check; its full manual gate remains pending. Phase 5 implementation is in place with local verification; its native/manual gates remain pending. Phase 6 import/export desktop flow is implemented with focused tests; manual desktop checks and release verification remain pending.

[SPEC.md](SPEC.md) is the behavioral contract; [AGENTS.md](AGENTS.md) governs implementation. Acceptance IDs below refer to SPEC. Work one phase at a time, review the result and retain a meaningful history. No deadline or effort estimate is implied.

## Phase 1 — Foundation and configuration

Status: Implemented and locally verified; clean-checkout CI gate pending. Implementation requested by the maintainer on 2026-12-01.

- [x] Create Git-ready repository layout, solution, three production projects and one xUnit test project with the dependency directions in AGENTS.
- [x] Select and pin supported .NET SDK/package versions; configure nullable analysis and a minimal Windows CI build/test workflow.
- [x] Define profiles, rules, settings, process identities and typed operation results. Keep runtime restoration state separate.
- [x] Implement shared structural validation and bounded schema-v1 JSON persistence, atomic replacement and corruption/backup handling.
- [x] Add profile CRUD/duplication semantics at the service level and basic test fakes for platform boundaries.
- [x] Add README setup instructions, MIT license and appropriate ignore rules.

Exit gate: clean Windows checkout restores/builds/tests; Core has no UI/Windows dependency; configuration round-trips; duplicate profiles have new IDs; invalid or interrupted writes cannot destroy the prior valid configuration. No real system mutation is needed. Cover the service-level parts of AC-01 and AC-18.

Evidence to record: SDK choice, build/test output, configuration failure test results and reviewed dependency graph.

Recorded evidence: [docs/phase-1.md](docs/phase-1.md). SDK 10.0.404; restore succeeded; build passed with zero warnings/errors; all 38 deterministic tests passed. Clean-checkout CI and desktop manual verification remain pending. Cross-phase acceptance rows remain pending until their UI/native portions are verified.

## Phase 2 — Windows operation adapters

Status: Implemented with deterministic and disposable-helper verification; real-power/manual exit checks pending. Dependency: Phase 1.

- [x] Enumerate/read/set existing power-plan GUIDs with accurate errors; do not create or edit plans.
- [x] Enumerate eligible current-user/session processes with full executable paths and PID/creation-time identity; expose unreadable identities as failures.
- [x] Read/write allowed priorities through safely owned handles; exclude Realtime, self and ineligible targets.
- [x] Launch direct executable targets with literal arguments and duplicate checks; support manual executable selection data.
- [x] Implement graceful main-window close requests and bounded asynchronous observation; distinguish request acceptance from exit.
- [x] Implement best-effort running/installed desktop application discovery and unsupported-entry reporting.
- [x] Add adapter tests with disposable helper apps; isolate opt-in power tests from ordinary test commands.

Exit gate: test helpers prove exact-path matching, same-basename isolation, safe arguments, denied-access results and no force termination. Explicitly opted-in power checks restore the original plan in cleanup. Adapter portions of AC-04 through AC-06 and AC-09 through AC-11 pass. An unavailable manual check is documented as pending, not passed.

Evidence to record: helper-app results, supported/unsupported discovery cases, close refusal/no-window results and power-test cleanup evidence.

Recorded evidence: [docs/phase-2.md](docs/phase-2.md). Restore/build succeeded with zero warnings/errors; 68 default deterministic tests and 10 explicitly opted-in native tests passed. No helper processes remained. Native power reads passed; real power switching was not run and its cleanup evidence remains pending. Real save-dialog/third-party checks and clean-checkout CI remain pending; this is not a claim that the full phase exit gate or cross-phase acceptance matrix passed.

## Phase 3 — Profile coordinator and restoration

Status: Implemented; deterministic exit gate passed on 2026-12-01. Dependency: Phases 1–2 implementations; their outstanding CI/manual gates remain documented above.

- [x] Implement serialized activation/reapplication/deactivation/exit with immutable profile snapshots and explicit busy results.
- [x] Capture and preserve session power baseline; implement Leave unchanged and restoration-pending state.
- [x] Track original priorities by process identity, restore before incoming rules and retain unresolved baselines without overwriting them.
- [x] Implement one cancellable 2-second monitor, generation invalidation, bounded retry/backoff and no inactive scanning.
- [x] Apply one-time close/launch actions only on explicit activation and enforce both closing controls.
- [x] Aggregate successes, skips and failures without unsafe rollback; expose active-partial and inactive-pending results.
- [x] Add bounded exit cleanup and clearly document lack of crash recovery.
- [x] Add deterministic transition/failure/race tests with fake adapters and clock.

Exit gate: AC-02 through AC-12, coordinator portions of AC-13 and AC-19 pass in deterministic tests. Prove P0 → P1 → P2 → Deactivate restores P0; prove failed restoration followed by another profile retains the original priority; prove PID reuse and stale monitor callbacks cause no wrong-process writes. The engine is testable without WPF or real machine mutations.

Evidence to record: ordered-operation assertions, failure matrix results, cancellation/PID race results and pending-restoration UI data contract.

Recorded evidence: [docs/phase-3.md](docs/phase-3.md). Restore succeeded; build passed with zero warnings/errors; all 102 default deterministic tests passed (34 new coordinator tests). Virtual-time tests prove ordering, retained baselines, overlap rejection, stale-scan rejection, draining in-flight writes, bounded exit, retry limits and no launch/close replay. The pending-restoration snapshot contract is documented. UI/native/manual acceptance remains pending; no host settings were changed for this phase.

## Phase 4 — Dark desktop interface

Status: Implemented with local verification; full manual exit gate pending. Dependency: Phase 3.

- [x] Build Overview, Profiles, Activity and Settings using WPF/MVVM and a consistent dark theme.
- [x] Add profile CRUD, built-in icon/accent selection, all three application selection paths, argument editor, power selector and priority selector.
- [x] Provide Activate/Deactivate, busy/partial/pending feedback and per-operation details.
- [x] Expose the per-profile closing permission and initial global closing veto clearly; show active-edit “next activation” behavior.
- [x] Add bounded activity display and actionable configuration/availability errors.
- [ ] Keep slow operations off the UI thread; verify keyboard navigation, focus and readable contrast.

Exit gate: AC-01 and relevant AC-12/AC-18/AC-20 UI behavior pass manually. A user can create a profile, inspect the actions it will perform, activate it, understand a partial failure and deactivate without needing a log file. Validation agrees with storage and never exposes High or Realtime.

Evidence to record: screenshots, manual editor/validation checklist and UI responsiveness observations.

Recorded evidence: [docs/phase-4.md](docs/phase-4.md). Build passed with zero warnings/errors; 121 deterministic tests passed after picker isolation/cancellation and unsaved-edit regressions. The prior 10 opted-in disposable-helper tests passed; adapters were unchanged in this follow-up. Read-only desktop checks covered page navigation, draft layout, installed/running discovery, file-picker cancellation, picker search focus, reverse-tab containment and Escape/return focus. Full CRUD/activation/recovery desktop checks, complete keyboard traversal and performance measurements remain pending. Maintainer decision removes High across configuration and native writes; AboveNormal is the maximum.

## Phase 5 — Tray, global shortcuts and Windows startup

Status: Implementation in place with local verification on 2026-12-02; native/manual exit gates remain pending, including real logout/shutdown. Phase 4's outstanding manual checks remain recorded separately.

- [x] Add tray Open/profile/Deactivate/Exit commands and close-to-tray window behavior.
- [x] Enforce one instance per user/session and focus an existing instance on interactive relaunch.
- [x] Add optional per-profile global hotkeys with conflict detection, no-repeat handling and safe replacement/unregistration.
- [x] Add opt-in per-user startup registration, a designated default and minimized startup activation exactly once.
- [x] Handle missing default profiles and broken startup registration paths visibly.
- [ ] Test explicit exit cleanup and best-effort logout/shutdown; document the limits of forced termination.

Exit gate: AC-02 and AC-13 through AC-15/AC-19 pass in integration/manual checks. Closing a window leaves one instance and monitor; Exit releases registrations. Hotkey conflict cannot break unrelated bindings. Duplicate startup invocation cannot reactivate a running session. Disabling startup removes only the application's own registration.

Evidence to record: real login test, duplicate-instance scenarios, externally occupied hotkey test and cleanup results. Do not infer login behavior solely from a unit test.

Recorded evidence: [docs/phase-5.md](docs/phase-5.md). Restore/build succeeded with zero warnings/errors; 122 deterministic and 11 opted-in integration tests passed. Desktop checks verified hiding without exit, interactive relaunch reopening the same process, duplicate startup remaining hidden, and explicit Exit ending the inactive preview. Real tray menu activation, active-session exit, login, hotkey conflicts and shutdown remain pending; this is not completion of Phase 5.

Hotkey follow-up: build/restore succeeded; 134 deterministic tests passed. Added separately opted-in native hotkey fixture, compiled but not run. Real conflict, held-key delivery and hidden-window activation remain pending. No desktop hotkey registrations were changed during these checks.

Startup follow-up: build passed; 29 focused startup/desktop-view-model tests passed. No real registry writes or login tests were performed. Details and remaining manual checks are in [Phase 5 evidence](docs/phase-5.md).

Session-ending follow-up: handler implemented; build passed and 12 focused shutdown/concurrency tests passed. Cleanup is shared with explicit Exit and does not depend on the dispatcher surviving. Real logout/shutdown is unverified, so the final checkbox and phase exit gate remain pending.

Separate-process follow-up: build passed; both focused single-instance integration tests passed, including startup silence and interactive notification across a real process boundary. Reused the existing helper executable without copying files. Native/manual gates remain pending.

## Phase 6 — Import/export, verification and release preparation

Status: Started on 2026-12-02 with the import/export core. Dependency: Phase 5 implementation; outstanding native/manual gates remain required for release.

- [x] Implement bounded schema-v1 export and strict import validation using the shared validator.
- [x] Add a review/confirm import flow showing close actions, arguments, requested priorities and unavailable local targets.
- [x] Import as new copies, remap IDs, resolve name collisions and clear hotkeys without changing startup/global settings or applying profiles.
- [x] Complete malicious/malformed/oversized/duplicate-field tests and export/import semantic round-trip tests.
- [ ] Run the full acceptance matrix, default Windows CI build/tests and opted-in integration/manual checks.
- [ ] Measure idle CPU/memory and log growth on a documented reference machine; fix avoidable polling, retention or handle leaks.
- [ ] Prepare a self-contained Windows 11 x64 release artifact, README usage/troubleshooting, screenshots and known limitations.
- [ ] Verify a clean-machine smoke test and license/dependency notices. Publish only when explicitly authorized.
- [ ] Verify the requested per-user installer: fresh install, Start menu/desktop shortcut, running-app update refusal, upgrade, owned-startup cleanup and uninstall with profiles preserved.

Exit gate: all AC-01 through AC-20 are accounted for with passing evidence or a documented maintainer-approved scope adjustment. No silent omissions. Missing tests or unresolved safety failures block the release gate. Release notes distinguish measured resource usage from targets and clearly state graceful-close, access-denial and crash-restoration limitations.

Evidence to record: acceptance checklist, CI run, import adversarial cases, performance method/results, artifact identity and clean-machine smoke test.

Core implementation: ProfileTransfer exports only schema version and ordered profiles. Import uses the same strict JSON options, duplicate-field rejection and shared structural validator as configuration storage. Stream reads stop at 1 MiB plus one overflow byte. Preparing a preview creates a separate immutable candidate with fresh IDs, bounded collision-resolved names and cleared hotkeys, retaining requested shortcuts for review and preserving local settings and existing profiles. The combined candidate must fit the storage contract. These methods have no platform or persistence dependencies and do not apply profiles. Desktop availability warnings, review/confirmation, atomic persistence wiring and file dialogs remain pending; the corresponding flow checkboxes are deliberately unchecked.

Core verification: solution build passed with zero warnings/errors; 47 focused ProfileTransferTests/ConfigurationTests passed, including 15 new import/export cases. Checks cover semantic round-trip, excluded settings, copy transformations, retained originals, collision/name bounds, duplicate fields/IDs/rules, unsupported schema/enums, oversized stream reads, cancellation and icon warnings. No full-suite rerun, native mutation or new dependency was needed for this slice. UI cancellation, confirmation/write failure and end-to-end zero-side-effect checks remain pending until desktop integration.

Desktop integration follow-up (2026-12-02): Settings now offers Import profiles and Export saved profiles. Import reads and checks availability off the UI thread, then shows a scrollable review with names, closing permission, arguments, priorities, power plans and shortcut clearing before explicit confirmation. Confirmed copies use the existing atomic configuration store; cancellation and failed saves retain existing data. The editor draft, local settings, existing registrations and active snapshot are preserved. Export warns about private paths/arguments, excludes unsaved edits and uses a temporary file before replacement; selecting the configuration or its backup is rejected. Build passed with zero warnings/errors and all 20 focused import/export tests passed, including five new desktop-view-model cases. These tests use fake dialogs/platform boundaries and test-owned files; live dialog layout, keyboard navigation and manual file-picker checks remain pending. No new dependency or host setting mutation was introduced.

Import boundary follow-up (2026-12-02): build passed with zero warnings/errors and 57 focused import/export/shared-validation tests passed. Added exact byte-limit/whitespace, combined-library size overflow, null graph and runtime/type-field rejection checks. Together with the existing schema, bounds, duplicate-property/rule, round-trip and desktop no-side-effect checks, this completes the automated import/export task. Live desktop acceptance remains pending.

Local candidate follow-up (2026-12-02): added WindowsX64 publish profile and tools/Publish-Candidate.ps1. A clean Release publish succeeded with bundled Microsoft.NETCore.App and Microsoft.WindowsDesktop.App 10.0.15, without trimming or single-file bundling. artifacts/win-x64 contains 481 files before the checksum manifest (171.6 MiB), no test assemblies, SetupSwitch's MIT license, both runtime licenses and the runtime third-party notices. The apphost PE machine field is AMD64 (0x8664); runtimeconfig records included frameworks rather than requiring shared runtime installation. SHA256SUMS.txt identifies every payload file; its SHA-256 is 5EF25AA04E86CCAB8F92CD5573045E3854AFFB0604D847A81E43C0B3CF8362CA. These are packaging checks, not launch or clean-machine proof. README now documents reproducible candidate builds and pending release gates. The artifact has not been launched or published, and the broader release-preparation checkbox remains open for screenshots/manual acceptance and remaining notices review.

## Cross-phase acceptance checklist

Preview refresh (2026-12-03): clean self-contained publish and Inno Setup compilation succeeded after the close fix and import-cancellation improvements. The local SetupSwitch-0.1.0-preview-win-x64-Setup.exe is now 53,650,797 bytes with SHA-256 57E1F9FE585E9E44D85E23FAB358EFE1CE4E8F87B2F448DB5BE607F611321BA5, superseding the earlier installer identity. It remains unsigned, locally built and unpublished; installation/upgrade/uninstall and other outstanding manual gates have not been claimed complete.

Active-workload measurement and exit fix (measurement 2026-12-02; follow-up 2026-12-03): the Release WPF fixture used 20 profiles, 100 deliberately unmatched priority rules and real native process scans, with every power/process/application mutation blocked. After 30 seconds warm-up, 300.27 seconds of sampling averaged 0.09562% total CPU and peaked at 93.87 MiB private working set; handles changed from 1705 to 1692. Host: Windows 11 Pro build 26200, Ryzen 7 5800X, 16 logical processors, about 31.9 GiB RAM and 356 processes at measurement start. The fixture recorded 164 scans, zero mutation attempts and complete coordinator cleanup. Log observations were 54,352 bytes, unchanged 93 seconds later, then 55,568 bytes; after exit-result logging the total was 108,657 bytes. Raw samples, ready/finished state and assembly hashes remain under artifacts/performance-active. These numbers meet the numeric targets for this controlled unmatched-rule test host, not proof for live matched targets or the installed executable; the broader performance/release gate remains open.

The original measurement runner failed its process-exit check despite complete coordinator cleanup. Managed stack inspection showed MainWindow.OnClosing blocked in its exit-error dialog: an already-completed ShutdownAsync allowed a synchronous second Close inside the current Closing event. Final Close now runs through an awaited dispatcher operation. The fixture now observes the real Closed event before shutting down its dispatcher, so it cannot hide this bug by forcibly shutting down the application. Release build passed with zero warnings/errors; one new opted-in native WPF lifecycle regression passed, followed by nine focused deterministic shutdown/concurrency tests. No test-owned helper remained afterward. The five-minute sampling was not repeated for a close-only fix. The fixture cancellation documentation now accurately distinguishes workload timeout from guaranteed process termination.

Resource measurement tooling (2026-12-02): tools/Measure-Desktop.ps1 now samples an already running process without changing its state. It records PID/start-time identity, executable hash/build label, OS/CPU/RAM, process count, normalized CPU time, CIM WorkingSetPrivate and handle counts. It aborts on process exit/identity change, does not overwrite prior evidence, and explicitly treats workload counts as operator declarations. Default measurement is 30 seconds warm-up plus at least 300 seconds sampling; it neither activates profiles nor trims memory/forces GC. Syntax validation and a short live smoke run succeeded. Raw results are in ignored artifacts/performance-inactive-smoke.json: Release apphost, empty library, inactive visible window, 5-second warm-up, 31.00 measured seconds, 0.00630% average total CPU, 87.36 MiB peak private working set, handles 1670 → 1664. Reference host: Windows 11 Pro build 26200, Ryzen 7 5800X, 16 logical processors, about 31.9 GiB reported RAM, 344 processes at sampling start. The measurement process exited after the check. This validates the collection tool only: the required five-minute tray-idle measurement with 20 profiles/100 active rules, log-growth assessment and release performance gate remain pending. No C# changes or repeated full-suite run were needed.

Desktop import and default-suite checkpoint (2026-12-02): the current Debug app was opened with no saved configuration. A test-owned JSON file was selected through the native picker; the live review visibly showed the requested Close action, AboveNormal priority, literal arguments, closing permission, shortcut clearing, and missing executable/directory/power-plan warnings. Clicking Cancel returned to Settings with zero profiles and a cancellation message; filesystem verification confirmed no configuration was created. Explicit Exit closed the inactive app. All 175 default deterministic tests passed in one run. Modal Tab/Escape verification remains pending: the desktop automation surface targeted the owner window rather than reliably preserving modal focus, so its focus observations are not accepted as application keyboard evidence. Confirmed desktop import, export, repair, active exit and the other native/manual release gates remain pending. No power, priority, startup or hotkey mutations were performed; no production code or installer was changed for this checkpoint.

Import responsiveness follow-up (2026-12-02): availability preparation now reports profile progress and exposes Cancel import checks in the shared status area, including after navigating away from Settings. Cancellation is linked to shutdown; late availability results and queued progress cannot reopen review or persist copies after cancellation. The input file is closed after bounded parsing instead of being held during machine checks. Build passed with zero warnings/errors and five focused desktop import tests passed. The new regression covers cancellation during a deliberately delayed adapter call, released file access, zero persistence/platform effects and successful retry. Native file calls still must return before preparation finishes cancelling; the UI remains responsive. Live desktop checks remain pending. The previously built installer predates this application change and was not regenerated for this focused follow-up.

Installer follow-up (2026-12-02, explicitly requested by the maintainer): standard Inno Setup 7.1.1 packaging now produces artifacts/installer/SetupSwitch-0.1.0-preview-win-x64-Setup.exe (53,654,032 bytes). SHA-256: 9C5192185D72DFF91F20EEE72BC15F765F81CBE670A66BE7B06ECC096E22CD72. The official compiler download was Authenticode-verified as Pyrsys B.V. and unpacked in portable mode under ignored .tools; its permissive license was reviewed and bundled. No new application dependency was added. The installer targets Windows 11 x64, requests no elevation, installs under the user's Programs directory and offers a Start menu entry plus optional desktop shortcut. It neither enables startup nor launches the application automatically. Update/uninstall checks a session-local application marker and requests explicit Exit; automatic closing/restarting is disabled. Uninstall preserves profile data and removes only an exactly matching startup command. Documentation records this maintainer decision; the custom-installer-framework exclusion still stands.

Validation: solution build, clean self-contained publish and installer compilation succeeded; two focused shutdown tests passed. Packaging verifies payload hashes and rejects unexpected payload files (negative preflight check passed). Installer install/upgrade/uninstall, shortcuts, running-app prompt, startup cleanup and clean-machine behavior have not been exercised. The artifact is unsigned and local only; nothing was installed as SetupSwitch or published externally. Those manual gates and code-signing/distribution readiness remain pending.

Keep these unchecked until the actual verification occurs.

| Check | Automated evidence | Windows/manual evidence | Status |
| --- | --- | --- | --- |
| CRUD, validation and safe persistence (AC-01,18) | Unit/file-failure tests | Editor and corrupt-file recovery | Pending |
| Serialized transitions and partial results (AC-02,12) | Ordering/concurrency/failure tests | All activation surfaces | Pending |
| Power baseline (AC-03,04) | Fake plan/capture/deletion tests | Opt-in real-plan round trip | Pending |
| Priorities, identity, restore failures (AC-05–08) | PID reuse/retained-baseline/stale-callback tests | Disposable helper processes | Pending |
| Graceful closure and launch (AC-09–11) | Veto/path/argument/timeout tests | Unsaved document, no window, refused close | Pending |
| Tray, exit, startup and hotkeys (AC-13–15) | Lifecycle and conflict simulations | Login, tray, second instance, occupied shortcut | Pending |
| Import/export (AC-16,17) | Rejection, no-side-effects, round trip | Preview/cancel/portability repair | Pending |
| Permissions and interrupted session (AC-19) | Denial and no-stale-replay tests | Normal-user launch and forced-exit limitation | Pending |
| Interface, offline use and resource targets (AC-20) | Bounded retention/monitor checks | Dark UI, disconnected use, measured idle run | Pending |

## Release smoke-test sequence

Use disposable applications and save personal work before manually testing closing. Record the initial power plan and any intentional test settings.

1. Start as a normal user; create two profiles with different existing plans and a disposable helper application's priority rule.
2. Activate A, then B, then B again. Confirm the application is not duplicated and the original baseline remains recorded.
3. Launch a new matching helper after activation; observe priority on the next completed scan. Close/reopen it manually and confirm there is no automatic relaunch/close.
4. Test each closing veto separately. With closing permitted, exercise an unsaved-document prompt and a no-window app; verify no forced exit and no dismissed prompt.
5. Induce an unavailable file/plan and inaccessible process; verify partial results and continued independent work.
6. Deactivate and verify the original plan and surviving helper priorities. Use deterministic tests, not deliberate host PID manipulation, to verify PID reuse.
7. Verify tray hiding, hotkeys/conflicts, startup/default behavior and single-instance handling; remove test startup registration afterward.
8. Export, preview import, cancel, then import as copies. Confirm no system actions or settings changes happen on import.
9. Exit normally and verify cleanup; separately test forced termination using only test-owned state and confirm the documented lack of recovery.
10. Measure tray-idle overhead, verify bounded logs and repeat key flows without internet access.

## Deferred work

Do not implement HDMI detection, automatic triggers, audio/display changes, GPU/fan tuning, CPU power setting editors, timers, CLI, scripts/plugins, cloud accounts, hardware monitoring, forced closure or durable crash recovery during these phases. Keep future proposals separate from v0.1 completion. See SPEC for the full exclusions.
