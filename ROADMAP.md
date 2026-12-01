# SetupSwitch v0.1 roadmap

Status: Phases 1–3 implemented with local verification. Clean-checkout CI and Phase 2 real-power/manual checks remain pending. Phases 4–6 are not started.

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

Status: Not started. Dependency: Phase 3.

- [ ] Build Overview, Profiles, Activity and Settings using WPF/MVVM and a consistent dark theme.
- [ ] Add profile CRUD, built-in icon/accent selection, all three application selection paths, argument editor, power selector and priority selector.
- [ ] Provide Activate/Deactivate, busy/partial/pending feedback and per-operation details.
- [ ] Expose the per-profile closing permission and initial global closing veto clearly; show active-edit “next activation” behavior.
- [ ] Add bounded activity display and actionable configuration/availability errors.
- [ ] Keep slow operations off the UI thread; verify keyboard navigation, focus and readable contrast.

Exit gate: AC-01 and relevant AC-12/AC-18/AC-20 UI behavior pass manually. A user can create a profile, inspect the actions it will perform, activate it, understand a partial failure and deactivate without needing a log file. Validation agrees with storage and never exposes Realtime.

Evidence to record: screenshots, manual editor/validation checklist and UI responsiveness observations.

## Phase 5 — Tray, global shortcuts and Windows startup

Status: Not started. Dependency: Phase 4.

- [ ] Add tray Open/profile/Deactivate/Exit commands and close-to-tray window behavior.
- [ ] Enforce one instance per user/session and focus an existing instance on interactive relaunch.
- [ ] Add optional per-profile global hotkeys with conflict detection, no-repeat handling and safe replacement/unregistration.
- [ ] Add opt-in per-user startup registration, a designated default and minimized startup activation exactly once.
- [ ] Handle missing default profiles and broken startup registration paths visibly.
- [ ] Test explicit exit cleanup and best-effort logout/shutdown; document the limits of forced termination.

Exit gate: AC-02 and AC-13 through AC-15/AC-19 pass in integration/manual checks. Closing a window leaves one instance and monitor; Exit releases registrations. Hotkey conflict cannot break unrelated bindings. Duplicate startup invocation cannot reactivate a running session. Disabling startup removes only the application's own registration.

Evidence to record: real login test, duplicate-instance scenarios, externally occupied hotkey test and cleanup results. Do not infer login behavior solely from a unit test.

## Phase 6 — Import/export, verification and release preparation

Status: Not started. Dependency: Phase 5; import/export remains required for v0.1.

- [ ] Implement bounded schema-v1 export and strict import validation using the shared validator.
- [ ] Add a review/confirm import flow showing close actions, arguments, High priorities and unavailable local targets.
- [ ] Import as new copies, remap IDs, resolve name collisions and clear hotkeys without changing startup/global settings or applying profiles.
- [ ] Complete malicious/malformed/oversized/duplicate-field tests and export/import semantic round-trip tests.
- [ ] Run the full acceptance matrix, default Windows CI build/tests and opted-in integration/manual checks.
- [ ] Measure idle CPU/memory and log growth on a documented reference machine; fix avoidable polling, retention or handle leaks.
- [ ] Prepare a self-contained Windows 11 x64 release artifact, README usage/troubleshooting, screenshots and known limitations.
- [ ] Verify a clean-machine smoke test and license/dependency notices. Publish only when explicitly authorized.

Exit gate: all AC-01 through AC-20 are accounted for with passing evidence or a documented maintainer-approved scope adjustment. No silent omissions. Missing tests or unresolved safety failures block the release gate. Release notes distinguish measured resource usage from targets and clearly state graceful-close, access-denial and crash-restoration limitations.

Evidence to record: acceptance checklist, CI run, import adversarial cases, performance method/results, artifact identity and clean-machine smoke test.

## Cross-phase acceptance checklist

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
