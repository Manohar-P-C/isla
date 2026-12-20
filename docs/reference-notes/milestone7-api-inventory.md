# ISLA — System Controls & Performance API Inventory (Milestone 7)

> **Purpose:** Record verified Windows 10/11 user-mode APIs used by ISLA's `SystemControls` and `Gaming` modules, explicitly separating supported controls/telemetry from unsupported or anti-cheat-incompatible mechanisms.

## 1. Windows System Control Inventory

| Control Area | Windows API / Mechanism | Admin Required | Verification Outcome on Win11 x64 | ISLA Handling |
|---|---|---|---|---|
| **Master Speaker Volume & Mute** | WASAPI COM (`IMMDeviceEnumerator` -> `IAudioEndpointVolume`) | No | Verified (`eRender`, `eConsole`) | Full read/write slider (`0–100%`) + Mute toggle; surfaces disabled if no render device exists. |
| **Microphone Mute & Active Mic State** | WASAPI COM (`eCapture`, `eCommunications` `IAudioEndpointVolume` + `IAudioSessionManager2`) | No | Verified | Mic mute toggle + active capture indicator; disabled cleanly if no capture endpoint exists. |
| **Internal Panel Brightness** | Win32 `\\.\LCD` (`CreateFileW` + `IOCTL_VIDEO_QUERY_DISPLAY_BRIGHTNESS` `0x230498` / `SET` `0x23049C`) | No | Verified (`20%` read on Lenovo eDP panel) | Used first for integrated laptop displays. |
| **External Monitor Brightness** | `dxva2.dll` (`GetPhysicalMonitorsFromHMONITOR` -> `Get/SetMonitorBrightness`) | No | Verified fallback (`HDR` panel returns DDC/CI error `0xC0262589`) | Fallback for external DDC/CI displays; slider disables cleanly with explicit reason when neither LCD nor DDC/CI succeeds. |
| **Wi-Fi & Bluetooth Radios** | WinRT `Windows.Devices.Radios.Radio` (`GetRadiosAsync`, `RequestAccessAsync`, `SetStateAsync`) | No | Verified (`Allowed`, `Wi-Fi On`, `Bluetooth Off`) | Toggle switches enabled when `RadioAccessStatus == Allowed`; surfaces permission/settings link if denied by OS policy/user. |
| **Night Light, Focus Assist, Screen Snip** | Windows URI Launchers (`ms-settings:nightlight`, `ms-settings:quiethours`, `ms-screenclip:`) | No | Documented Windows Settings / Snipping URIs | Exposed explicitly as **Open Settings / Launch Tool** actions rather than disguised as direct state toggles, because Windows lacks a stable documented non-internal write API for Night Light / Focus Assist. |

## 2. Performance & Telemetry Inventory

| Metric | Source API / Method | Admin Required | Anti-Cheat / Stability Boundary | ISLA Behavior |
|---|---|---|---|---|
| **System CPU Utilization (%)** | Win32 `GetSystemTimes(idle, kernel, user)` delta | No | Pure user-mode OS counter; zero process handles | Always enabled when `Gaming` sampling is active; paused when deactivated/hidden. |
| **Physical Memory (GB, %)** | Win32 `GlobalMemoryStatusEx(MEMORYSTATUSEX)` | No | Zero process handles | Always available (`Used GB / Total GB` & `%`). |
| **GPU Engine % & Adapter VRAM** | DXGI `CreateDXGIFactory1` (`IDXGIAdapter3`) + `pdh.dll` (`\GPU Engine(*engtype_3D)\Utilization Percentage`) | No | Standard WDDM performance counter + DXGI adapter query; zero DLL injection | Verified live (`Intel(R) Arc(TM) Graphics`, `173` PDH 3D samples); reports UMA Shared/Dedicated distinction cleanly and marks unavailable if PDH returns no counters. |
| **System Thermal Reading (°C)** | `pdh.dll` (`\Thermal Zone Information(*)\Temperature`, Kelvin -> °C) | No | Read-only ACPI PDH counter; avoids kernel ring-0 drivers (WinRing0/etc.) | Verified (`\_tz.tz00 = 301 K / 27.9 °C`); labeled `ACPI Thermal Zone` and marked unavailable if absent or out-of-range (`< 200 K` / `> 450 K`). Per-core CPU die temperatures are intentionally omitted rather than loading kernel drivers. |
| **FPS / Frame Cadence** | `dwmapi.dll` `DwmGetCompositionTimingInfo` (compositor Hz) | No | Never injects DXGI/Vulkan Present hooks (`CreateRemoteThread`, Detours); avoids anti-cheat/EAC/Vanguard conflict | Exposes **DWM Compositor Cadence (Hz)** cleanly and explicitly labels hooked per-game FPS as `Unavailable (Non-invasive: avoids DLL injection & anti-cheat conflict)`. |
| **ISLA Process Overhead** | `Process.GetCurrentProcess()` (`WorkingSet64`, `TotalProcessorTime`) | No | Self-measurement only | Displayed directly inside ISLA's `Perf` view for ongoing `NFR-002` verification. |

## 3. Overlay Suppression & Protected-Process Boundaries

- `FullscreenDetector` evaluates `SHQueryUserNotificationState`, foreground window bounds/caption state, and queries the foreground PID using **least-privilege `PROCESS_QUERY_LIMITED_INFORMATION` (`0x1000`)**.
- If Windows returns `ERROR_ACCESS_DENIED` (e.g., Protected Process Light / anti-cheat titles or elevated games), ISLA marks `IsProtectedProcess = true` cleanly without probing protected memory, elevating privileges, or hooking DirectX/OpenGL swapchains.
- Per-app rules (`IslandShellSettings.OverlayAppRules`) allow users to force `Hide`, `KeepCompact`, or `KeepVisible` per executable stem cleanly across restarts.

## 4. Live Hardware & Overhead Verification (`v0.7.0`, Windows 11 x64)

- **Idle Shell Overhead (Collapsed)**: `0.375%` host CPU over 3 s sampling (`0.316%` initial capture), `232.8 MB` working set (`43` threads); `GamingPerformanceModule` sampling loop stays completely stopped when deactivated, paused, or suppressed.
- **Active Perf Sampling Overhead**: `263.3 MB` working set (`42` threads; `ISLA 251.9 MB` reported in-panel).
- **Verified Live Hardware Telemetry**:
  - **Audio Output**: `Speakers (Realtek(R) Audio)` (`34%`, WASAPI `eRender`).
  - **Microphone**: `Microphone Array (Intel(R) Smart Sound Technology for Digital...)` ready (WASAPI `eCapture` + `IAudioSessionManager2`).
  - **Brightness**: `Integrated LCD · 20%` (`\\.\LCD` IOCTL).
  - **Radios**: `Wi-Fi: On`, `BT: Off` (`RadioAccessStatus == Allowed`).
  - **Metrics**: `Intel(R) Arc(TM) Graphics` (`3.6%` 3D PDH, `0 / 9009 MB Shared GPU Memory`), `CPU Utilization 10.5%`, `System Memory 61%` (`9.5 / 15.4 GB`), `ACPI Thermal Zone 27.9 °C`, `Display DWM · 60 Hz`.
