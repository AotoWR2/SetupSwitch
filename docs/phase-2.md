# Phase 2 implementation evidence

Recorded 2026-12-01 on Windows build 10.0.26200.0, using the pinned SDK 10.0.404.

## Implemented

- Power-plan enumeration, active GUID reading and existing-plan selection through PowrProf. No plan creation, editing, deletion or fallback. Allocated GUID memory is freed. Native error codes are reported. The future coordinator must capture and preserve the session baseline before calling the setter.
- Process discovery checks current user SID and interactive session, full image path, creation time, self exclusion and critical-process status. Unreadable targets make discovery incomplete, which blocks uncertain duplicate launches. Known other-user/session or critical targets are excluded.
- Priority reads and writes open one safely owned handle, verify identity/eligibility/path, read the current value, then write on that handle. Realtime and unsupported original priorities are rejected. Failed writes retain the captured value and conservatively report possible mutation. Original-baseline ownership and restoration retries remain Phase 3.
- Direct executable launch uses UseShellExecute=false and preserves the literal argument string. Exact-path existing processes prevent launch; incomplete scans, invalid paths or unavailable files/directories skip safely. Arguments are absent from result messages.
- A Core close stage snapshots exact-path identities, checks both closing controls, sends at most one WM_CLOSE request per identity and observes a shared five-second deadline. Refusal, no usable main window, ambiguous main windows and unverified exit produce warnings. The native adapter never terminates processes or dismisses dialogs.
- Running-app discovery, manual executable/shortcut selection and best-effort installed discovery from HKCU/HKLM App Paths (both registry views) and Start Menu shortcuts. IShellLink reads local targets without calling Resolve or executing shortcuts. Indirect, packaged, invalid and unavailable targets are reported. Discovery is cancellable and bounded by entry/depth limits.

No new NuGet dependencies. The existing test project now targets net10.0-windows and uses the framework's Windows Forms runtime for disposable helper windows. Its executable entry point serves only integration fixtures; VSTest continues to discover the same test assembly. Core retains no Windows/WPF dependencies.

## Verification actually performed

Using the local SDK/cache described in README:

~~~text
dotnet restore SetupSwitch.sln
  Succeeded.
dotnet build SetupSwitch.sln --no-restore
  Succeeded: 0 warnings, 0 errors.
dotnet test SetupSwitch.sln --no-build
  Passed: 68. Failed: 0. Skipped: 0.
SETUPSWITCH_INTEGRATION_TESTS=1
dotnet test SetupSwitch.sln --no-build --settings tests/integration.runsettings
  Passed: 10. Failed: 0. Skipped: 0.
Remaining test helper processes: 0.
~~~

Default tests exclude both WindowsIntegration and OSChanging categories. Both integration categories also require their environment opt-in even if the test filter is overridden.

Deterministic evidence covers unchanged baselines on denied reads, uncertain writes, unsupported priority values, changed PID/creation/path/user/session, critical/self exclusion, exited/unreadable targets, query failure versus genuine missing PID, handle disposal, cancellation, exact-path duplicate checks, same-basename isolation, literal argument forwarding, unavailable files, both closing vetoes, veto changes during a stage, one shared virtual-time deadline and missing power destinations. Fake-clock timeout tests use no real delays.

Native evidence uses copied test executables in unique temporary directories:

1. Priority changes on a disposable helper restore the captured original in finally; a stale creation time causes no write.
2. An accepting helper exits after one graceful request.
3. A refusing helper remains alive after the shared deadline, with exactly one request.
4. A no-window helper remains alive and reports a warning.
5. Same-basename helpers at different paths remain distinct; an existing exact-path helper is not launched again.
6. Native direct launch preserves quoted arguments, shell metacharacters and unexpanded environment text. This test scopes discovery to the fixture with a fake scan to avoid unrelated host access denials; native full-process discovery is tested separately.
7. Manual, running and installed discovery execute; missing and unsupported targets are reported.
8. A native process handle deliberately opened without set-information rights refuses a write with error 5; the original priority remains unchanged. This tests access denial without editing process ACLs or using elevation.
9. A test-owned .lnk retains its executable, arguments and working directory; non-executable and corrupt shortcuts report warnings.
10. Existing power plans and the active GUID are read without mutation.

The initial helper windows were owned windows because of the fixture's ShowInTaskbar setting. The safe adapter correctly declined to treat them as main windows. The fixture was corrected to provide ordinary unowned top-level windows and the full integration suite was rerun.

## Safety review and limitations

- Reviewed against adapter portions of AC-04–06 and AC-09–11. Coordinator-wide lifecycle and continuous monitoring claims remain pending Phase 3.
- Native declarations request no terminate/all-access/debug privileges, use system-directory DLL resolution and dispose process/token handles. No kill/termination API, shell command construction, startup registration or hotkey registration is present.
- Process enumeration, file/registry/COM work and native operations run off the UI thread. Native calls are synchronous OS calls with cancellation checked between operations; a blocked OS call cannot be forcibly interrupted. The close deadline bounds observation and further requests, not OS scheduler latency.
- WM_CLOSE addresses a window, not a process handle. The adapter holds the verified process handle and rechecks window ownership and process liveness immediately before posting; Windows has no atomic process-handle-plus-window message operation. Ambiguous or disabled main windows are skipped.
- Exact paths are lexically normalized; aliases, hard links and short/long path variants may remain unmatched. Discovery is best effort, does not resolve network/indirect shortcuts, and does not infer a packaged app from a display name.
- There is no guarantee against a separate application externally launching the same executable between duplicate discovery and process creation. Phase 3 serializes SetupSwitch's own actions.
- No result logging is persisted by these adapters. Bounded/rate-limited activity storage and UI presentation remain later-phase work.
- The app remains a placeholder and does not yet compose or invoke these adapters.

## Pending checks

- Real power-plan switch/restore is **not run**. A separate doubly opted-in test is provided; it requires two existing plans, never creates one, and restores the original in finally. Forced OS termination can still prevent cleanup. This pending check keeps the Phase 2 exit gate open.
- Real unsaved-document dialogs, broader third-party applications, disabled/ambiguous main-window behavior and interactive desktop review remain manual checks. A refusing fixture is evidence of refusal handling, not proof of every save dialog.
- Clean-checkout external CI remains pending. No commit, push, release or external service modification was performed.

## Native API references

- [Power scheme management](https://learn.microsoft.com/en-us/windows/win32/power/managing-power-schemes)
- [Process access rights](https://learn.microsoft.com/en-us/windows/win32/procthread/process-security-and-access-rights)
- [Process creation time](https://learn.microsoft.com/en-us/windows/win32/api/processthreadsapi/nf-processthreadsapi-getprocesstimes)
- [Process enumeration and ownership](https://learn.microsoft.com/en-us/windows/win32/procthread/process-enumeration)
