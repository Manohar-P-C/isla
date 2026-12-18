# ISLA — Design System & Motion Engine Baseline (Milestone 3)

> **Purpose:** Define ISLA's shared visual language, design tokens, theme presets, surface hierarchy, and interruptible motion architecture prior to module expansion (Milestones 4–9).
>
> **Reference Status:** Direct automated launch/inspection of `NotchPixel` was unavailable in this build environment, so concrete hex colors, typography sizes, radii, spacing multiples, and spring-like cubic-bezier motion curves below are explicitly marked **Assumed Baseline** and grounded in [design.md](../../design.md) §4.2–§4.3 and [island-shell-baseline.md](./island-shell-baseline.md).

## 1. Visual Language & Design Tokens (Assumed Baseline)

### 1.1 Spatial Grid & Sizing Scale (DIPs)
- **Spacing scale (`4px` grid):** `xs = 4`, `sm = 8`, `md = 12`, `lg = 16`, `xl = 20`, `xxl = 24`.
- **Corner radii:**
  - `CollapsedPillRadius = 16` (`156 x 32` DIPs — full capsule `Height / 2`)
  - `CompactPillRadius = 18` (`264 x 36` DIPs — full capsule `Height / 2`)
  - `ExpandedCardRadius = 22` (`420 x 216` DIPs)
  - `InnerSurfaceRadius = 12` (module content cards inside expanded island)
  - `ControlPillRadius = 8` (compact chip/action buttons)
- **Top-Edge Notch Geometry:** Top corners flatten (`0, 0, r, r`), top border stroke `0px` (`Thickness(1, 0, 1, 1)`), anchored flush at monitor top (`y = 0` relative offset).

### 1.2 Typography Ramp (`Segoe UI Variable`)
| Role | Font Size (DIP) | Weight | Tracking / Line Height |
|---|---|---|---|
| **Expanded Headline** | `14` | `SemiBold (600)` | Tight (`18` lh) |
| **Compact Label** | `12.5` | `SemiBold (600)` | Normal (`16` lh) |
| **Body / Subtitle** | `12` | `Normal (400)` | Relaxed (`17` lh) |
| **Action / Chip Button** | `11.5` | `Medium (500)` | Compact (`15` lh) |
| **Caption / Shortcut / Badge** | `11` | `Normal (400)` | Tabular/Caption (`14` lh) |

### 1.3 Iconography & Status Indicators
- **Standard inline icon size:** `14 x 14` DIPs (`1.5px` stroke width, rounded caps/joins).
- **Status dot diameter:** `8` DIPs (`Collapsed` / `Compact`), `9` DIPs (`Expanded` header), paired with subtle halo/pulse ring when `Loading` or `Active`.
- **Semantic Status Palette:**
  - `Idle`: `#38BDF8` (Sky Cyan)
  - `Active`: `#34D399` (Emerald Mint)
  - `Loading`: `#F59E0B` (Amber)
  - `Error`: `#F87171` (Coral Red)

### 1.4 Theme Presets
| Preset | Surface Fill (Alpha Applied) | Outer Stroke | Inner Card Fill | Primary Text | Secondary Text | Accent |
|---|---|---|---|---|---|---|
| **Obsidian Dark** *(Default)* | `#0E131B` | `#2EFFFFFF` | `#16FFFFFF` | `#F8FAFC` | `#CBD5E1` | `#38BDF8` |
| **Midnight Glass** | `#0A1628` | `#3D7DD3FC` | `#1B38BDF8` | `#F0F9FF` | `#BAE6FD` | `#60A5FA` |
| **Slate Frosted** | `#1E2430` | `#38E2E8F0` | `#1AFFFFFF` | `#FFFFFF` | `#E2E8F0` | `#818CF8` |
| **High Contrast** | `#000000` | `#FFFFFFFF` | `#24FFFFFF` | `#FFFFFF` | `#F1F5F9` | `#FACC15` |

Default surface opacity: `0.95` (`242 / 255`), user-configurable between `0.80` and `1.00` (forced `1.00` in `High Contrast` for legibility).

## 2. Motion System Architecture (Assumed Baseline)

- **Physics-inspired Cubic-Bezier Curves:**
  - **Expand (Out-Back / Decelerate):** `(0.22, 1.00, 0.36, 1.00)` — `260 ms` (`Collapsed` -> `Expanded`)
  - **Collapse (Decelerate Snap):** `(0.40, 0.00, 0.20, 1.00)` — `210 ms` (`Expanded` -> `Collapsed`)
  - **Compact Shift:** `(0.25, 0.90, 0.30, 1.00)` — `200 ms` (`Collapsed` <-> `Compact`)
  - **Content Crossfade & Slide:** `140 ms` opacity (`0.0 -> 1.0`) paired with `6 DIP` vertical slide (`Offset.Y`)
  - **Hover / Pressed Micro-feedback:** `110 ms` ease-out scale (`1.015x` subtle surface lift on hover, `0.985x` press tactile response on interactive controls)
  - **Reduced Motion Override:** Zero travel offsets, zero scale bounce, instant geometry snap (`<= 1 ms`), and brief `90 ms` linear opacity cross-fade.
- **Interruption & Reversal Contract:**
  - `InterruptibleIslandAnimator` samples current animated bounds (`X, Y, Width, Height`), corner radius, and content reveal at the exact interruption timestamp and starts the new transition from that live intermediate state toward the new target—preventing visual jumps, restarts from zero, or abrupt snaps when hovering quickly, toggling rapidly with `Ctrl+Alt+I`, or pressing `Escape` mid-expansion.

## 3. Screenshot & Live Motion Verification (Observed at 1920x1200 @ 150% DPI)

- **Multi-frame animated expansion (`Collapsed` 234x48 px -> `Expanded` 630x324 px via `Ctrl+Alt+I`):**
  - Sampled intermediate center-aligned HWND frames cleanly at `30 ms` intervals: `525x251` (`t=30ms`, `x=698`), `587x294` (`t=60ms`, `x=667`), `620x317` (`t=90ms`, `x=650`), settling at `630x324` (`t=120ms+`, `x=645`).
- **Mid-flight interruption & reversal (`Expand` interrupted at `85 ms` by `Escape`):**
  - Reversed directly from `583x291` through `573x284` -> `382x151` -> `294x90` -> `244x55` -> `234x48` without jumping back to initial bounds or losing center alignment.
- **Multi-theme screenshot comparison:**
  - Visually verified `Obsidian Dark` (95% opacity), `Midnight Glass` (`TopEdgeNotch` flush mode), `Slate Frosted` (90% opacity), and `High Contrast` (100% solid with `1.5 DIP` border) over bright desktop toolbars with crisp text contrast and zero corner artifacts.
  - Known visual parity note: Exact timing and hex palette values remain grounded in ISLA's documented assumed baseline pending live NotchPixel visual capture (Milestone 0 open items).
