# ISLA — AI-Agent Monitor, Web Drawer & Shell Safety Architecture (Milestone 9)

> **Purpose:** Document verifiable, user-authorized AI-agent data sources, untrusted-input sanitization, URL/app launch validation, and the reversibility/safety boundary separating ISLA's optional launcher dock from Windows shell replacement (`FR-015`, `FR-016`, `design.md` §5).

## 1. Authorized AI-Agent Status Sources (`FR-015`)

ISLA never scans unrelated system or workspace folders passively and never infers task completion or agent progress from heuristics alone. Only three strictly scoped, user-authorized source mechanisms exist:

| Source Mechanism | Default State | Trust & Attribution Model | Degradation Behavior |
|---|---|---|---|
| **Authorized Drop Folder (`%LocalAppData%\ISLA\agents\*.json`) & Explicitly Added `.json` Files** | Enabled for ISLA's own `agents/` folder; arbitrary workspace paths **only if explicitly added by user** | Read-only JSON parsing (`<= 64 KB`). Source path & file timestamp explicitly shown on card (`Source: <filename>`). | Missing files -> `Missing` badge; malformed/oversized JSON -> `Malformed` badge; age > threshold -> `Stale` badge (never reports `Running` when stale). |
| **Loopback-Only Webhook (`http://127.0.0.1:<port>/agent-status`)** | **Opt-in (`false` by default)** | Binds strictly `IPAddress.Loopback` (zero LAN/external exposure). Requires `Authorization: Bearer <token>` CSPRNG secret protected at rest via DPAPI. Payload limited to `16 KB`; zero script/command execution. | Rejects unauthorized callers (`401`) & oversized/bad JSON (`400`); stores status purely as passive display text with HTML/control chars stripped. |
| **Opt-In Local Process Presence Hints** | **Off (`false` by default)** | Read-only `Process.GetProcessesByName(allowlistedStem)` check for user-chosen coding-tool stems. | Labeled explicitly `"Process Presence Only (No Task State)"`; never claims a specific task progress or completion without JSON evidence. |

### Untrusted Agent Output Safeguards
- All `agentName`, `summary`, and `state` strings from external JSON/webhooks are stripped of control characters, trimmed to bounded lengths (`64` / `200` chars), and rendered purely via plain WinUI `TextBlock` text (never evaluated as HTML/XAML/scripts).
- `detailUrl` fields are validated against strict `https://` or `http://` schemes; `javascript:`, `file://`, and custom URI handlers are stripped/ignored.
- Missing or unparseable `updatedUtc` timestamps cause entries to fall back to `Unknown / Stale` rather than falsely presenting old data as live.

## 2. Web Drawer & App Shortcut Launcher (`FR-016`)

1. **Pinned Web Destinations:**
   - Only `https://` and `http://` URLs pass `WebDestinationValidator`. Dangerous schemes (`javascript:`, `data:`, `file://`, `ms-msdt:`, arbitrary protocol URIs) are rejected cleanly with clear validation errors.
   - Destinations can open either in ISLA's companion **`DrawerWebWindow`** (WinUI 3 `<WebView2>` with dialog suppression, isolated close button, and clean `Open in Browser` escape hatch) or directly in the user's default browser via `UseShellExecute = true`.
   - If the Microsoft Edge WebView2 Runtime is unavailable or fails initialization, the drawer degrades cleanly and offers direct default-browser launch.

2. **App Shortcuts Launcher:**
   - Validates that referenced local `.exe`, `.lnk`, script, or folder paths exist on disk (or matches an approved `ms-settings:` URI) before invocation.
   - Uses `Process.Start(new ProcessStartInfo(path) { UseShellExecute = true })` cleanly without `cmd.exe /c` shell concatenation or elevation bypass.

## 3. Windows Shell & Taskbar Reversibility / Safety Review (`design.md` §5, §7)

ISLA deliberately separates its optional **Quick Launcher Dock Strip** (`QuickDockWindow`) from Windows shell replacement:
- **Zero OS Shell Mutation:** ISLA **never** writes `HKCU\Software\Microsoft\Windows NT\CurrentVersion\Winlogon\Shell`, **never** terminates `explorer.exe`, **never** hides or hooks the native Windows Taskbar (`Shell_TrayWnd`), and **never** registers destructive OS shell replacements.
- **Strictly Opt-In (`false` by default):** `IsBottomDockEnabled` starts disabled and requires explicit user activation in `Drawer` or `Settings`.
- **100% Immediately Reversible:** Toggling the Quick Dock off, entering fullscreen games (`FullscreenBehavior`), disabling the `WebDrawer` module, or exiting `ISLA.exe` immediately closes and disposes `QuickDockWindow`, leaving the Windows desktop and taskbar completely untouched.

---

## 4. Live Verification Summary

Live self-contained `Release|x64` (`artifacts\publish\win-x64\ISLA.exe`) UI verification confirmed:
- **Agents Tab (`AgentMonitorView`):** Rendered `ISLA Demo Agent · Completed` with `Just now` freshness and `DropDirectory` source attribution alongside honest malformed-file degradation (`test-broken-agent.json · Unknown` flagged `Malformed`).
- **Drawer & Quick Dock (`WebDrawerView` + `QuickDockWindow`):** Pinned `GitHub` (`https://github.com/`) with duplicate-pin protection, toggled the bottom `QuickDockWindow` ON cleanly (`3` visible `ISLA` windows), and toggled it OFF immediately back to `1` visible window while leaving Windows Explorer and the native Taskbar untouched.
- **Embedded `<WebView2>` Drawer (`DrawerWebWindow`):** Positioned clear of the expanded Island (`1349,48 -> 1904,918` beside `579,0 -> 1341,648` at `1920x1200 @ 150%`) and rendered `https://github.com/` live with navigation controls and external-browser fallback.
