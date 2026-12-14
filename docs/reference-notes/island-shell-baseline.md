# ISLA — Island Shell Reference Baseline (Milestone 2)

> **Purpose:** Document observable shell requirements from [notchpixel_description.md](../../notchpixel_description.md) alongside ISLA's initial baseline values prior to live interactive visual measurement of `NotchPixel`.
>
> **Important:** Numerical dimensions, timing values, and color hex codes below that were not directly measured from a running NotchPixel window are explicitly marked **Assumed Baseline** per [design.md](../../design.md).

## 1. Observable Behavior (Verified from Reference Description)

- **Placement modes:** Supports either a notch hanging flush from the top edge of the display or a floating island offset just below the top edge, centered horizontally (with configurable horizontal offset and display selection).
- **Click & focus behavior:** Resting the pointer on the island opens the card; moving away closes it. Must not steal clicks from underlying windows outside the island or steal window focus when interacted with passively.
- **Auto-hide option:** Can remain hidden until the pointer rests on the top screen edge (with configurable open delay).
- **Per-app & fullscreen rules:** Supports per-app rules; in borderless/windowed fullscreen games, steps aside or slims down into a compact bar.
- **Accessibility & reduced motion:** Keyboard navigation (`Escape` to dismiss, focusable controls when explicitly focused) and Windows reduced-motion compliance.

## 2. Initial Shell Geometry & Timing Tokens (Assumed Baseline)

| State / Property | Assumed Baseline Value | Notes |
|---|---|---|
| **Collapsed pill** | `156 x 32` DIPs (`CornerRadius: 16`) | Idle top pill with live status indicator dot |
| **Compact pill** | `264 x 36` DIPs (`CornerRadius: 18`) | Active background status / brief pill |
| **Expanded card** | `420 x 216` DIPs (`CornerRadius: 22`) | Interactive panel card with module summary & quick actions |
| **Top-edge margin** | `0` DIPs (Notch mode) / `8` DIPs (Floating mode) | Configurable in Settings |
| **Hover open delay** | `160 ms` | Prevents accidental flicker when moving across top edge |
| **Hover close delay** | `280 ms` | Grace window when moving pointer between pill and card |
| **Surface palette** | `#F20E131B` fill, `#2EFFFFFF` 1px stroke | Obsidian translucent pill matching [isla-256.png](../../assets/isla-256.png) |

## 3. Win32 / WinUI 3 Shell Contract

- **Transparency:** `Microsoft.UI.Composition` transparent `SystemBackdrop` + `DwmExtendFrameIntoClientArea(-1)` + `DwmEnableBlurBehindWindow` empty region + `OverlappedPresenter.SetBorderAndTitleBar(false, false)` + `DWMWA_WINDOW_CORNER_PREFERENCE = DWMWCP_DONOTROUND`.
- **Non-activating & switcher suppression:** `WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE`, `AppWindow.IsShownInSwitchers = false`, and `WM_MOUSEACTIVATE` returning `MA_NOACTIVATE` unless explicit keyboard focus mode is requested.
- **Click passthrough outside pill:** `AppWindow` bounds resize tightly to the active visual state (`Collapsed`, `Compact`, `Expanded`) so surrounding screen pixels pass clicks straight to underlying windows.
- **Lifecycle resilience:** Subclass window proc handles `WM_DISPLAYCHANGE`, `WM_DPICHANGED`, `WM_SETTINGCHANGE`, and `WM_POWERBROADCAST` resume events to re-clamp and re-position safely.
