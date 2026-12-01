# SetupSwitch

A Windows 11 desktop utility for user-defined PC profiles. The planned product selects existing power plans, launches or gracefully closes exact-path applications, and applies process priorities. See [SPEC.md](SPEC.md) for behavior and [ROADMAP.md](ROADMAP.md) for sequencing.

Phase 1 provides immutable configuration models, service-level profile CRUD, shared validation and bounded JSON storage with atomic replacement. Phase 2 adds Windows power/process adapters, direct launching, graceful close observation and application discovery. Phase 3 adds the serialized profile coordinator, restoration bookkeeping, priority monitoring and bounded exit cleanup. The WPF executable remains a foundation placeholder and does not yet invoke these services. The profile editor, tray, hotkeys, startup and import/export are not implemented yet.

## Build and test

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

That test restores the original plan in finally, but OS termination can prevent cleanup. It has not been run as part of Phase 2 verification. See [Phase 2 evidence and limitations](docs/phase-2.md).

## Configuration and recovery

The future application composition root will use one ConfigurationStore for %LocalAppData%\SetupSwitch\configuration.json. The placeholder window does not load or write that location. The service validates before writing, flushes a unique temporary file in the same directory, and atomically replaces the primary while preserving its prior valid contents as configuration.json.bak. Cancellation before commit leaves the old file intact. Filesystem durability still depends on the OS and storage device.

Corrupt files are left untouched. A valid backup is returned with BackupAvailable, an explicit recovery warning, and saving is blocked. Until the recovery UI is implemented, close the application, copy the damaged primary to a diagnostic location, then copy the reviewed valid backup to the primary path. A missing primary with an existing backup also requires review. Never delete the only valid copy.

Schema v1 rejects unknown/missing fields, duplicate properties, unknown enum values, invalid IDs and structural bounds violations. Unavailable machine targets remain valid for later repair. Unknown icon IDs yield a warning and must display the default icon in the future editor. Built-in IDs are profile, game, work, media and leaf. Hotkeys currently accept Ctrl/Alt/Shift modifiers with letters, digits or F1–F24; Windows-key combinations and Alt+F4 are excluded. Native registration conflict handling comes in Phase 5.

Configuration contains no process IDs or restoration snapshots. Runtime executable matching requires verified exact paths; lexical normalization cannot resolve filesystem aliases. Graceful close refusal and unsaved-work dialogs are left alone. v0.1 will not guarantee restoration after crashes, forced termination or power loss. Resource and energy savings have not been measured.

The coordinator retains the power plan from before first activation across switches and reactivation. It retains original priorities until restoration succeeds or the original process exits. Manual priority changes are not continuously overwritten, but deactivation restores the captured original. Failed cleanup stays visible and Deactivate retries it. Exit has a ten-second caller budget and reports incomplete cleanup instead of promising restoration after a blocked OS operation.

See [Phase 3 evidence and state contract](docs/phase-3.md) for the 102-test deterministic result, cancellation behavior, monitoring limits and the upcoming UI's status fields.

## Development

Read [AGENTS.md](AGENTS.md) before changes. Dependencies are App → Core + Windows, Windows → Core; Core has no UI or Windows dependency. [Phase 1 evidence](docs/phase-1.md) records toolchain decisions, validation and pending checks. Licensed under [MIT](LICENSE).
