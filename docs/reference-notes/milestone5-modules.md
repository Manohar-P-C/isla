# ISLA — Everyday Modules Baseline (Milestone 5)

> **Purpose:** Document the architecture, privacy boundaries, persistence guarantees, and compliance gates for ISLA's three everyday modules (`Media`, `Clipboard`, and `File Shelf`).

## 1. Host-Agnostic Presentation Boundary

- `ISLA.Core` defines typed DTO payloads (`MediaViewPayload`, `ClipboardViewPayload`, `FileShelfViewPayload`), SQLite store interfaces (`IClipboardHistoryStore`, `IFileShelfStore`), and `IModuleDropTarget` / `IModuleHost.TryDropFilesAsync`.
- `ISLA.Modules` implements `IIslaModule` backends and platform adapters without referencing WinUI or `ISLA.Island`.
- `ISLA.Island` (`ModuleDetailPresenter`, `MediaModuleView`, `ClipboardModuleView`, `FileShelfModuleView`) renders typed `DetailModel` snapshots using `IslandThemePalette` tokens (`448 x 356` DIPs expanded shell), leaving fallback `Headline` / `DetailText` / action buttons functional for generic hosts.

## 2. Media Module (`isla.media`)

- **Backend:** `WindowsMediaBackend` wraps WinRT `GlobalSystemMediaTransportControlsSessionManager`, extracting title, artist, album, source app ID, playback capabilities (`CanPlayPause`, `CanPrevious`, `CanNext`, `CanSeek`), timeline position/duration, and bounded album artwork streams (up to `2 MB`).
- **Live Sync:** `MediaModule` subscribes to backend session events and ticks estimated playing position at 1-second intervals while active; unsupported transport controls and seeks are ignored safely without faulting.
- **Compliance Gate (Lyrics):** External lyrics API scraping is intentionally withheld (`LicensedLyricsNote`) until a licensed lyrics provider is reviewed and approved.

## 3. Clipboard Module (`isla.clipboard`)

- **Consent First:** `ClipboardSettingsModel` defaults `HasConsent` to `false`. While unconsented, `Win32ClipboardBridge` keeps `AddClipboardFormatListener` disabled and `WindowsClipboardBackend` never reads clipboard contents.
- **Background Capture & STA Safety:** When consented, `NativeIslandWindowController` listens to `WM_CLIPBOARDUPDATE` (`0x031D`) on the island HWND and `WindowsClipboardBackend` dispatches WinRT `Clipboard` operations onto the captured WinUI STA `SynchronizationContext`.
- **Supported Types & Caps:** Classifies `Link` (`http`/`https` URIs), `Text` (capped at `65,536` characters), and PNG-encoded `Image` bitmaps (capped at `2 MB`, with `16 MB` pre-decode stream guard).
- **Exclusions & Privacy:** `Win32ClipboardBridge.TryGetForegroundProcessName()` is checked *before* reading the clipboard; default exclusions block password managers (`keepass`, `keepassxc`, `1password`, `bitwarden`, `dashlane`, `lastpass`, `credentialuibroker`). Self-copied items suppress immediate recapture loops, and payload contents are never written to logs.
- **Persistence & Retention:** Stored in SQLite table `clipboard_items` (schema v3), deduplicated by SHA-256 `content_hash`, searchable, pinnable, and automatically pruned against `RetentionHours` (`1..720`, default `24`) and unpinned `MaxItems` (`10..200`, default `50`).

## 4. File Shelf Module (`isla.fileshelf`)

- **Drag & Drop:** `IslandWindow` (`AllowDrop="True"`) extracts dropped `StorageItems` paths and routes them through `IModuleHost.TryDropFilesAsync` into `FileShelfModule`, accepting both files and directories including Unicode and special filenames.
- **Non-Destructive Guarantee:** Removing an entry or clearing unpinned entries only removes shelf metadata from SQLite table `shelf_items` and never deletes or modifies the original file on disk.
- **Actions & Safe Transfers:** Supports `Open`, `Reveal` (`explorer.exe /select`), `Pin`/`Unpin`, and chunked asynchronous copy (`FileTransferService`) writing via `.isla-tmp` staging files with collision-free naming (`name (1).ext`), real-time progress reporting, cancellation support (`cancel-transfer`), and guaranteed `.isla-tmp` cleanup if interrupted.
