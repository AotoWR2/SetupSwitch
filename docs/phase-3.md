# Phase 3 implementation evidence

Recorded 2026-12-01 with SDK 10.0.404. No new dependencies or native mutations were introduced for verification.

## Coordinator behavior

ProfileCoordinator owns one execution session. Activation, reactivation and deactivation share a gate; overlapping requests return Busy immediately instead of queueing. Validation precedes transition effects. The active profile is an immutable record with immutable rules, independent of stored editor changes.

A transition invalidates the monitor generation, cancels and drains its task, then restores outgoing priority records before applying incoming rules. An already-running write is allowed to return its original priority before restoration starts. A scan returning after invalidation cannot initiate a write. One-time close and launch actions occur only during explicit activation.

Power capture happens once before the first profile's power operation, including Leave unchanged. Capture failure disables power writes until the session ends through deactivation. Switches, same-profile activation and external plan changes do not replace the original baseline. Only owned power changes are restored. Failed restoration retains the original GUID through later activations and reports a warning.

Priority restoration records use PID plus creation time and the verified target path. The coordinator retains the earliest unresolved original value, including uncertain failed writes. Incoming rules cannot replace that value. Verified exit or identity mismatch retires an obsolete record without writing; access denial retains it for explicit retry. The native adapter remains responsible for rechecking identity and reading the current priority on the mutation handle.

Only active profiles with priority rules run the two-second monitor. Successfully handled identities are not continuously overwritten, including after an external manual priority change. New identities receive their rule on a completed scan. Failed applications retry at most five times per identity per activation, with increasing delays of 2, 4, 8, 16 and up to 30 seconds; actual retries occur on scan boundaries. Reactivation starts a fresh attempt budget. Monitoring never replays launch/close actions or retries restoration automatically.

Tracking is capped at 10,000 identities per cache/restoration collection. At capacity, new changes are skipped instead of dropping restoration records. Result snapshots and monitor-warning deduplication keys are each capped at 1,000. Verified departed identities are retired; a missing entry in an incomplete scan is not treated as an exit.

## State contract for the upcoming UI

All snapshots are immutable and can be read from any thread. Presentation code must marshal changes to its dispatcher; the coordinator has no WPF dependency or UI event callbacks.

| Field | Meaning |
| --- | --- |
| Status | Inactive, Active, ActiveWithWarnings, InactiveRestorationPending, Exiting or Exited |
| ActiveProfile | Immutable selected execution definition, independent of editor saves |
| IsBusy | Transition/drain state; repeated requests still receive Busy through the gate |
| PriorityRestorations / PowerRestorationOwned | All owned restoration obligations, including ordinary active-session ownership |
| PendingPriorityRestorations / PowerRestorationPending | Obligations whose restoration failed or was interrupted; shown separately from normal ownership |
| CleanupIncomplete | Exit budget/failure left uncertain or unresolved cleanup |
| Results | Bounded current-transition/monitor operation details, including skipped and partial outcomes |

These are execution results, not the later persistent activity-log service. Results reset for each transition; disk log rotation and the Activity page remain later-phase work. Expected platform failures arrive as explicit adapter results. Unexpected task failures are observed at the coordinator boundary and reported using exception type only, without raw exception messages or arguments.

Cancellation before a transition leaves the previous session intact. Cancellation after work begins leaves the coordinator inactive with outstanding restoration records and an explicit warning; completed launches/closes are not undone. Deactivate retries cleanup. This policy avoids pretending application actions are transactional.

## Exit and disposal

Exit rejects further work, cancels any current transition, drains monitoring and attempts priority and power restoration within one ten-second caller budget. Failed restoration returns Incomplete; a deadline returns TimedOut. Both expose incomplete cleanup explicitly. Exit/DisposeAsync are idempotent.

An uninterruptible native operation cannot safely be abandoned and raced by restoration. At the deadline the caller may exit, while an observed cleanup task continues only to drain that operation and release monitor resources if the process stays alive. Cancellation prevents it from starting further restoration writes. A late write still records its baseline. No process termination or forced thread cancellation is used.

Restoration state is memory-only. A new coordinator starts inactive with no PID replay and captures the then-current plan on its first activation. Crash, forced process termination, logout or power loss cannot guarantee restoration. Tray/hotkey resources do not yet exist; their disposal and desktop shutdown integration remain Phase 5.

## Verification actually performed

Using the local SDK/cache described in README:

~~~text
dotnet restore SetupSwitch.sln
  Succeeded; all projects up to date.
dotnet build SetupSwitch.sln --no-restore
  Succeeded: 0 warnings, 0 errors.
dotnet test SetupSwitch.sln --no-build
  Passed: 102. Failed: 0. Skipped: 0.
~~~

The total includes 34 new coordinator tests and the prior 68 default tests. Coordinator tests use fake platform adapters, a controllable monotonic clock and explicit task barriers. Timeout behavior uses no real delays. A wall-clock watchdog diagnoses a deadlocked test; it does not drive product timeout assertions.

| Acceptance area | Deterministic evidence |
| --- | --- |
| AC-02 | Overlap and repeated activation return Busy; one monitor is drained; no queued replay |
| AC-03–04 | P0 → A → B → B → unchanged → deactivate restores P0; failed capture makes zero power writes; unavailable destination, external change, deleted/pending baseline and new activation |
| AC-05–07 | Restore precedes incoming writes; earliest original survives failed restoration; uncertain writes retain ownership; denied cleanup retries; exited/reused identities cause no stale restoration |
| AC-08 | New identities on scans, no manual-priority fighting, bounded backoff, stale scans blocked, late writes drained, exited identity cache retirement |
| AC-09–11 | Both closing controls, close refusal timeout followed by independent launch/priority work, reopening without action replay, no close on profile exit; adapter exact-path/literal-argument tests remain in the full default suite |
| AC-12 | Invalid incoming profile preserves old state; partial failures retain selection and warnings; active editor changes require explicit reactivation |
| AC-13 coordinator portion | Exit cancels transitions, attempts restoration, rejects later activation, reports incomplete cleanup and obeys virtual-time budget during uncooperative writes |
| AC-19 coordinator portion | Fresh construction has no stale restoration replay; existing adapter denial tests remain in the default suite |
| Resource behavior | Tracking cap preserves owned baselines; result retention is bounded; monitor failures are observed; inactive state does not scan |

Reviewed dependency direction, baseline bookkeeping, generation checks, disposal and operation ordering against SPEC and the safety invariants. No Windows/native integration suite was rerun for this Core-only milestone; Phase 2's ten native tests are prior evidence, not new results.

## Remaining verification

The Phase 3 deterministic gate is satisfied. The application still displays its placeholder window and does not compose/invoke the coordinator. Activation surfaces, actual save dialogs, real power-plan switch/restore, tray/logout cleanup, UI dispatcher behavior and clean-checkout external CI remain pending in the roadmap. This work does not close the cross-phase acceptance matrix or the earlier Phase 2 manual/power checks. No commit, push or release was performed.
