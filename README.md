# IVRTOP Dialer · חייגן השיחות של אהבת ישראל

A native Windows business SIP softphone by **אהבת ישראל – פתרונות תקשורת ואוטומציות** ([ivr.top](https://ivr.top)),
together with a static setup page. There is no backend.

> **Status:** the source is complete, but it has **not been compiled or run yet**. Real-environment testing
> is still ahead. See [windows/docs/PROJECT_STATUS.md](windows/docs/PROJECT_STATUS.md).

## חייגן Windows אמיתי – בקצרה
- WinUI 3 + Windows App SDK + .NET 10 (C#). No Electron and no WebView.
- SIP engine: **PJSIP** behind a thin C wrapper (`ivrtop_sip.dll`) and P/Invoke.
- Hebrew and full RTL by default, with English available. Light/Dark themes, Mica, high DPI, accessibility.
- Setup from **one link**: `https://ivr.top/dialer/windows?user=XXX&pass=YYY`. Several accounts per computer.
- Click-to-Call (`tel:` `sip:` `callto:`), runs in the System Tray, local API for CRMs, business headsets.

## Repository layout
```
windows/      Windows app (solution, src, tests, installer, scripts, docs)
web/          Static setup page for ivr.top/dialer/windows (HTML + JS, no server)
contracts/    Shared contracts: setup and dial links, Local API schema
.github/      CI (build + test) and Release (signing + packaging)
```

## Quick start (Windows developer machine)
```powershell
cd windows
./scripts/generate-assets.ps1          # icons/tiles from the original logo files (already generated)
./scripts/build-pjsip.ps1 -Arch x64    # pjproject + opus (one time, ~15 min)
./scripts/build.ps1 -Arch x64 -Configuration Debug
```
Requirements: Windows 10 1809+ / 11, Visual Studio 2022 17.12+ (C++ Desktop + .NET Desktop + Windows App SDK workloads), .NET SDK 10, Git, CMake.

## Setup page
Upload the `web/` folder to the site `ivr.top` (path `/dialer/windows`). See [web/README.md](web/README.md).

## Documentation
All technical documentation lives in [windows/docs/](windows/docs/). Start with
[ARCHITECTURE.md](windows/docs/ARCHITECTURE.md), [LICENSING.md](windows/docs/LICENSING.md)
and [PROJECT_STATUS.md](windows/docs/PROJECT_STATUS.md).

## License
IVRTOP Dialer is free software: you can redistribute it and/or modify it under the terms of the
**GNU General Public License, version 3 or (at your option) any later version**. See [LICENSE](LICENSE).
Copyright © 2026 Ahavat Israel – Communication & Automation Solutions.

**Trademarks and logos are not covered by the GPL.** The name "אהבת ישראל" / "Ahavat Israel", the IVRTOP name and the logos in
`windows/assets/brand/` belong to Ahavat Israel. Forks must remove them and use a different name and logo.

Third-party components and their licenses: [windows/THIRD-PARTY-NOTICES.txt](windows/THIRD-PARTY-NOTICES.txt).
