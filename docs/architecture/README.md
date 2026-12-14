# ISLA Architecture

## Solution Layout

- `ISLA.Core` — Application identity, paths, DI wiring, lifecycle coordination, and privacy-safe structured logging.
- `ISLA.Storage` — SQLite connection management and versioned schema migrations.
- `ISLA.Windows` — Win32 interop (`CsWin32`), display/DPI helpers, OS environment and startup integration.
- `ISLA.Island` — WinUI 3 floating island shell, visual tokens, and composition motion engine.
- `ISLA.Updates` — GitHub Releases update client, SHA-256 verification, and in-place MSI self-updater.
- `ISLA.Modules/*` — Isolated feature modules added from Milestone 4 onward.
- `ISLA.App` — Unpackaged self-contained desktop entry point (`ISLA.exe`).
- `installer/ISLA.Installer` — WiX per-user `.msi` package preserving user data across upgrades.

## Decisions

- [ADR-0001: Technology Stack, Packaging, and In-App Self-Update Architecture](ADR-0001-tech-stack-and-updates.md)
