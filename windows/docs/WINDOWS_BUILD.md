# Building on Windows

> The project has **not been built yet**. Compile errors are expected on the first build and need fixing. See PROJECT_STATUS.md.

## Requirements
- Windows 11 (or 10 22H2) x64. ARM64 builds are cross-compiled from x64.
- Visual Studio 2022 17.12+ with these workloads: **Desktop development with C++** (including ARM64 build tools and the Windows 11 SDK 10.0.26100),
  **.NET desktop development**, **Windows application development** (Windows App SDK C# templates).
- .NET SDK 10.0.1xx (`global.json`), Git, CMake 3.25+, Python 3 (only for `generate-resw.py`), Node 20+ (feed signing only).

## Steps
```powershell
cd windows
# 1. Native SIP engine (one time per architecture; cached in CI)
./scripts/build-pjsip.ps1 -Arch x64          # opus 1.5.2 + pjproject 2.15.1 → build/pjproject/out/x64
# 2. Everything (native DLL + .NET + tests)
./scripts/build.ps1 -Arch x64 -Configuration Debug
# 3. Run
dotnet run --project src/IVRTOP.Dialer.App -p:Platform=x64
```
In Visual Studio: open `IVRTOP.Dialer.sln`, pick platform `x64`, startup project `IVRTOP.Dialer.App`, F5.
`ivrtop_sip.dll` is copied automatically from `src/IVRTOP.Dialer.Native/native/bin/<Platform>/<Config>/`.
Without the DLL the app still starts, shows "Calling engine not started" and the rest of the UI works (useful for UI work).

## UI resources
Text: `python scripts/generate-resw.py` (writes `Strings/he-IL` and `Strings/en-US`).
Icons and tiles: `./scripts/generate-assets.ps1` (from `assets/brand`).

## Build on Linux?
WinUI 3 can't be built on Linux. Use the Windows runner in GitHub Actions (`windows-ci.yml`). Code can be written on Linux.
Do not swap in another technology.

## Release
`./scripts/release.ps1 -Arch x64 -Version 1.0.0 -Channel stable` → `artifacts/` (see INSTALLER.md, CODE_SIGNING.md).
