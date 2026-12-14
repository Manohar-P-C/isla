# ISLA — Feature-to-Reference Parity Matrix

> **Purpose:** Map every observable feature in [notchpixel_description.md](../../notchpixel_description.md) and every requirement in [requirements.md](../../requirements.md) / [design.md](../../design.md) to an ISLA module, target milestone, and verification status.
>
> **Rule:** Never mark an item as verified parity without lawful visual/behavioral inspection against the reference build (`NotchPixel 0.5.141.0` observed on Windows 11 x64) and passing acceptance tests.

## 1. Core Shell, Packaging & Update Parity

| Area | Reference Observable Behavior | Requirement ID | Target ISLA Project | Target Milestone | Status |
|---|---|---|---|---|---|
| Launch & Install | Desktop `.exe` installed per-user with Start Menu/App icon, single-click launch (`Typiq.exe` parity target) | `FR-019` | `ISLA.App`, `installer/` | M1 / M10 | Planned |
| In-App Self-Update | Check for updates, SHA-256 verified MSI in-place upgrade & relaunch inside ISLA without manual uninstall | `FR-019` | `ISLA.Updates` | M1 / M10 | Planned |
| Auto-Versioning | Automated semantic versioning synced across `.exe`, `.msi`, GitHub Release tags, and in-app version check | `FR-019` | `version.json`, `scripts/`, CI | M1 | Planned |
| Floating Notch / Island | Top-center hanging notch or floating island below top edge; configurable size, corner radius, offset | `FR-001`, `FR-017` | `ISLA.Island`, `ISLA.Windows` | M2 | Planned |
| Window Behavior | Always-on-top Z-order, transparent regions, non-activating / never steals clicks unintentionally, taskbar hidden | `FR-001` | `ISLA.Windows` | M2 | Planned |
| Hover & Auto-Hide | Hover-to-open card / move-away-to-close; optional hidden-until-top-edge-hover with open delay | `FR-002`, `FR-003` | `ISLA.Island` | M2 | Planned |
| Multi-Display & DPI | Display selection, mixed per-monitor DPI scaling, monitor connect/disconnect, sleep/resume recovery | `FR-005`, `NFR-008` | `ISLA.Windows` | M2 | Planned |
| Motion & Reduced Motion | Smooth interruptible expansion/collapse/module transitions; respects Windows reduced-motion setting | `FR-004`, `NFR-006` | `ISLA.Island` | M3 | Planned |
| Themes & Per-App Rules | Themes, visibility, layout, per-app suppression/behavior rules, customizable global shortcuts | `FR-017` | `ISLA.Core`, `ISLA.App` | M3 / M10 | Planned |
| Footprint & Idle CPU | Minimal idle CPU (event-driven) and documented memory baseline (`NotchPixel` reference: ~13 MB / 0% idle) | `NFR-001`, `NFR-002` | All | M1 / M10 | Open Target |
| Localization | Multi-language UI support (`NotchPixel` reference: 21 languages) | `FR-017` (gap) | `ISLA.App` | M10 | Gap / Planned |

## 2. Module Parity Matrix

| Module | Reference Observable Behavior | Requirement ID | Target ISLA Module | Target Milestone | Status |
|---|---|---|---|---|---|
| **Media** | Detect any app/browser media session; track title, artist, artwork, play/pause/skip/seek | `FR-006` | `ISLA.Modules.Media` | M5 | Planned |
| **Lyrics** | Optional blurred-cover synced lyrics drawer, clickable line seek, LRCLIB lookup once per song when enabled, exclude music videos | `FR-007` | `ISLA.Modules.Media` | M5 | Planned |
| **Clipboard** | Persistent encrypted (DPAPI/Windows-account scoped) history, text/image/link preview, pin/search/delete/clear, skip password managers | `FR-008`, `NFR-005` | `ISLA.Modules.Clipboard` | M5 | Planned |
| **File Shelf** | Drag-and-drop shelf for files/folders, recent & pinned items, open/reveal in Explorer, progress & error handling | `FR-009` | `ISLA.Modules.FileShelf` | M5 | Planned |
| **Widgets & Productivity** | Clock/world clock, calendar/upcoming events, reminders, focus timer/stopwatch, to-do, weather, battery/headphone indicators | `FR-010` | `ISLA.Modules.Widgets` | M6 | Planned |
| **Notifications** | Mirror Windows notifications (with consent), unified history list, actions, per-app rules, quiet hours | `FR-011` | `ISLA.Modules.Notifications` | M6 | Planned |
| **OS Flyout Replacement** | Top-center pop-ups replacing Windows volume, brightness, battery, headphone flyouts | Gap (`notchpixel_description`) | `ISLA.Modules.SystemControls` | M7 | Gap / Planned |
| **System Controls & Capture** | Brightness/volume sliders, Wi-Fi, Bluetooth, Night Light, Focus Assist, Mute, Power Mode; screenshots/snips/screen recording (+ mic) | `FR-012` | `ISLA.Modules.SystemControls` | M7 | Planned |
| **Calls & Privacy Dot** | `Ctrl+Alt+M` global Windows mic mute, active-mic call timer, Calls tab (mic/speaker switch, camera mirror), live mic/cam/screen-capture dot | Gap (`notchpixel_description`) | `ISLA.Modules.SystemControls` | M7 | Gap / Planned |
| **Gaming & Performance** | Borderless/windowed-fullscreen slim FPS/CPU/GPU/RAM strip, reminders over games; Windows frame-event FPS (no injection) | `FR-013` | `ISLA.Modules.Gaming` | M7 | Planned |
| **PC Deck / Phone Companion** | Local Wi-Fi (Private network) QR pairing, HTTPS/WebSocket PWA (trackpad, media, apps, game/slides/movie modes), bidirectional phone <-> PC file transfer | `FR-014`, `NFR-004` | `ISLA.Modules.PhoneDeck`, `phone-companion/` | M8 | Planned |
| **AI-Agent & Script Monitor** | Localhost HTTP + CLI endpoint for builds/tests/coding agents to push status lines or live tiles; verifiable adapters | `FR-015` | `ISLA.Modules.AgentMonitor` | M9 | Planned |
| **Creator / Streamer Tools** | Twitch/YouTube chat drawer, OBS Studio REC/LIVE pill & scene/hotkeys, render-folder export watcher, `Ctrl+Alt+C` color hex picker | Gap (`notchpixel_description`) | `ISLA.Modules.Creator` (TBD) | M9 / Post-MVP | Gap / Planned |
| **Web Drawer & Launcher** | 6 favorite app slots with global shortcuts (even in games), pinned web drawer | `FR-016` | `ISLA.Modules.WebDrawer` | M9 | Planned |
| **Optional Bottom Taskbar** | Optional reversible bottom notch taskbar replacing Windows taskbar (Start, pinned/open apps, song/timer, tray, quick settings, clock; steps aside for games) | `FR-016` / Sec 7 | Separate ADR required | Deferred / Opt-In | Out of Scope Unless Approved |
