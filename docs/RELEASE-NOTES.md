# ISLA Release Notes

## v1.1.0 — Consumer UX Declutter & Clean Categorized Settings

### Highlights
- **Uncluttered Island Launch & Chrome:** Launching `ISLA.exe` now starts cleanly into the floating Island / System Tray (matching NotchPixel / Typiq behavior); pass `--settings` or click **Settings** in the Island or tray menu to open Settings. Stripped version strings (`v1.x.x`), static keybinding hints, redundant monitor metadata lines, and `EMPTY` badges from the Island card.
- **Removed Developer Scaffolds & Hardcoded Presets:** Removed the `Status` developer test-fixture tab (`SampleCompanionModule`) from production startup, removed manual `Sample` / `Write Sample` buttons from Agents and Performance toolbars, removed hardcoded website/city preset chips in Drawer and World Clock (replacing World Clock presets with custom City + time-zone input), and set specialized modules (`Perf`, `Deck`, `Agents`, `Drawer`) opt-in by default (`EnabledByDefault = false`) so fresh installs present 6 clean everyday tabs without horizontal clipping.
- **4-Tab Categorized Settings Window:** Reorganized `MainWindow` into a clean sidebar (`General`, `Appearance`, `Modules`, `Updates & Logs`), widened controls to `1120x900` to eliminate dropdown truncation, wrapped Agent Monitor policy chips cleanly, and deferred hidden `Slider.ValueChanged` binding until section load so persisted hover delays (`HoverOpenDelayMs`, `HoverCloseDelayMs`) and `SurfaceOpacity` never reset on tab switches.

## v1.0.0 — Release Readiness, Settings Completion, Update Channels & Privacy-Safe Diagnostics

### Highlights
- **Complete Settings & Personalization UI:** Added Island Size presets (`Compact` 90%, `Standard` 100%, `Large` 112%), hover expand/collapse timing sliders (`HoverOpenDelayMs`, `HoverCloseDelayMs`), persistent module tab ordering (`↑`/`↓`), per-app fullscreen suppression rules, 4 theme presets (`Obsidian Dark`, `Midnight Glass`, `Slate Frosted`, `High Contrast`), and a confirmation-gated **Reset Settings** action.
- **Consent-Driven Sign-In Startup:** Enabling launch at Windows sign-in displays an explicit disclosure dialog showing the exact per-user `HKCU\Software\Microsoft\Windows\CurrentVersion\Run\ISLA` command (`--minimized` by default, zero administrator rights required) before touching the registry.
- **Release Channels & In-App Self-Update:** Supports `Stable Releases` (`/releases/latest`) and opt-in `Beta (Pre-releases)` (`/releases`) in Settings, paired with SHA-256 verification (`SHA256SUMS.txt`), host allowlisting (`github.com` / `.githubusercontent.com`), and automatic in-place per-user `.msi` upgrade without manual uninstall.
- **Privacy-Safe Diagnostics Export:** Added one-click ZIP diagnostics export (`DiagnosticsExporter`) bundling manifest metadata, `PrivacySafeLogRedactor`-scrubbed settings, SQLite `schema_migrations` version history, and redacted `.jsonl` logs while strictly excluding raw SQLite user tables, clipboard content/images, DPAPI secrets, webhook tokens, and Phone Companion TLS certificates.
- **Accessibility & Reduced Motion Polish:** Respects both the in-app **Reduced motion animations** toggle and the OS `SPI_GETCLIENTAREAANIMATION` setting, sets explicit `AutomationProperties.Name` metadata (`0` unnamed UIA buttons across live Settings and Expanded Island audits), and scopes keyboard tabbing cleanly (`TabFocusNavigation="Cycle"`).

### Previous Milestone Releases
- **v0.9.0:** Authorized AI-Agent Monitor (`DropDirectory`, file adapters, loopback Bearer webhook, stale/malformed degradation), pinned `<WebView2>` `DrawerWebWindow`, safe local app launcher, and strictly opt-in reversible `QuickDockWindow`.
- **v0.8.0:** Encrypted Local Phone Companion PWA (`ISLA.Modules.PhoneDeck` + `phone-companion/`), QR code pairing, LAN TLS, AES-256-GCM session keys, remote trackpad/media/app deck, and two-way file transfers.
- **v0.7.0:** System Controls, DXGI/PDH Gaming/Performance HUD (without DLL injection), power/battery controls, and mic privacy cues.
- **v0.6.0:** Productivity Widgets (Clock/World Clock, Timer/Stopwatch, Calendar, Reminders, To-Do, Open-Meteo Weather) and Windows Notification mirroring with consent & Quiet Hours.
- **v0.5.0:** SMTC Media & LRCLIB Lyrics, DPAPI-protected Clipboard History, and Drag-and-Drop File Shelf.
- **v0.4.0:** Modular fault-isolated host framework (`IModuleHost`), event bus, and SQLite settings persistence.
- **v0.3.0:** Interruptible composition motion engine and themed design token system.
- **v0.2.0:** Multi-monitor DPI-aware floating Island / Top-Edge Notch shell with hover/fullscreen detection.
- **v0.1.0:** Self-contained `.NET 10 + WinUI 3` executable, WiX per-user MSI packaging, and GitHub Releases updater.

### Upgrade, Rollback, and Uninstall Guide
- **Clean Install:** Run `ISLA-<version>.msi`. Installs per-user under `%LocalAppData%\ISLA` with a Start Menu shortcut (`ISLA`). No administrator prompt required.
- **In-Place Upgrade (`v0.9.0 -> v1.0.0` and future versions):** Use **Settings → Check for Updates → Install Update & Restart** inside ISLA, or run the newer `.msi` directly. WiX `MajorUpgrade` replaces binaries cleanly while preserving `%LocalAppData%\ISLA\data\isla.db` and logs.
- **Rollback Strategy:** The installer intentionally blocks accidental silent downgrades (`"A newer version of ISLA is already installed."`). To roll back intentionally to an earlier version, uninstall the newer version from Windows Installed Apps (or `msiexec /x ISLA-<newer>.msi`), confirm your settings/data remain under `%LocalAppData%\ISLA\data`, and install the target earlier `.msi`.
- **Uninstall:** Standard per-user uninstall removes `ISLA.exe`, runtime assemblies, `HKCU\Software\ISLA`, and Start Menu shortcuts cleanly while preserving user databases under `%LocalAppData%\ISLA\data`.

### Known Differences vs. Reference (`NotchPixel 0.5.141.0`)
1. **Runtime Footprint:** Being built on .NET 10 LTS + self-contained WinUI 3 (Windows App SDK), idle memory is higher than a raw native C++ shell (~`261–263 MB` Working Set / ~`142 MB` Private Bytes, `0.45%–0.81%` 4s idle CPU on `1920x1200 @ 150%`), whereas core event-driven CPU stays under 1% at rest.
2. **Localization:** Ships in `en-US` with full screen-reader/UIA labels; additional language catalogs are deferred post-`1.0`.
3. **Windows Shell / Flyout Hooking:** ISLA never injects DLLs into other processes, never hooks proprietary OS volume/brightness flyouts, and keeps `QuickDockWindow` cleanly separate from OS shell replacement (`Winlogon\Shell` / `explorer.exe`).
4. **Creator / Streamer Modules:** OBS Studio / Twitch chat / `Ctrl+Alt+C` color picker remain deferred post-`1.0`.

### Verified Compatibility & Audit Baseline
- **Supported OS:** Windows 10 (build `19041+`, 2004+) and Windows 11 x64. Verified live on Windows 11 `26H2` (`Build 26300.10253`, x64, 150% DPI scaling, `1920x1200`).
- **Accessibility:** Live UIA inspection confirmed `0` unnamed buttons across all `88–91` Settings buttons and `18–22` Expanded Island buttons, with `High Contrast` preset and OS Reduced Motion detection.
- **Privacy & Security:** Raw SQLite blobs, clipboard contents/images, DPAPI keys, local agent bearer tokens, and phone TLS certificates are never included in exported diagnostic archives.
- **Windows Installer (`msiexec`) Lifecycle Verified:** Executed clean install (`v0.9.0` -> shortcut, `HKCU\Software\ISLA`, and live launch verified), in-place upgrade (`v0.9.0 -> v1.0.0` with user `isla.db` preserved), direct downgrade protection (`v0.9.0` over `v1.0.0` rejected with `1603`, `1.0.0.0` retained), documented rollback (`v1.0.0 -> v0.9.0` with data preserved), clean uninstall (`ISLA.exe`, Start Menu shortcut, and `HKCU\Software\ISLA` removed while preserving `%LocalAppData%\ISLA\data`), and final clean installation of `ISLA v1.0.0`.
- **Unit & Integration Test Suite (`v1.0.0`):** `94/94` tests passing (`ISLA.Core.Tests` `34`, `ISLA.Updates.Tests` `13`, `ISLA.Windows.Tests` `16`, `ISLA.Modules.Tests` `31`; `0` failed, `0` skipped, `0` build warnings/errors).
