# ISLA — Open Questions & Assumptions (Milestone 0)

Every unverified assumption or requirement gap discovered during Milestone 0 is recorded here rather than guessed in code.

## 1. Architecture & Footprint Decisions

1. **Memory budget vs. WinUI 3:**
   - `notchpixel_description.md` cites ~13 MB RAM and 0% idle CPU on Windows 10 22H2 (likely a native C++/Win32 or lightweight DirectComposition/DX app).
   - `requirements.md` recommends C# + .NET + WinUI 3 / Windows App SDK, which typically carries higher baseline working set than raw C++/Win32.
   - **Action:** Measure ISLA's idle working set and private bytes as soon as the minimal WinUI 3 shell runs in M1/M2 and record explicit `NFR-002` targets in an ADR.

2. **Installer & In-App Self-Update Mechanism (`Typiq` parity):**
   - User requirement: launch like `Typiq.exe`, no manual delete/reinstall when updating, updates checked and installed inside ISLA only, automatic versioning.
   - **Decision for M1:** Build unpackaged self-contained `ISLA.exe` (`WindowsPackageType=None`, `WindowsAppSDKSelfContained=true`) packaged via WiX into a per-user `.msi` with a stable `UpgradeCode` GUID, plus `SHA256SUMS.txt` published to GitHub Releases (`Manohar-P-C/isla`). ISLA's built-in updater checks GitHub Releases, verifies SHA-256, launches a detached helper that waits for `ISLA.exe` exit, runs `msiexec /i <msi> /passive /norestart`, and relaunches `ISLA.exe`.

## 2. Spec Gaps Between `requirements.md` and `notchpixel_description.md`

The following observable NotchPixel features are not yet explicitly numbered in `FR-001`–`FR-019` and need formal inclusion/prioritization:

1. **Calls & Privacy Dot:** Global `Ctrl+Alt+M` Windows mic mute, active-mic call timer, speaker/mic selector, camera mirror preview, live mic/cam/screen-capture dot.
2. **OS Flyout Replacement:** Intercepting or overriding Windows volume, brightness, battery, and headphone flyouts without fragile unsupported hooks.
3. **Creator / Streamer Tools:** Twitch/YouTube chat drawer, OBS Studio WebSocket integration (REC/LIVE pill + scene + hotkeys), render-folder export watcher, `Ctrl+Alt+C` screen color picker, screenshots/snips/screen recording.
4. **Localization:** 21-language localization pipeline (`en-US` baseline in M1, localized resources before M10).
5. **Optional Bottom Taskbar:** `requirements.md` Section 7 excludes Explorer/shell replacement unless separately approved; keep deferred behind a dedicated ADR and explicit opt-in/recovery verification.

## 3. Pending Visual & Behavioral Reference Capture

The installed reference app (`KOREINDUSTRIES.NotchPixel 0.5.141.0`) has not yet been visually measured in interactive desktop sessions for:
- Exact collapsed/compact/expanded pixel dimensions and corner radii at 100%, 125%, and 150% DPI.
- Hover open delay, dismissal hysteresis, and non-activating click-through rules (`WS_EX_NOACTIVATE` vs interactive controls).
- Exact easing curves and transition durations for state expansion, content cross-fade, and pill stacking.
- Exact behavior on sleep/resume, monitor unplug, and borderless fullscreen games.
