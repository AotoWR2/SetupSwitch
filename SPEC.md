# SetupSwitch v0.1 specification

Status: Phases 1–4 implemented with local build/test evidence. Phase 4 has partial desktop smoke coverage; its full manual gate, Phase 2 real-power/manual checks and external CI remain pending. Phase 5 tray/single-instance support is implemented; hotkeys are implemented with deterministic evidence; startup is implemented with focused tests; shutdown handling is implemented as best effort; native hotkey/login/logout checks and its full manual gate remain pending. Phase 6 import/export and desktop review/confirmation are implemented with focused tests; manual desktop checks and release verification remain pending. See ROADMAP.md for verification gates.

SetupSwitch is a lightweight, offline Windows desktop utility for switching between user-defined PC profiles. A profile can select an existing power plan, launch or gracefully close selected applications, and apply process priorities to existing and newly launched processes.

## 1. Decision basis and technical defaults

This specification consolidates the full available “Project Idea For Resume” conversation. Later decisions supersede early brainstorming: display/audio management, restart actions and advanced automation are not part of v0.1.

Agreed behavior includes dark mode only; activation from the main window, tray and global hotkeys; continuous priority rules; restoration on switching/deactivation; graceful closing with per-profile permission and a global veto; startup activation of a designated default; JSON import/export; custom profile names, icons and colors; normal user permissions with inaccessible targets reported.

Adopt the conversation's proposed defaults: Windows 11, C#, .NET, WPF, MVVM, Win32 APIs where needed, System.Text.Json, xUnit, GitHub Actions, Git and MIT licensing. Use three production projects and one test project. Pin a supported .NET SDK and compatible package versions during Phase 1; no exact runtime version was agreed in the conversation. Initial release target: Windows 11 x64, self-contained distribution.

The detailed matching, timeout, validation and recovery policies below are documentation defaults that resolve unspecified edge cases, not additional user-confirmed feature requests.

Maintainer decision (2026-12-02): provide a conventional double-click Windows installer for nontechnical users. Use standard Inno Setup packaging of the self-contained x64 application, installed per user without administrator access, with a Start menu entry and optional desktop shortcut. Installation must not enable startup or activate profiles. Require explicit application exit before update/uninstall; never force termination. Preserve profiles on uninstall and remove a startup value only when it points exactly to the installation being removed. A bespoke installer framework and automatic updater remain excluded.

## 2. Scope and interface

Maintainer profile-workspace revision (2026-12-03): merge Overview and Profiles into one navigation entry, Profiles. Its landing view shows saved profile cards, New/Edit actions and a compact session summary; use two columns from six profiles and allow drag-to-reorder with persisted profile order. Activate/Deactivate appear only on the profile landing/editor views, not Activity or Settings. Editing uses the sidebar/editor layout, with separate in-memory drafts for every visited or new profile. Switching profiles and creating another draft never discards other drafts. Save profile persists only that profile and stays in the editor. Save all profiles validates and atomically persists all changed/new drafts, preserves hotkey rollback on failure and returns to the landing view only on success. Back or departure to another tab prompts before discarding all unsaved profile drafts; explicit Exit/Reload also checks every draft. Normal window close still hides to tray without losing drafts. Failed saves retain drafts; no draft becomes an active execution snapshot merely by being edited/saved. New unsaved profiles remain reachable in the editor list and drafts are visibly marked. This supersedes separate Overview/Profiles navigation and single-draft discard-on-selection behavior.

- Create, edit, duplicate and delete arbitrary profiles; no hardcoded Gaming/Entertainment/Development behavior.
- Give each profile a stable GUID, nonblank name, built-in icon identifier and accent color. Built-in selectable icons satisfy custom appearance; arbitrary image imports are deferred.
- Offer three dark navigation entries: Profiles (card overview and editor), Activity and Settings. Profile cards remain visibly bounded when unselected; selection and keyboard focus have stronger emphasis. Provide Activate and Deactivate on the profile views and a clear active/partial/restoration-pending status.
- Add applications from running applications, a best-effort installed desktop application list, or an executable file picker. An incomplete installed-app list must not block manual selection. Resolve supported shortcuts to an executable; unsupported packaged apps are reported, not guessed.
- Closing the main window hides it to the tray. Explicit Exit performs cleanup and then exits. Tray commands include Open, profile activation, Deactivate and Exit.
- Launch and close actions run once per explicit activation. Only priority rules run continuously. Manual closure does not cause relaunch; manual reopening does not cause another close request until a later explicit activation.

## 3. Configuration contract

Store versioned UTF-8 JSON under `%LocalAppData%\SetupSwitch`. Separate persistent configuration from transient process state. Use an atomic replacement strategy and a last-known-good backup; preserve malformed input for diagnosis and never silently overwrite it on load failure.

| Object | Required meaning |
| --- | --- |
| Profile | GUID, name, icon ID, `#RRGGBB` accent, nullable power-plan GUID, close permission, ordered application rules, optional hotkey |
| Application rule | Absolute local `.exe` path; activation action `None`, `Launch` or `Close`; launch arguments; optional working directory; nullable priority |
| Priority | Idle, BelowNormal, Normal or AboveNormal; never High or Realtime |
| Settings | Startup enabled, nullable default-profile GUID, global closing veto, version, optional local display-activation rule |
| Export envelope | Schema version and profiles; excludes machine settings, logs and restoration state |

Launch/close selection and priority selection are independent. There is only one rule per normalized executable path within a profile; duplicate/conflicting rules are rejected. A Close action with a priority is allowed: if the application remains running, or is later reopened, its priority rule still applies. `None` means no activation action, not exclusion from priorities.

Default closing permission is off for new profiles. The global “Disable automatic closing” veto is on initially. Effective closing is `profile allows closing AND global veto is off`. Turning off the veto never retroactively executes close actions.

Editing an active profile saves its definition but does not mutate the active execution snapshot. Show “Changes apply on next activation.” Explicit reactivation applies edits. Duplication assigns a new GUID and clears the hotkey. Reject deletion of the active profile until it is deactivated. Deleting a default profile clears its default assignment and warns that startup will no longer activate a profile.

## 4. Matching and permissions

Normalize executable paths to absolute, case-insensitive Windows paths; do not match by display name, substring, wildcard or basename alone. A running target requires a verifiable executable path. Path aliases that cannot be resolved safely may be unmatched and reported. Scope managed processes to the current user and interactive session; exclude SetupSwitch itself, system/critical processes (including executables under the Windows directory) and targets whose identity or eligibility cannot be established.

Use `(PID, creation time)` as process identity. PID alone is never sufficient for modification, closure or restoration. Revalidate identity when opening a process for an operation; perform the identity check and operation through the same process handle where possible. If identity cannot be verified, skip and report. Never fall back to a newly discovered process sharing an old PID.

Run normally, with no UAC prompts, privilege escalation, service or elevated helper. Access denied is an operation-level warning. Report the affected application and action without crashing or abandoning unrelated work.

## 5. Serialized profile lifecycle

Use one coordinator to serialize activation, reactivation, deactivation and exit. During a transition, reject extra activation requests with a visible busy result; do not accumulate hotkey repeats. Exit waits for or safely cancels ongoing work before cleanup. Associate monitor callbacks with a generation token so stale work cannot modify processes after a transition begins.

Activation sequence:

1. Validate the incoming definition before changing the current profile. Structural invalidity rejects the request and leaves the current profile and monitor intact. Missing files/plans and runtime access failures are individual operation failures, not structural corruption.
2. Suspend old monitoring and wait for its in-flight operations to finish.
3. Restore priorities owned by the outgoing profile, retaining failed restoration records as described below. Keep launched applications running and never reopen applications previously closed.
4. On the first activation of a session, try to capture the current power-plan GUID before any power mutation. Retain that baseline through all profile switches and reactivations.
5. Apply the requested power plan, if any and if safe baseline capture succeeded.
6. Request configured graceful closes, subject to both toggles.
7. Launch configured applications that are not already running.
8. Apply priorities to matching live processes, then start periodic discovery for new matches. Ensure processes created during the initial scan are picked up by subsequent scans.
9. Publish Active or Active with warnings, plus per-operation results. A profile remains selected even if all its applicable operations failed; the summary must not imply successful application.

Same-profile activation follows this sequence again: one-time actions are retried, applications are not duplicated, and the original power baseline is retained. It does not stack restoration snapshots.

Deactivate stops monitoring and restores tracked priorities and the session power baseline. It leaves applications as they are. If cleanup is incomplete, display Inactive — restoration pending and retain retryable records. Further Deactivate retries cleanup; do not continuously fight other applications with automatic restoration retries. A new activation may proceed with warnings while preserving pending original baselines.

## 6. Safe application behavior

### Launching

Launch only the explicitly configured executable, passing arguments as arguments without a command shell. Do not interpret arguments as scripts, commands or environment expansions. Validate any working directory. Arguments may cause the target application to perform work; show them in the editor/import preview.

If a verified matching process is already running, skip launch irrespective of its arguments. If no match is found but access restrictions prevent a reliable duplicate check, skip launch and warn rather than create a possible duplicate. Do not close unrelated processes or launch dependencies implicitly. Do not promise singleton behavior against applications launched externally at exactly the same time.

### Graceful closing

Take a snapshot of eligible, exact-path process identities at the close step. Request closure once per eligible process using the ordinary Windows close mechanism, such as `CloseMainWindow`. Never kill, terminate a process tree, use `taskkill`, dismiss save prompts, simulate confirmation clicks or repeatedly force a window to close. Recheck the global veto before each request; enabling it cancels requests not yet sent.

Use an asynchronous, shared close-stage observation deadline of 5 seconds, not 5 seconds per process. A no-window application, rejected request, open save dialog or process still alive at the deadline is left running with a warning. A successful close request is not proof of process exit; report “request sent / still running” separately from “exited.” Continue independent operations after the deadline. Apps without a usable main window are unsupported for automatic closing in v0.1.

Leaving a profile never closes its launched applications. Closing applies only to explicit Close rules in the incoming profile. No automatic undo of launch/close actions is promised.

## 7. Priority monitoring and restoration

Maintainer decision (2026-12-01): remove High rather than limiting it to one process. AboveNormal is the maximum configurable priority. High and Realtime are unsupported in the editor, shared validation and native writes. If the original native priority is High or Realtime, skip priority mutation because that baseline cannot be restored using supported writes. Existing JSON containing High is rejected and preserved for explicit repair; never silently downgrade it. This follows [Microsoft scheduling guidance](https://learn.microsoft.com/en-us/windows/win32/procthread/scheduling-priorities) on reserving High for time-critical work.

Use a cancellable background scan, initially every 2 seconds, only while a profile is active. No busy loop or UI-thread enumeration. Cache already processed identities; dispose handles. On an accessible stable test process, apply the rule by the end of the next completed scan. Short-lived processes that exit between scans may be missed.

Before the first successful change to an identity, capture its current priority. If reading that priority fails, do not write. If the requested priority already matches, no restoration ownership is required. Once changed, preserve the original baseline until restoration succeeds or that identity exits; never overwrite it with SetupSwitch's own applied value.

Restore the outgoing baseline before applying incoming rules, including when both profiles target the same executable. If restoration fails and a new priority can safely be applied, retain the earliest unresolved baseline and record the failure; do not replace it with the outgoing profile's desired priority. If a failed native write has an uncertain outcome, retain a conservative restoration obligation and verify when possible.

On restoration, use the captured value, never assume Normal. If the process exited, discard its record as no longer applicable. If its PID was reused, discard the stale record without modifying the replacement. If access is denied or identity verification is temporarily unavailable, retain the record for later cleanup attempts and report it.

Monitoring discovers new identities and applies each rule once after a successful application. It does not continuously overwrite a manual priority change to the same live identity; explicit reactivation reapplies. A failed operation may retry on a subsequent scan, with warnings deduplicated and retries bounded/backed off for persistent denial. Deactivation still restores the original captured baseline even if another tool manually changed priority in the meantime; document that behavior in help.

## 8. Power baseline and recovery

Enumerate actual Windows power plans and store their GUIDs, not translated names or assumed stock identifiers. Never create, delete or edit plans or individual settings. “Leave unchanged” skips power mutation on that activation; switching to it does not restore the session baseline early.

Capture the baseline before the first profile's power operation, even if that profile chooses Leave unchanged. For A → B → C → Deactivate, restore the plan from before A. External manual plan changes during the active session do not replace that baseline. On Deactivate or Exit, restore it if SetupSwitch successfully changed power during the session; if it never changed power, do not overwrite a manual change.

If baseline capture fails, skip power mutations for that session and report the limitation; other actions proceed. Retry baseline acquisition only after deactivation ends that session. If a requested plan is missing, leave the current plan in place and warn. If the baseline plan was deleted or restoration fails, do not invent a fallback; keep a pending restoration record and expose retry status. Do not replace a pending baseline on a subsequent activation. Clear baseline state only when no owned power change remains unresolved.

Normal explicit Exit attempts restoration before releasing resources; use a bounded overall cleanup budget (default 10 seconds) and report/log outstanding failures. Tray window closure is not Exit. Windows logout/shutdown cleanup is best effort within OS limits.

Abrupt process termination, a crash or power loss cannot guarantee restoration. v0.1 keeps restoration state in memory and does not replay process changes across restarts. A minimal clean-exit marker may warn after an interrupted session, but must never trigger guessed restoration. On the next launch, treat the then-current plan as the next session's baseline. Durable crash recovery is outside v0.1; disclose this limitation.

## 9. Startup, tray and hotkeys

- Windows startup is opt-in and per user. Use a user-level startup registration pointing to the installed executable with an internal startup flag. Disabling it removes only SetupSwitch's own entry. No administrator access or scheduled privileged task.
- An enabled startup registration launches minimized to tray and activates the designated existing default once. With a missing/invalid default, remain inactive and report the problem. A normal interactive launch opens the main window without automatic activation.
- Enforce one instance per user/session. A second interactive launch focuses the existing instance and exits; a startup launch finding an existing instance exits without activation. Startup registration and shortcut handling must not create duplicate monitors.
- Allow one optional global hotkey per profile. Validate combinations and conflicts inside the app; register with Windows to detect external conflicts. Reject bare keys, Windows-key combinations, Alt+F4 and F12, and treat registration refusal as authoritative.
- A failed hotkey registration leaves that binding inactive, identifies the conflict and allows editing; other bindings work. Use no-repeat behavior and transition serialization. On edit, preserve the old binding if the replacement cannot be registered. Unregister on profile deletion and exit. No keyboard hook/keylogging.

## 10. JSON import/export validation

Import is configuration review, never execution. Parse using System.Text.Json with no polymorphic type loading. Schema v1 accepts only known fields and known enum values. Reject unsupported versions, duplicate JSON properties, malformed GUIDs/colors/hotkeys, blank names, duplicate IDs within a file and duplicate normalized paths within a profile. No partial persistence of an invalid file.

Initial bounds: 1 MiB per import, nesting depth 16, 100 profiles per library/import, 100 rules per profile, 80 characters per profile name, 32 per icon ID, 1,024 per path and 4,096 per arguments string. Enforce these consistently in editor, importer and storage. Reject control characters in names/paths and null characters everywhere. Paths must be absolute local drive paths to `.exe` files; no URLs, UNC paths, shell commands or relative execution paths. Unknown built-in icon IDs use a visibly reported default icon.

Validate structure first, then preview machine-specific availability. Missing executable files, working directories and power-plan GUIDs are visible portability warnings; allow saving such profiles for repair, but activation skips unavailable operations. Display actions, arguments, close permission and requested priorities before confirmation.

On confirmed import, add profiles as copies with new GUIDs; never overwrite existing profiles. Resolve name collisions with a visible “(imported)” suffix. Keep requested hotkeys visible in the preview but leave imported hotkeys unassigned until the user chooses them locally. Do not change startup, default profile, global closing veto or active profile. Keep per-profile close permission as imported, prominently shown. Cancellation changes nothing.

Export uses the same versioned schema and excludes machine settings, runtime PIDs, captured priorities, power baseline and logs. Preserve profile semantics and order; warn that local paths and arguments may reveal personal data. Export does not activate anything. Round-trip testing compares profile semantics before the deliberate new-ID/unassigned-hotkey import transformation.

## 11. Partial failures, logging and resource behavior

Represent each operation as succeeded, skipped, warning or failed with a reason. Do not mark refused actions as successful. Continue independent work where safe; never attempt a whole-profile rollback that could relaunch or terminate applications. Configuration errors reject before side effects; runtime failures produce an honest partial result. Pending restoration remains visible separately from the active profile's results.

Activity entries include time, profile, action, safe target description and outcome. Bound logs (initially 1,000 in-memory entries and 5 MiB rotating local files); deduplicate repeated monitoring warnings. Do not log full argument strings or secrets by default. Storage failures retain the previous valid configuration and display an actionable error.

Target low idle overhead: one monitor, no scan while inactive, bounded memory/logs and responsive UI. Release target on a documented Windows 11 x64 reference PC: under 1% average total CPU while tray-idle with monitoring active over 5 minutes, and under 150 MiB private working set after warm-up with 20 profiles/100 active rules. Record hardware, build, process count and measurement method. These are engineering targets to measure, not claims of achieved performance or guaranteed FPS/power savings.

## 12. Acceptance criteria and required verification

| ID | Scenario and observable pass condition |
| --- | --- |
| AC-01 | CRUD persists across restart; duplicates get new IDs and no hotkey; active edit waits for reactivation; active deletion is blocked. |
| AC-02 | Activation from window, tray and hotkey enters the same serialized coordinator; repeated requests cannot produce overlapping transitions or monitors. |
| AC-03 | With initial power plan P0, activate A/P1, B/P2 and C/unchanged: P2 remains until Deactivate restores P0. Same-profile activation never resets P0. |
| AC-04 | Failed baseline read causes zero power writes, while launch/priority work continues. Missing destination/baseline plans produce warnings without fallback creation. |
| AC-05 | A process initially BelowNormal changed to AboveNormal returns to BelowNormal on switch/deactivation/normal exit. A shared target restores before the next profile writes. |
| AC-06 | A process exiting and a new process reusing its PID never receive the old identity's restoration. Identity verification failure produces no unsafe write. |
| AC-07 | A failed restore remains pending; a later transition does not replace the original baseline. Retry succeeds or exit/PID mismatch retires the record correctly. |
| AC-08 | New matching processes receive priority by the next completed scan; manual app close/reopen does not trigger launch/close actions. Stale monitor callbacks after deactivation perform no writes. |
| AC-09 | Either closing veto prevents all close requests. An explicit matching app receives at most one request per activation; unsaved-work prompts remain untouched and no termination API is called. |
| AC-10 | Close refusal, no main window and timeout leave the target running with a truthful warning; independent launches and power operations continue. |
| AC-11 | Existing exact-path app is not duplicated. Same-basename app at another path is untouched. Invalid path/access denial is reported; arguments never enter a command shell. |
| AC-12 | One failed operation produces Active with warnings and accurate per-operation results; unrelated successful actions remain applied. Invalid structure preserves the old active profile. |
| AC-13 | Window close leaves tray/monitor running. Deactivate stops monitoring; Exit attempts restoration within its budget, unregisters hotkeys and disposes resources. |
| AC-14 | Startup opt-in starts minimized and activates a valid default once. Disabled/missing-default/second-instance cases follow section 9 without duplicate activation. |
| AC-15 | Duplicate/internal/external hotkey conflicts are reported; failed replacement preserves the previous binding; key repeat cannot queue repeated activations. |
| AC-16 | Invalid/oversized/version-mismatched import makes no changes. Valid import requires preview/confirmation, adds copies and causes zero launches, closes, power writes or registrations. |
| AC-17 | Export/import preserves supported profile semantics under documented ID/hotkey remapping; unavailable machine targets remain visible for repair. |
| AC-18 | Interrupted configuration write preserves last valid data. Corrupt input is preserved and reported. Logs remain bounded and omit raw arguments by default. |
| AC-19 | Normal-user denial tests pass without elevation. A crash is disclosed as lacking guaranteed restoration; restart never replays stale PID state. |
| AC-20 | Dark UI, all three application pickers, activity/settings flows and documented idle measurements pass on Windows 11. No internet is required at runtime. |

Use xUnit with fake platform adapters and a controllable clock for transitions, timeouts, monitoring, PID reuse, restoration and validation. Run Windows integration tests only against disposable helper applications and test-owned settings. Tests that change the real power plan or startup registration require an explicitly opted-in local run with cleanup. Manual testing covers tray, real hotkey conflicts, save dialogs, startup/login and Windows shutdown limitations. CI builds/tests but does not manipulate the developer's desktop.

## 13. Explicit exclusions

Maintainer mapping-table revision (2026-12-03): replace separate per-display editors and the fallback checkbox with one table: current-profile condition, target profile, connecting display. Conditions are a specific saved profile, Every other active profile, or No profile active. Evaluate specific profiles before the remaining-profile condition for that display, independent of row order; remaining active profiles excludes the inactive state. Allow one condition/display pair, up to 100 specific sources plus one remaining and one inactive condition per display, with at most 32 displays. Persist the existing grouped display-rule structure with additive optional `inactiveProfileId` (null by default) and `fallbackIncludesInactive` (true by default for old-file compatibility). New table saves set fallbackIncludesInactive=false and use inactiveProfileId explicitly. Loading legacy fallback rules displays separate remaining/inactive rows to preserve behavior without writing or activating anything. Remove all rows and save to disable automation. Profile deletion removes affected rows, retaining unrelated drafts; failed persistence changes no running rules. This revision supersedes the earlier fallback checkbox/per-display-editor descriptions below. Existing stable-arrival, conflict-consumption, initial-baseline, busy and no-replay protections remain unchanged.

Maintainer launch-screen extension (2026-12-03): each application rule may store an optional `targetDisplayPath` (null = Unchanged), selected from locally known displays. This is a narrow exception for initial application-window placement, not display-layout/resolution changes. The option only applies to Action=Launch when SetupSwitch starts a new process; existing exact-path processes remain untouched. After direct launch, observe only that process through its retained launch handle, wait up to five seconds for one visible unowned window and request placement once in the selected active monitor's work area, preserving size, focus and Z order. Skip missing/ambiguous displays/windows, child-launcher handoffs and minimized/maximized/borderless windows with explicit partial outcomes. Do not retry continuously or restore window positions at profile exit. Applications can override placement later. Imported profiles preserve this machine-specific preference with a review warning; import itself performs no window operations. Old schema-v1 rules default to Unchanged. Validate identities as bounded Windows display paths. Native implementation follows [EnumDisplayDevices](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-enumdisplaydevicesa) and [SetWindowPos](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-setwindowpos); no forceful focus or display configuration APIs are used.

Multi-display extension (2026-12-03): support up to 32 enabled display rules, one per case-insensitive device identity, each with its own source-profile mappings and fallback. Keep legacy settings.displayRule as the first rule and an optional additionalDisplayRules array (default empty) for remaining rules, preserving existing configurations. UI rule editors retain unsaved changes while switching; Save settings atomically saves all enabled rules. Each saved display has independent connection state, while all decisions for one observation use the same pre-transition active profile. Consume all arrivals before acting: equal requested targets coalesce into one activation, differing targets cause no activation and a bounded Activity warning. Do not retry conflicting arrivals on later scans. A normal monitor reconnecting after an HDMI switch can therefore activate its own rule; this is arrival behavior, not an action on TV disconnection. Profile deletion removes affected references across every rule. This supersedes the earlier single-selected-display limit below.

Maintainer scope extension (2026-12-03, implemented with focused tests; live end-to-end acceptance pending): optional activation of an existing profile when Windows detects a specifically selected display becoming active, for switching between a monitor and a television through an HDMI switch. This narrowly supersedes the HDMI-detection/automatic-trigger exclusion below; it does not authorize changing display settings or building a general automation engine. The feature starts disabled, identifies the selected display from Windows device identity rather than display number, waits for stable detection, activates once per connection transition, and skips reactivation of an already active target profile. Disconnect does nothing. Establish the initial display state without activation when starting the app or enabling/editing the rule. Use the existing serialized coordinator and all existing closing, priority and restoration protections. Do not retry a busy activation later without a new connection event. Missing or ambiguous identities must not trigger activation. Keep this machine-specific setting out of profile exports/imports. Hardware detection across the maintainer's HDMI switch must be verified before claiming compatibility.

One selected-display rule is supported initially: settings.displayRule is null/off or contains devicePath and profileId. Old schema-v1 files without this additive property load with the rule disabled; older application builds may reject files saved by this newer build, so retain a backup before downgrading. A rule must reference existing profiles and a bounded Windows display device path; never match a friendly name alone. Save settings explicitly enables/edits/disables the rule without immediate activation. Automatic discovery runs off the dispatcher at most once per second while the saved rule is enabled; two seconds of consistent presence or absence establish stable state. With automation disabled, startup/display-change/resume notifications schedule only three bounded refresh observations, rather than continuous polling. Manual refresh is also available. Read failures, resume notifications, rule changes and observation gaps longer than ten seconds reset the activation baseline. Display changes request the ordinary activation sequence, including launch/close actions subject to all existing vetoes. Imported profiles cannot create or change this local rule.

Maintainer extension (2026-12-03): a selected display supports up to 100 source-profile → target-profile mappings and an optional fallback for every other active profile, including no active profile. Evaluate the actual active profile when the connection settles, not the editor selection or the profile at first detection. A specific mapping always takes precedence; a target already active does nothing and must not fall through to the fallback. Without a matching mapping or enabled fallback, do nothing. Reject duplicate source profiles and nonexistent references. profileId remains the fallback target; new optional useFallback defaults to true and mappings defaults to empty for compatibility with existing single-target rules. Disabled fallback uses an empty GUID. Deleting a profile atomically removes affected mappings and clears a matching fallback; disable the entire rule only if no targets remain. No chaining or replay occurs when the resulting activation changes the active profile. Discovery is general and is not hardcoded to the maintainer's TV.

Persistent display history is a separate local versioned file containing only device paths and friendly names. Remember successfully observed displays across disconnect/restart, compare identities case-insensitively and never treat historical presence as a current connection. Show unknown status before a live read or after failure. Retain up to 256 devices/1 MiB without silent eviction; reject duplicate/invalid identities. Write atomically only on metadata changes, preserve corrupt or failed-write files and show errors without preventing live discovery. History discovery/storage must not persist profile edits, enable automation or enter profile exports/imports. Devices never observed while the app runs cannot be promised in the history. Port/driver identity changes may require explicit reselection.

No HDMI detection or automatic triggers; audio/device switching; display resolution, refresh rate, HDR or monitor arrangement; GPU tuning or fan curves; hardware monitoring; individual CPU/boost/sleep settings or plan editing; timers; CLI product surface; scripts/plugins; app restart rules; forced termination; elevated helpers/services; accounts/cloud sync/telemetry; database/web server; cross-platform support; guaranteed crash recovery; packaged-app lifecycle management; automatic updates or custom installer framework. A private startup flag is not a public CLI feature.

Future candidates, without release commitment: HDMI/automatic triggers, audio, CPU power settings, CLI, timers and scripts. Display tuning and GPU/fan features remain not planned. No feature is added merely to support hypothetical future extensions.
