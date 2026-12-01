# Phase 1 implementation evidence

Recorded 2026-12-01.

## Toolchain and dependencies

- .NET 10 LTS, SDK 10.0.404, pinned without roll-forward. Selected the current SDK returned by Microsoft's .NET 10 release metadata, avoiding an older unsupported runtime line. Target frameworks: Core/tests net10.0; Windows/App net10.0-windows.
- SDK downloaded to ignored .tools/dotnet and verified using Microsoft's SHA-512 release hash. The host originally had runtimes but no SDK.
- No production NuGet dependencies. Immutable collections and System.Text.Json come from the framework. No MVVM helper is necessary for the placeholder window.
- Test dependencies pinned: xUnit 2.9.3 (Apache-2.0), xunit.runner.visualstudio 3.1.4 (MIT), Microsoft.NET.Test.Sdk 17.14.1 (MIT). These provide the deterministic test framework and VSTest discovery and are compatible with this build. No production redistribution of test packages.
- Sources: [Microsoft .NET 10 download](https://dotnet.microsoft.com/en-us/download/dotnet/10.0), [release metadata](https://builds.dotnet.microsoft.com/dotnet/release-metadata/10.0/releases.json), [xUnit](https://www.nuget.org/packages/xunit/2.9.3), [adapter](https://www.nuget.org/packages/xunit.runner.visualstudio/3.1.4), [test SDK](https://www.nuget.org/packages/Microsoft.NET.Test.Sdk/17.14.1).

## Verification actually performed

Using the local SDK and workspace-local NuGet cache on this Windows host:

~~~text
dotnet restore SetupSwitch.sln
  All four projects restored.
dotnet build SetupSwitch.sln --no-restore
  Build succeeded. 0 warnings, 0 errors.
dotnet test SetupSwitch.sln --no-build
  Passed: 38. Failed: 0. Skipped: 0.
~~~

The first sandboxed build was canceled by the environment; the approved build outside the sandbox succeeded. The first test run found an overly strict exception-type assertion for nested JSON rejection; corrected it to accept derived JsonException types and reran the full suite.

Coverage includes service CRUD/restart round-trip, immutable snapshot preservation, duplicate ID/hotkey clearing, active deletion rejection, default deletion warning, strict JSON fields/enums, nulls and bounds, lexical path collisions, invalid hotkeys, unknown-icon warnings, atomic replacement with prior-valid backup, failed commit preserving primary and backup, corrupt-file preservation with and without backup, missing-primary recovery, cancellation and oversized files. Tests use disposable directories with cleanup and a failing atomic-commit fake. A fake power adapter is provided for later coordinator tests; no native power implementation is present.

Reviewed project references: App → Core + Windows; Windows → Core; tests → Core. Core references neither WPF nor Windows APIs. File operations run on a worker task and serialize through the store gate; streams are disposed. Immutable definitions contain no runtime restoration snapshots. No activation, launch, close, priority, startup or hotkey mutations are implemented. The service uses one store owner; cross-process coordination belongs to Phase 5 single-instance work.

## Scope and pending evidence

- Service-level AC-01 and persistence portions of AC-18 have deterministic evidence. UI and logging portions remain pending in their planned phases.
- Clean-checkout CI execution is pending; a workflow is provided but no external service was modified or run.
- Desktop appearance and Windows 11 interactive smoke checks were not run. The window is a placeholder, with normal close behavior until tray work in Phase 5.
- Backup review/recovery is explicit and currently manual; no automatic overwrite of damaged files.
- The stored schema includes all fields, including nullable/defaulted ones. Unknown icons produce warnings without changing persisted values. Initial hotkey syntax and icon IDs are documented in README.
- No claim of crash-safe process restoration, measured idle performance, full import/export, or native adapter verification.
