# ISLA — Milestone 0 Environment & Tooling Audit

**Audit Date:** 2026-12-14

## 1. Host Platform Verification

- **OS:** Microsoft Windows 11 Home Single Language (`10.0.26300`, Build `26300`)
- **Architecture:** `64-bit` (`x64`)
- **Windows SDK (installed headers):** `10.0.26100.0`
- **Reference Product Observed:** `KOREINDUSTRIES.NotchPixel` `0.5.141.0` (installed on machine; inspected strictly by lawful behavioral observation—never by binary inspection or extraction)

## 2. Development Toolchain

- **.NET SDK:** `10.0.405` (`.NET 10 LTS`, supported through November 14, 2028; installed in `%LocalAppData%\Microsoft\dotnet`, pinned via `global.json`)
- **WinUI 3 CLI Build Verification:** Verified unpackaged self-contained `win-x64` build and publish (`Microsoft.WindowsAppSDK.WinUI` `2.7.2` + `Microsoft.WindowsAppSDK.Runtime` `2.7.2` targeting `net10.0-windows10.0.19041.0`) succeeds with **0 warnings, 0 errors** using `dotnet build` and `dotnet publish` directly without requiring Visual Studio IDE.
- **Other Available Tools:**
  - `git` `2.55.0.windows.5`
  - `node` / `npm` (ready for Milestone 8 `phone-companion/` PWA)
  - `python` `3.15`
  - `winget`

## 3. Pinned Baseline Decisions

- **Target Framework:** `net10.0-windows10.0.19041.0` (compatible with Windows 10 version 2004+ and Windows 11 x64).
- **UI Deployment:** Unpackaged self-contained `ISLA.exe` (`WindowsPackageType=None`, `WindowsAppSDKSelfContained=true`) packaged via WiX into a per-user `.msi` with fixed `UpgradeCode` and `SHA256SUMS.txt` on GitHub Releases for silent in-app self-updates.
