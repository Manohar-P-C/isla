# ISLA Architecture

## Solution Layout

- `ISLA.Core` — Application identity, paths, DI wiring, lifecycle coordination, island state controller, settings models, and privacy-safe diagnostics logging/export.
- `ISLA.Storage` — SQLite WAL persistence, DPAPI-friendly schemas, and versioned V1–V6 migrations (`schema_migrations`).
- `ISLA.Windows` — Win32 interop (`CsWin32`), display/DPI helpers, fullscreen/protected-process detection, launcher safety checks, and HKCU startup manager.
- `ISLA.Island` — WinUI 3 floating island shell, visual tokens, composition motion engine, embedded `<WebView2>` `DrawerWebWindow`, and reversible `QuickDockWindow`.
- `ISLA.Updates` — GitHub Releases client (`Stable` & `Beta` channels), semantic version comparison, SHA-256 verification, and in-place MSI self-updater.
- `ISLA.Modules` — Isolated feature modules (`Media`, `Clipboard`, `FileShelf`, `Widgets`, `Notifications`, `SystemControls`, `Gaming`, `PhoneDeck`, `AgentMonitor`, `WebDrawer`).
- `ISLA.App` — Unpackaged self-contained desktop entry point (`ISLA.exe`), tray host, Settings window, consent dialogs, and diagnostics exporter UI.
- `installer/ISLA.Installer` — WiX per-user `.msi` package preserving user data across in-place `MajorUpgrade` updates.

## Architecture Decisions & Security Reviews

- [ADR-0001: Technology Stack, Packaging, and In-App Self-Update Architecture](ADR-0001-tech-stack-and-updates.md)
- [Milestone 8 Threat Model: Local Phone Companion Security & Pairing](milestone8-phone-companion-threat-model.md)
- [Milestone 9 Safety Review: AI-Agent Sources & Non-Destructive Quick Dock](milestone9-shell-safety-and-sources.md)
- [Release Notes (v1.0.0)](../RELEASE-NOTES.md)
