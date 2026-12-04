# SetupSwitch

A Windows 11 desktop utility for user-defined PC profiles. The planned product selects existing power plans, launches or gracefully closes exact-path applications, and applies process priorities. See [SPEC.md](SPEC.md) for behavior and [ROADMAP.md](ROADMAP.md) for sequencing.

Phase 1 provides immutable configuration models, service-level profile CRUD, shared validation and bounded JSON storage with atomic replacement. Phase 2 adds Windows power/process adapters, direct launching, graceful close observation and application discovery. Phase 3 adds the serialized profile coordinator, restoration bookkeeping, priority monitoring and bounded exit cleanup. Phase 4 adds the dark Overview, Profiles, Activity and Settings interface, profile editing and application pickers, activation controls, closing permissions and bounded activity logs. Phase 5 now adds tray controls and one instance per user/session. Closing hides the window and keeps the session running; use Exit SetupSwitch or tray Exit to attempt restoration and quit. Per-profile global hotkeys are implemented with conflict reporting and replacement rollback; native manual verification remains pending. Optional per-user startup and default-profile activation are implemented; real login verification remains pending. Settings includes reviewed import-as-copies and saved-profile export; live dialog checks remain pending.

## Install without a terminal

The **Profiles** tab combines the profile overview and editor. Select a card and choose **Edit profile**, or create a new profile. From six profiles onward the overview uses two columns; drag cards to change their saved order. The session summary is compact, and Activate/Deactivate are shown only in the profile area.

While editing, switch freely between profiles: each keeps its own unsaved draft, marked **Unsaved** in the sidebar. **Save profile** saves only the current draft and stays in the editor. **Save all profiles** saves all changed/new drafts together and returns to the overview; errors retain every draft. **Back to profiles**, tab departure, Reload and explicit Exit warn before discarding unsaved changes. Closing the window normally only hides it to the tray and retains drafts. Unsaved drafts are in memory and do not survive a crash. Saving profile changes does not reactivate an active profile.

The preview installer is **SetupSwitch-0.1.0-preview-win-x64-Setup.exe**. Double-click it, follow the wizard, then open **SetupSwitch** from the Start menu. An optional desktop shortcut is offered. No .NET download, command line or administrator access is required on Windows 11 x64. Startup stays off unless you enable it in the app.

Use **Exit SetupSwitch** before updating or uninstalling; closing its window only hides it. Uninstall through Windows Settings → Apps → Installed apps. Your profiles are kept for a later reinstall. The uninstaller removes a startup entry only if it points to this installation.

The installer is currently a local, unsigned preview under `artifacts/installer`, not a published download. Windows may show an unknown-publisher/reputation warning; code signing and release acceptance remain pending. A public download can be added when a release is explicitly approved. Installer install/update/uninstall flows still require manual verification.

## Optional TV/display activation

In **Settings → Automatic display activation**, use **Add mapping**. Every row has three columns: **Current active profile → Activate profile → If this monitor connects**. Select a saved source profile, the target profile and a known monitor/TV, then **Save settings**. Use **Refresh connected displays** while a new display is connected to add it to the monitor list. The mappings stay local to this PC and are excluded from profile import/export.

The source dropdown also offers **Every other active profile** and **No profile active**. A specific source-profile mapping always wins for that monitor, even when the fallback row is listed first. Every other active profile does not include the inactive state; add a separate No profile active row if wanted. Each monitor may have its own mappings, one remaining-profile fallback and one inactive-state target. Duplicate condition/monitor pairs are rejected. Existing fallback rules are displayed as two rows where needed to retain their previous active/inactive behavior.

For an HDMI switch, add rows for both the TV and your usual monitor. For example, Idle → Entertainment TV → TV, Steam Gaming → Steam TV Gaming → TV, Every other active profile → Entertainment TV → TV, and Every other active profile → Idle → Desk monitor. Up to 32 monitors and 100 specific-profile mappings per monitor are supported. Simultaneous arrivals requesting the same target activate it once; conflicting targets produce no activation and an Activity warning. Remove unwanted rows with **Remove selected mapping**; remove all rows and save to disable automation.

SetupSwitch remembers detected displays locally in `display-history.json` beside your configuration. Devices remain selectable after disconnecting or restarting; the list marks them Connected, Not connected, or Connection not checked. Startup and Windows display-change notifications refresh the history even with automation off; **Refresh connected displays** checks it manually. History contains only device paths and display names, is excluded from profile exports, and never enables a rule. Up to 256 identities are retained without evicting old entries; a full or unreadable history produces a visible message. A corrupt file is preserved, and current discovery still works. Very short connections and devices connected only while SetupSwitch is closed may not be recorded.

After saving, leave the current connection stable for a few seconds. Switch away, wait a few seconds, then reconnect the TV: the saved profile is requested once after a stable arrival. Its configured application, power and priority actions can run, including graceful closing only when both existing closing permissions allow it. Starting the app, saving the rule, or waking the PC establishes a baseline without activating it. Disconnecting does nothing, and an already active target profile is not reapplied. Remove the corresponding mapping rows and save to stop watching that display.

If the app is busy when the connection settles, that activation is skipped rather than queued. Missing/ambiguous identities or read failures suppress activation; after recovery, a fresh stable disconnect/reconnect is required. Changing the cable port or graphics hardware can change the Windows device identity: refresh and reselect the display if needed. The native reader recognized the Samsung monitor and TCL television; the full automatic HDMI-switch flow still needs manual acceptance.

The new optional `settings.displayRule` field defaults to off when reading older configuration files. Older SetupSwitch builds may reject configuration saved by this version; preserve a backup before downgrading.

## Developer build and test

Application rules also offer **Screen · Launch**: choose **Unchanged** or a known monitor/TV. Save the profile, then activate it with Action set to Launch. The screen preference applies once to a newly started application's single normal window. An already-running application is neither duplicated nor moved. Disconnected screens, launcher handoffs, multiple windows and minimized/maximized/borderless windows leave placement unchanged and produce an Activity warning. The app may appear briefly on its default screen before moving or override the position later. Use Settings' display refresh to discover screens; imported monitor identities may need reselection on another PC. Display resolution and layout are not changed.

Install the Windows x64 **.NET SDK 10.0.404**, pinned in global.json. A runtime alone is insufficient. From the repository root:

~~~powershell
dotnet restore SetupSwitch.sln
dotnet build SetupSwitch.sln --no-restore
dotnet test SetupSwitch.sln --no-build
dotnet run --project src/SetupSwitch.App
~~~

Restore requires NuGet access. The application has no runtime network dependency. CI uses the same SDK on a Windows runner. Default tests exclude Category=WindowsIntegration and Category=OSChanging via tests.runsettings. Default tests touch only disposable test directories and fake adapters, never host power, priority, startup or hotkeys.

For this workspace's local SDK, use this session setup, then replace dotnet above with .tools/dotnet/dotnet.exe:

~~~powershell
$env:DOTNET_ROOT = "$PWD/.tools/dotnet"
$env:DOTNET_CLI_HOME = "$PWD/.tools/cli"
$env:NUGET_PACKAGES = "$PWD/.tools/nuget"
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:DOTNET_GENERATE_ASPNET_CERTIFICATE = 'false'
~~~

The .tools directory is ignored and not needed when using an installed SDK.

## Local Windows x64 candidate

With the pinned SDK installed, run `./tools/Publish-Candidate.ps1` from PowerShell. For this workspace's SDK, use `./tools/Publish-Candidate.ps1 -Dotnet "$PWD/.tools/dotnet/dotnet.exe"` after the environment setup above.

The script produces `artifacts/win-x64` with SetupSwitch.App.exe, the bundled .NET/Windows Desktop runtime, license notices and SHA256SUMS.txt. Keep the whole directory together; a separately installed .NET runtime is not required. Move an existing candidate elsewhere before rebuilding so stale files cannot enter the new package. Runtime pack restoration needs NuGet access. The build remains untrimmed and uses separate files for WPF compatibility and straightforward inspection.

Publishing and installer compilation share `tools/Test-Candidate.ps1`: it verifies every payload hash, rejects extra files and test dependencies, checks required runtime/license files, and checks the x64 apphost and bundled framework configuration. Run `./tools/Test-Candidate.ps1` to recheck an existing candidate, or pass `-PayloadPath` for another directory. `./tools/Test-Candidate.Tests.ps1` checks rejection of malformed packages using tiny disposable fixtures. Windows CI runs candidate creation/validation and these rejection checks after the application tests. These checks do not launch or install the application and do not replace clean-machine acceptance. Checksums detect changes against the manifest; they do not authenticate a publisher.

Launch SetupSwitch.App.exe normally, without administrator privileges. This is a local test candidate, not an approved release: real login/logout, hotkey, full desktop, performance and clean-machine checks remain pending in ROADMAP.md. Building it does not install startup entries or activate profiles. Nothing is uploaded or published.

To wrap the candidate in the wizard installer, use Inno Setup **7.1.1** and run `./tools/Build-Installer.ps1 -Compiler 'C:/path/to/ISCC.exe'`. It checks the payload hashes before producing the Setup EXE and its SHA-256 file under `artifacts/installer`. Inno Setup is a build-only dependency with a permissive license; it is not required on users' computers. See [Inno Setup](https://jrsoftware.org/inno-setup/downloads) and its license for tool installation. This repository does not implement a custom installer engine or automatic updater.

## Opt-in native verification

The Windows integration suite briefly creates disposable helper windows/processes, changes only helper priorities with restoration, and gracefully closes only helper targets. It also reads existing power plans and application-discovery sources. It never switches the real power plan:

~~~powershell
$env:SETUPSWITCH_INTEGRATION_TESTS = '1'
try {
    dotnet test SetupSwitch.sln --no-build --settings tests/integration.runsettings
} finally {
    Remove-Item Env:\SETUPSWITCH_INTEGRATION_TESTS
}
~~~

Helpers receive a cleanup signal in finally and self-exit after 30 seconds if the test host is interrupted; no forced termination is used. OS interruption can leave temporary fixture files. The distinct real power-plan test is excluded above and requires deliberate local opt-in, two existing plans and a machine where temporary switching is acceptable:

~~~powershell
$env:SETUPSWITCH_POWER_TESTS = '1'
try {
    dotnet test SetupSwitch.sln --no-build --settings tests/power.runsettings
} finally {
    Remove-Item Env:\SETUPSWITCH_POWER_TESTS
}
~~~

These tests restore the original plan in finally, but OS termination can prevent cleanup. Direct round-trip and coordinator switch/reapply/unchanged/deactivate/Exit checks have passed locally; see ROADMAP.md for dated evidence. See [Phase 2 evidence and limitations](docs/phase-2.md).

## Configuration and recovery

The application uses one ConfigurationStore for %LocalAppData%\SetupSwitch\configuration.json. Saving profiles or settings writes that location; opening the app does not automatically activate a profile. The service validates before writing, flushes a unique temporary file in the same directory, and atomically replaces the primary while preserving its prior valid contents as configuration.json.bak. Cancellation before commit leaves the old file intact. Filesystem durability still depends on the OS and storage device.

Corrupt files are left untouched. A valid backup is returned with BackupAvailable, an explicit recovery warning, and saving is blocked. The Settings page explains recovery and offers Reload. Close the application, copy the damaged primary to a diagnostic location, then copy the reviewed valid backup to the primary path. A missing primary with an existing backup also requires review. Never delete the only valid copy.

Schema v1 rejects unknown/missing fields, duplicate properties, unknown enum values, invalid IDs and structural bounds violations. Unavailable machine targets remain valid for later repair. Unknown icon IDs yield a warning and display the default icon in the editor. Built-in IDs are profile, game, work, media and leaf. Hotkeys currently accept Ctrl/Alt/Shift modifiers with letters, digits or F1–F24; Windows-key combinations, Alt+F4 and F12 are excluded. Windows registration refusal is reported; use a different combination.

Configuration contains no process IDs or restoration snapshots. Runtime executable matching requires verified exact paths; lexical normalization cannot resolve filesystem aliases. Graceful close refusal and unsaved-work dialogs are left alone. v0.1 will not guarantee restoration after crashes, forced termination or power loss. Resource and energy savings have not been measured.

The coordinator retains the power plan from before first activation across switches and reactivation. It retains original priorities until restoration succeeds or the original process exits. Manual priority changes are not continuously overwritten, but deactivation restores the captured original. Failed cleanup stays visible and Deactivate retries it. Exit has a ten-second caller budget and reports incomplete cleanup instead of promising restoration after a blocked OS operation.

See [Phase 3 evidence and state contract](docs/phase-3.md) for the 102-test deterministic result, cancellation behavior, monitoring limits and the coordinator status fields.

## Development

Read [AGENTS.md](AGENTS.md) before changes. Dependencies are App → Core + Windows, Windows → Core; Core has no UI or Windows dependency. [Phase 1 evidence](docs/phase-1.md) records toolchain decisions, validation and pending checks. Licensed under [MIT](LICENSE).

## Current desktop usage

Create a profile under Profiles, choose an existing power plan or Leave unchanged, and add exact executable rules using Running, Installed, Browse or manual entry. Save, select the profile, then Activate selected. Review Activity for partial outcomes; Deactivate retries pending restoration. Edits to an active profile take effect only on explicit reactivation.

Priorities are Leave unchanged, Idle, BelowNormal, Normal and AboveNormal. High and Realtime cannot be configured or written. Processes whose original priority is High or Realtime are left unchanged by priority rules. Legacy JSON containing High is preserved and rejected: back up the file, explicitly change those rules to a supported priority or null, then reload. No automatic downgrade is performed. Windows-directory executables are excluded from application management, including the system copy of Notepad.

See [Phase 4 evidence](docs/phase-4.md) for verified UI flows and remaining manual checks.

## Tray and single-instance behavior

Use the notification-area menu to Open, activate a saved profile, Deactivate or Exit. Tray activation uses the saved definition and keeps unsaved editor changes. Opening SetupSwitch again reveals the existing window without activating anything. If tray creation fails, window close exits instead. See [Phase 5 evidence](docs/phase-5.md) for verified behavior and pending checks.

## Global shortcuts

Enter a combination such as Ctrl+Alt+G in the profile editor and save. Leave it blank to remove the shortcut. Registration conflicts or failed saves retain the previous binding. Shortcuts activate the saved profile and preserve unsaved editor changes. Keyboard repeats and activations during transitions are ignored. Status appears in the editor and Settings; startup conflicts also appear in the main message.

Native hotkey verification is deliberately excluded from normal tests. To opt in on a desktop where Ctrl+Alt+Shift+F24 may be temporarily reserved:

~~~powershell
$env:SETUPSWITCH_HOTKEY_TESTS = '1'
try {
    dotnet test SetupSwitch.sln --no-build --settings tests/hotkeys.runsettings
} finally {
    Remove-Item Env:\SETUPSWITCH_HOTKEY_TESTS
}
~~~

The fixture uses only its own message window and registrations, sends no keystrokes, and cleans up in finally. The native registration/conflict/cleanup check has passed locally; see ROADMAP.md. Real held-key and hidden-window checks remain pending. Existing F12 configurations must be backed up and explicitly repaired before loading; F12 is reserved by Windows for debugging.
## Windows startup

Launch the installed SetupSwitch.App.exe, select a default profile in Settings, enable Start with Windows, and save. Login starts in the tray and applies the saved default once. Ordinary launches only open the window. Save with the checkbox cleared to disable startup.

Startup status reports missing/moved executable paths and registration failures. If registration is incomplete, the preference may already be saved; correct the reported problem and save again. A disabled saved preference prevents automatic activation even if Windows could not remove a stale entry. Development launches through dotnet cannot enable startup. Actual login behavior still requires manual verification; see the Phase 5 evidence above.

During Windows logout/shutdown, SetupSwitch starts best-effort cleanup without blocking logout or prompting to save drafts. Windows may end the process before restoration finishes. Use explicit Exit and wait for it to finish before logging out when restoration matters.

## Measuring desktop resource use

`tools/Measure-Desktop.ps1` samples an already running process without changing its state. Obtain its PID from Task Manager's Details tab, configure the intended workload yourself, minimize it to the tray, and then run:

~~~powershell
./tools/Measure-Desktop.ps1 -TargetProcessId 1234 -Scenario Active -ProfileCount 20 -ActiveRuleCount 100 -BuildLabel 'Release candidate' -OutputPath artifacts/performance-active.json
~~~

Replace 1234 with the actual PID. The default is 30 seconds of warm-up followed by at least five minutes of sampling. Scenario and profile/rule counts are declarations, not automatically verified. Use only a deliberately prepared workload; the script does not activate a profile or alter power, priority, startup or hotkeys. It records CPU normalized across logical processors, resident private working set, handles, host process count and machine/build details. It refuses to overwrite an existing report and aborts if the process exits. Do not equate private working set with committed private bytes or treat a short inactive run as the active release target.

For a reproducible workload without applying real settings, build the solution in Release and run `./tools/Measure-SafeWorkload.ps1`. It uses the existing test helper, real WPF window and native process discovery with 20 test-owned profiles and 100 deliberately unmatched priority rules. All mutation adapters reject writes; startup/hotkeys are unassigned. The runner verifies the active rule count, hides the window, performs the default warm-up/five-minute measurement, signals graceful cleanup, then checks at least 150 scans and zero mutation attempts. It uses a fresh directory under `artifacts/performance-active` and never writes your real configuration. The workload cancels after eight minutes, but a blocked native call or cleanup dialog can still prevent exit; the runner reports that failure instead of terminating the process. Set DOTNET_ROOT as shown above when using the local SDK.

Add `-DisplayMonitoring -OutputDirectory artifacts/performance-displays` to include real read-only Windows display discovery and 32 enabled, deliberately unmatched display rules. The runner additionally requires at least 150 display reads without discovery failures. The performance window starts transparent without activation and is hidden after initialization; no mouse/keyboard automation is used. This measures steady-state observation and local history, not actual HDMI switching, successful matched process mutations or every installed-app workload. Choose a new output directory for each run.

This is a safe unmatched-rule test workload, not proof of performance while managing live targets or running the installed executable. Raw reports include the workload description and assembly hashes; keep those limitations alongside any measurements.

## Import and export

In Settings, choose **Import profiles…** and select a SetupSwitch profile export. Review each profile's actions, closing permission, arguments, priority, power plan and availability warnings, then choose **Import copies** or **Cancel**. Copies receive new IDs and unique names; imported shortcuts remain unassigned. Import leaves the active profile, unsaved editor changes and local settings intact. Missing targets can be saved for later repair.

While availability is being checked, the status area shows progress and **Cancel import checks**. Cancellation discards the pending import; a file check already in progress may need to finish before the app is ready for another import.

**Export saved profiles…** writes all saved profiles to a separate JSON file, excluding local settings and unsaved edits. Paths and arguments may reveal personal data: inspect the file before sharing it. Import/export does not activate profiles. The native import picker, visible preview warnings and Cancel flow have desktop smoke coverage; full keyboard, confirmed import and export checks remain pending.

## Isolated installer lifecycle checks

After preparing artifacts/win-x64 with Publish-Candidate.ps1, run `./tools/Test-InstallerLifecycle.ps1 -Run` to opt in. This requires the pinned Inno Setup compiler and a Windows desktop session. It compiles a test variant with unique installer identity, installation directory, shortcut names, mutex and startup-value name. It installs, upgrades and uninstalls only that variant, temporarily writes only its test startup value, and never starts the installed application. Logs and results remain under a fresh artifacts/installer-lifecycle-* directory. Existing user profiles are checked for unchanged content.

The fixture checks install files/shortcuts, mutex-based update/uninstall refusal and owned versus unrelated startup cleanup. It does not replace clean-machine, interactive installer, older-version upgrade or login/logout acceptance. An interrupted script can leave its test installation behind; use the test variant's uninstaller recorded in its artifact directory, never the production installation's uninstaller.
