# Contributing to Serra

Thanks for helping. Bug reports, catalog corrections, workload examples and code are all welcome.

## Build

Prerequisites: Windows 11, the .NET 10 SDK, and for the C++ test applications Visual Studio Build Tools ("Desktop development with C++") and CMake.

```powershell
dotnet build Serra.slnx -c Release
cmake -S testapps -B build/testapps -A x64
cmake --build build/testapps --config Release
```

Native AOT publishing needs the C++ build tools for the target architecture:

```powershell
dotnet publish src/Serra.Cli -c Release -r win-x64 -o publish/cli
```

## Test

```powershell
dotnet test --project tests/Serra.Tests            # platform-independent unit tests
dotnet test --project tests/Serra.IntegrationTests # real Windows tests
```

The integration tests build the test applications with CMake if they are missing. Run them from an elevated terminal to include the tests that change per-image settings (audit prediction, apply and rollback, journal recovery, live ETW); unelevated, those tests skip and say why. They restore everything they change and compare Image File Execution Options before and after.

## Code standards

- Nullable reference types, analyzers at the recommended level and warnings as errors are on for every project (`Directory.Build.props`). `dotnet format Serra.slnx --verify-no-changes` must pass.
- No `async void` outside UI event handlers; pass a `CancellationToken` through every long-running operation.
- Every interaction with system settings goes through the journal (`Serra.Policy.Journal`), with a snapshot recorded before the change.
- Public types have doc comments. Comments explain why, not what.
- The CLI is Native AOT: no reflection-based serialization, use `LibraryImport` for interop, and keep FlaUI and TraceEvent out of the projects the CLI references.
- Never commit secrets, token-shaped strings, build output (`bin/`, `obj/`, `publish/`, `artifacts/`, `build/`, `out/`) or run data (`runs/`).

## Changing the catalog

`catalog/mitigations.json` is the source of truth. For every change:

1. Cite Microsoft documentation in `sources` (the validator requires https URLs on microsoft.com).
2. Take creation-attribute bits from the Windows SDK `winbase.h`.
3. Take event IDs from the Microsoft-Windows-Security-Mitigations manifest (`Get-WinEvent -ListProvider Microsoft-Windows-Security-Mitigations`).
4. Regenerate the docs with `serra catalog --markdown > docs/catalog.md`; a unit test checks they match.

## Pull requests

Keep them focused, update `CHANGELOG.md` under *Unreleased*, and make sure the documentation describes only what exists.
