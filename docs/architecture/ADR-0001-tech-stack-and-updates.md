# ADR-0001: Technology Stack, Packaging, and In-App Self-Update Architecture

- **Status:** Accepted
- **Date:** 2026-12-14
- **Context:** Milestone 1 foundation for ISLA

## Decision

1. **Runtime & UI Stack:**
   - Target **C# / .NET 10 LTS** (`net10.0-windows10.0.19041.0`, `x64` primary, supported through November 2028) and **WinUI 3 / Windows App SDK** (`Microsoft.WindowsAppSDK`) paired with Win32 interop (`CsWin32` / P/Invoke) for floating non-activating top-edge island behavior, multi-monitor positioning, and system integration.
   - Use **Central Package Management** (`Directory.Packages.props`) and `global.json` so all SDK and package versions are explicitly pinned.

2. **Typiq-Style Desktop Launch & Deployment (`ISLA.exe`):**
   - Publish ISLA as an **unpackaged, self-contained Windows desktop executable** (`WindowsPackageType=None`, `WindowsAppSDKSelfContained=true`, `SelfContained=true`) so users launch `ISLA.exe` directly via Start Menu or `%LocalAppData%\ISLA\ISLA.exe` without requiring pre-installed .NET or Windows App Runtime packages.
   - Package releases via **WiX Toolset** (`WixToolset.Sdk`) into a **per-user `.msi` installer** (`InstallScope="perUser"`) with a fixed `UpgradeCode` GUID (`4f8b92c1-7d3e-4a16-9b5a-8c2d6e0f3a19`), alongside a portable `.zip` and `SHA256SUMS.txt`.

3. **In-App Self-Update & Automatic Versioning:**
   - Users never uninstall older versions manually. ISLA embeds its semantic version at build time from `version.json` / `Directory.Build.props`.
   - `ISLA.Updates` checks `https://api.github.com/repos/Manohar-P-C/isla/releases/latest` (automatically on startup when enabled, and manually via "Check for Updates").
   - Before updating, ISLA downloads `SHA256SUMS.txt` and the target `.msi` over HTTPS (host-allowlisted to GitHub domains), verifies the SHA-256 digest, launches a detached PowerShell upgrade helper that waits for `ISLA.exe` to exit cleanly, executes `msiexec.exe /i <msi> /passive /norestart`, and automatically relaunches `ISLA.exe`.
   - Because the MSI uses a stable `UpgradeCode` with `MajorUpgrade`, Windows replaces older binaries cleanly in-place while preserving user data and SQLite storage under `%LocalAppData%\ISLA`.

4. **Modular Solution Boundaries:**
   - `ISLA.Core`: contracts, module interfaces, event bus, settings models, privacy-safe diagnostics/logging abstractions, DI wiring.
   - `ISLA.Updates`: pure .NET GitHub Releases client, semantic version comparison, SHA-256 verification, Windows MSI upgrade coordinator (unit-testable without UI).
   - `ISLA.Storage`: SQLite persistence and versioned schema migrations.
   - `ISLA.Windows`: Win32 windowing, display/DPI enumeration, input/hotkey hooks, fullscreen detection.
   - `ISLA.Island`: WinUI 3 island shell, visual design tokens, interruptible composition motion primitives.
   - `ISLA.Modules.*`: isolated feature modules (Media, Clipboard, FileShelf, Widgets, Notifications, SystemControls, Gaming, PhoneDeck, AgentMonitor, WebDrawer).
   - `ISLA.App`: WinUI 3 executable entry point, tray/settings host, in-app update UI.

## Consequences

- **Positive:** Single-click desktop launch (`ISLA.exe`), frictionless in-app upgrades without manual uninstall, clean separation between testable non-UI assemblies and WinUI 3/Win32 UI code, and full CI automation on `windows-latest`.
- **Tradeoff to monitor:** Self-contained .NET 10 + WinUI 3 produces a larger installer/working set than raw Win32/C++. Memory footprint and startup time must be benchmarked against `NFR-001`/`NFR-002` in Milestones 2 and 3.
