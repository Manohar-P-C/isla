# ISLA — Feature-to-Reference Parity Matrix

> **Purpose:** Map every observable feature in [notchpixel_description.md](../../notchpixel_description.md) and every requirement in [requirements.md](../../requirements.md) / [design.md](../../design.md) to its verified ISLA implementation, intentional architectural boundaries, and documented differences.
>
> **Rule:** Never claim parity unless the behavior was implemented cleanly, tested, and verified on Windows. Hardware/runtime differences are stated honestly below.

## 1. Core Shell, Packaging, Startup, Updates & Quality Bar

| Area | Reference / Spec Target | Requirement ID | ISLA Implementation | Status |
|---|---|---|---|---|
| Launch & Install | Per-user desktop `.exe` with Start Menu shortcut & single-click launch | `FR-019` | Self-contained unpackaged `ISLA.exe` + per-user `ISLA.Installer` WiX `.msi` (`HKCU`, `%LocalAppData%\ISLA`) | **Verified** |
| Startup with Consent | Launch at sign-in without admin privileges | `FR-017` | Explicit `ContentDialog` confirmation writing `--minimized` under `HKCU\Software\Microsoft\Windows\CurrentVersion\Run\ISLA` (`WindowsStartupManager`) | **Verified** |
| In-App Self-Update & Channels | Check, SHA-256 verify, upgrade in-place without manual uninstall; channel support | `FR-019` | `UpdateCoordinator` + `GitHubReleaseClient` (`Stable` & `Beta` pre-release channels) + `WindowsUpdateInstaller` | **Verified** |
| Versioned Migrations | Persistent local settings & history surviving upgrades | `FR-018` | `SqliteStorageInitializer` V1–V6 WAL schema migrations + `schema_migrations` tracking | **Verified** |
| Privacy-Safe Diagnostics | Diagnostic logs & export redacting secrets by default | `FR-019` | `PrivacySafeLogRedactor` + `DiagnosticsExporter` (ZIP with redacted logs/settings & migrations; raw DB/DPAPI/certs excluded) | **Verified** |
| Floating Notch / Island | Top-edge notch or floating island; size & offsets | `FR-001`, `FR-017` | `IslandWindow` + `IslandStateController` (`Compact` 90%, `Standard` 100%, `Large` 112%) + `Notch` / `Floating` modes | **Verified** |
| Window Behavior | Always-on-top, non-activating hover strip, tray backgrounding | `FR-001` | `NativeIslandWindowController` (`WS_EX_NOACTIVATE` / `TOPMOST`, temporary focus for keyboard/input, tray host) | **Verified** |
| Hover & Auto-Hide | Configurable open/close delays and top-edge wake trigger | `FR-002`, `FR-003` | `HoverOpenDelayMs` / `HoverCloseDelayMs` sliders + `AutoHideWhenIdle` edge detection | **Verified** |
| Multi-Display & DPI | Display selection, mixed DPI scaling, work-area clamping | `FR-005`, `NFR-008` | `DisplayMonitorService` + `IslandPlacementCalculator` DPI-aware clamping | **Verified** |
| Motion & Accessibility | Interruptible transitions, reduced motion, contrast, UIA labels | `FR-004`, `NFR-006` | `InterruptibleIslandAnimator`, `HighContrast` preset, `ReducedMotion` + OS `SPI_GETCLIENTAREAANIMATION`, `TabFocusNavigation="Cycle"`, `0` unnamed UIA buttons across live Settings & Island audit | **Verified** |
| Themes & Settings | Complete personalization, per-app overlay rules, module ordering, reset | `FR-017` | 4 theme presets, opacity slider, per-app fullscreen suppression rules, module toggle & `↑`/`↓` reorder, reset confirmation dialog | **Verified** |
| Footprint & Idle CPU | Minimal idle CPU and native-like memory footprint | `NFR-001`, `NFR-002` | Measured on Windows 11 26H2 (`1920x1200 @ 150%`, Ultra 5 125H): idle CPU `0.45%–0.81%`, Working Set `261–263 MB`, Private `141.7–142.4 MB` | **Known Difference** (higher RAM than native C++ reference due to .NET 10 + WinUI 3 runtime; see `ADR-0001`) |
| Multi-Language Localization | 21 UI languages in reference | `FR-017` (gap) | English (`en-US`) shipped cleanly across all UI and accessibility labels | **Known Difference** (multi-language catalogs deferred post-1.0) |

## 2. Module Parity Matrix

| Module | Reference Observable Behavior | Requirement ID | ISLA Module / Implementation | Status |
|---|---|---|---|---|
| **Media & Lyrics** | Any SMTC media session, artwork, transport/seek + synced LRCLIB lyrics | `FR-006`, `FR-007` | `ISLA.Modules.Media` (`WindowsMediaBackend` + single-shot LRCLIB fetch & music-video filter) | **Verified** |
| **Clipboard** | Persistent encrypted clipboard history (text/image/links), pin/search/delete/clear, exclusions | `FR-008`, `NFR-005` | `ISLA.Modules.Clipboard` (consent gate, DPAPI encryption, retention limits, password-manager exclusions) | **Verified** |
| **File Shelf** | Drag-and-drop shelf for files/folders, pin/reveal/copy, non-destructive | `FR-009` | `ISLA.Modules.FileShelf` + `IslandSurface` Drop handler | **Verified** |
| **Widgets & Productivity** | Clock/world clock, timer/stopwatch, calendar, reminders, to-do, weather, battery | `FR-010` | `ISLA.Modules.Widgets` + `OpenMeteoWeatherProvider` + `Win32PowerBatteryService` | **Verified** |
| **Notifications** | Mirror Windows notifications (consent), history, quiet hours, per-app mute | `FR-011` | `ISLA.Modules.Notifications` + `WindowsNotificationListenerBridge` | **Verified** |
| **System Controls** | Volume/mute/device, monitor brightness, power mode, mic/capture privacy cues, quick settings | `FR-012` | `ISLA.Modules.SystemControls` + `Win32SystemControlService` | **Verified** (controls inside Island instead of hooking OS flyout replacement per `NFR-004`) |
| **Gaming & Performance** | Borderless/fullscreen-aware HUD with FPS/CPU/GPU/RAM without DLL injection | `FR-013` | `ISLA.Modules.Gaming` + `Win32PerformanceMetricsService` + `FullscreenDetector` | **Verified** |
| **Phone Companion** | Local Wi-Fi QR pairing, encrypted PWA remote/trackpad/media + two-way file transfer | `FR-014`, `NFR-004` | `ISLA.Modules.PhoneDeck` + `phone-companion/` + `CompanionSessionCrypto` (AES-256-GCM + LAN TLS) | **Verified** |
| **AI-Agent Monitor** | Authorized local status JSON watcher, loopback Bearer webhook, freshness & degraded states | `FR-015` | `ISLA.Modules.AgentMonitor` + `LocalAgentWebhookServer` + `AgentStatusJsonParser` | **Verified** |
| **Web Drawer & Launcher** | Pinned web drawer + safe local app shortcuts | `FR-016` | `ISLA.Modules.WebDrawer` + `<WebView2>` `DrawerWebWindow` + `Win32AppLauncherService` | **Verified** |
| **Optional Quick Dock** | Opt-in reversible bottom launcher strip strictly separated from Windows shell replacement | `FR-016` / Sec 7 | `QuickDockWindow` (`IsBottomDockEnabled = false` default, `0` Windows Explorer/Winlogon mutations) | **Verified (Scoped Alternative)** |
| **Creator / Streamer Tools** | Twitch/YouTube chat, OBS WebSocket REC pill, render watcher, color picker | `notchpixel_description` extension | — | **Deferred (Post-1.0 Roadmap)** |
