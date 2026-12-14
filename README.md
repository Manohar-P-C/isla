# ISLA

ISLA is an independently implemented Windows 11/10 desktop companion targeting feature, interaction, and animation parity with NotchPixel while preserving user privacy, native Windows behavior, and clean modular architecture.

## Requirements & Specs

- [Product Requirements](requirements.md)
- [Design Specification](design.md)
- [Implementation Task Plan](task.md)
- [Architecture Overview & ADRs](docs/architecture/README.md)
- [Milestone 0 Parity Matrix & Environment Audit](docs/reference-notes/parity-matrix.md)

## Tech Stack

- **Runtime:** C# / .NET 10 LTS (`10.0.405` pinned in [global.json](global.json))
- **UI & Native Interop:** WinUI 3 (`Microsoft.WindowsAppSDK.WinUI`), Windows Composition, `CsWin32`
- **Persistence:** SQLite (`Microsoft.Data.Sqlite`)
- **Installer & In-App Self-Update:** Per-user WiX `.msi` (`ISLA.Installer`) with stable `UpgradeCode` and SHA-256 verified updates from GitHub Releases (`Manohar-P-C/isla`)

## Prerequisites (Windows x64)

1. Windows 10 (version 2004+) or Windows 11 (x64).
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
- Bump versions locally via `.\scripts\bump-version.ps1 -Mode patch` (or `minor` / `major`), or trigger the **Release Windows Installers** GitHub Actions workflow with `workflow_dispatch` to bump, build, and publish a GitHub Release automatically.
- Installed copies of `ISLA.exe` check `https://api.github.com/repos/Manohar-P-C/isla/releases/latest`, verify `SHA256SUMS.txt`, stage the `.msi`, close cleanly, run `msiexec /i ... /passive /norestart`, and relaunch `ISLA.exe` automatically.

## Troubleshooting

- **Logs:** Diagnostic JSON Lines logs (with tokens, URL credentials, and user profile paths redacted) are written to `%LocalAppData%\ISLA\logs\`.
- **In-app upgrade unavailable during `dotnet run`:** In-place MSI updates activate when running from an installed `ISLA.exe` (via `.msi` or `%LocalAppData%\ISLA\ISLA.exe`).
- **Build fails due to SDK mismatch:** Confirm `dotnet --version` satisfies [global.json](global.json).
