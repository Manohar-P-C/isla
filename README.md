# ISLA

ISLA is an independently implemented native **Windows 11 / Windows 10 (x64)** floating Dynamic-Island desktop companion built on **.NET 10 LTS**, **WinUI 3**, **Win32 (`CsWin32`)**, and **SQLite**, featuring clean per-user packaging and privacy-preserving architecture.

## Highlights (`v1.0.0`)

- **Floating Island & Top-Edge Notch:** Hover, click, and `Ctrl+Alt+I` keyboard-accessible island with `Compact` (90%), `Standard` (100%), and `Large` (112%) size presets, hover timing controls, `Obsidian Dark` / `Midnight Glass` / `Slate Frosted` / `High Contrast` themes, multi-monitor DPI clamping, and per-app fullscreen suppression rules.
- **Everyday Modules:** SMTC Media + synced LRCLIB lyrics, DPAPI-encrypted Clipboard History with exclusions/retention, Drag-and-Drop File Shelf, Widgets (Clock/World Clock, Timer/Stopwatch, Calendar, Reminders, To-Do, Open-Meteo Weather, Battery), Windows Notification mirroring with Quiet Hours, System Controls, and non-injected Gaming/Performance metrics.
- **Encrypted Phone Companion & Agent Tools:** LAN QR-paired HTTPS/WSS remote PWA (`phone-companion/`) with AES-256-GCM commands & bidirectional transfers, authorized local AI-agent status monitor + loopback Bearer webhook, embedded `<WebView2>` Web Drawer, and optional reversible Quick Dock strip.
- **In-App Updates, Consent Startup & Privacy-Safe Diagnostics:** Explicit confirmation before writing `HKCU\...\Run\ISLA` (`--minimized`), `Stable` & `Beta` release channels with SHA-256 verified MSI upgrades, versioned SQLite V1–V6 migrations, and redacted `.zip` diagnostics export.

## Documentation & Specs

- [Release Notes (v1.0.0) & Known Differences](docs/RELEASE-NOTES.md)
- [Feature-to-Reference Parity Matrix](docs/reference-notes/parity-matrix.md)
- [Architecture Overview & Security Reviews](docs/architecture/README.md)
- [Product Requirements](requirements.md) · [Design Specification](design.md) · [Task Checklist](task.md)

## Tech Stack

- **Runtime:** C# / .NET 10 LTS (`10.0.405` pinned in [global.json](global.json))
- **UI & Native Interop:** WinUI 3 (`Microsoft.WindowsAppSDK.WinUI`), Windows Composition, `CsWin32`, `<WebView2>`
- **Persistence:** SQLite (`Microsoft.Data.Sqlite`) with WAL mode and V1–V6 schema migrations
- **Installer & In-App Self-Update:** Per-user WiX `.msi` (`ISLA.Installer`) with stable `UpgradeCode` and SHA-256 verified updates from GitHub Releases (`Manohar-P-C/isla`)

## Prerequisites (Windows x64)

1. Windows 10 (version 2004 / build 19041+) or Windows 11 (x64).
2. [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) (`10.0.405` or compatible `10.0.x`).

## Build, Test, and Run

```powershell
# Restore, build, and test all projects
dotnet restore ISLA.sln
dotnet build ISLA.sln -c Release -p:Platform=x64 --no-restore
dotnet test ISLA.sln -c Release -p:Platform=x64 --no-build

# Run ISLA directly during development
dotnet run --project src\ISLA.App\ISLA.App.csproj -p:Platform=x64
```

## Packaging (`ISLA.exe` + In-Place `.msi` + Checksums)

ISLA launches directly as `ISLA.exe` (self-contained unpackaged desktop executable) and installs per-user under `%LocalAppData%\ISLA` via `.msi` without requiring manual uninstalls on upgrade:

```powershell
powershell -ExecutionPolicy Bypass -File .\scripts\build-package.ps1
```

Outputs under `artifacts\dist\`:
- `ISLA-<version>.msi` (per-user installer with automatic in-place `MajorUpgrade`)
- `ISLA-<version>-win-x64-portable.zip`
- `SHA256SUMS.txt`

## Versioning & In-App Updates

- `version.json` and `Directory.Build.props` track ISLA's semantic version.
- Bump versions locally via `.\scripts\bump-version.ps1 -Mode patch` (or `minor` / `major`), or trigger the **Release Windows Installers** GitHub Actions workflow.
- Installed copies of `ISLA.exe` check `Stable` (`/releases/latest`) or opt-in `Beta` (`/releases`), verify `SHA256SUMS.txt`, stage the `.msi`, close cleanly, run `msiexec /i ... /passive /norestart`, and relaunch `ISLA.exe` automatically.

## Troubleshooting

- **Privacy-Safe Diagnostics Export:** Use **Settings → Startup & Diagnostics → Export Diagnostics (.zip)** to bundle redacted logs, settings, and SQLite migration metadata without exposing raw clipboard contents, DPAPI secrets, or certificates.
- **Logs:** Diagnostic JSON Lines logs are stored under `%LocalAppData%\ISLA\logs\`.
- **In-app upgrade unavailable during `dotnet run`:** In-place MSI updates and sign-in startup registration activate when running from an installed `ISLA.exe` (via `.msi` or `%LocalAppData%\ISLA\ISLA.exe`).
- **Build fails due to SDK mismatch:** Confirm `dotnet --version` satisfies [global.json](global.json).
