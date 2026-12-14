# ISLA --- Product Requirements

## 1. Objective

Build ISLA from scratch as a Windows desktop companion that aims for the
closest lawful, independently implemented parity with the observable
features and user experience of NotchPixel.

The phrase **"exact first copy"** is treated as a strict product-quality
target for observable functionality, layout, interactions, and
animation---not permission to copy proprietary source code, private
assets, trademarks, or protected material. Use original implementation
and assets. Record all unverified assumptions.

## 2. Target platform

### Initial target

-   Windows 11, x64.
-   Windows 10 support is a compatibility target to assess, not a
    guarantee until tested.
-   Desktop-first experience.
-   Multi-monitor and per-monitor DPI awareness.

### Recommended implementation baseline

-   C# and a currently supported .NET release.
-   WinUI 3 / Windows App SDK for application UI.
-   Win32 interop for window styles, positioning, input, and desktop
    integration.
-   Windows Composition for motion and visual effects where suitable.
-   SQLite for local persistence.
-   WebSocket-based local communication for the phone companion, with
    authenticated pairing.

Pin SDK and package versions in the repository. Confirm current
supported versions before implementation.

## 3. Functional requirements

### FR-001 --- Island window

The application shall provide a floating island that can appear above
normal desktop windows, with transparent background regions,
configurable position, and correct taskbar behavior.

### FR-002 --- Island states

The island shall support collapsed, compact, expanded, contextual,
loading, and error states as required by the active module.

### FR-003 --- Input

The island shall support mouse hover, click, keyboard navigation, and
touch where the platform and hardware support it.

### FR-004 --- Animation

State changes shall use consistent, smooth, interruptible animations.
Motion settings shall include reduced-motion behavior.

### FR-005 --- Display support

The application shall support display selection, monitor changes, mixed
DPI scaling, and safe repositioning after resolution or orientation
changes.

### FR-006 --- Media

The application shall detect supported Windows media sessions and expose
available metadata and transport controls.

### FR-007 --- Lyrics

The application may display synchronized or unsynchronized lyrics
through a documented provider. Provider availability, attribution, and
licensing must be respected.

### FR-008 --- Clipboard

The application shall provide user-configurable clipboard history,
search, preview, pinning, deletion, retention, and privacy exclusions.

### FR-009 --- File shelf

The application shall support drag-and-drop, pinned/recent files,
open/reveal actions, and safe file-transfer progress.

### FR-010 --- Widgets

The application shall support configurable productivity and information
widgets, including clock, calendar, reminders, timers, to-do, weather,
and supported device indicators.

### FR-011 --- Notifications

The application shall provide configurable notification presentation and
history while respecting Windows notification permissions and privacy.

### FR-012 --- System controls

The application shall expose only controls that can be implemented
reliably through supported APIs or explicitly documented integrations.

### FR-013 --- Gaming/performance overlay

The application shall display supported performance metrics and must not
bypass anti-cheat, protected-process, or application security
boundaries.

### FR-014 --- Phone companion

The application shall support secure pairing with a companion interface
for authorized remote controls and file transfer.

### FR-015 --- AI-agent monitoring

The application shall detect and display agent status only from
verifiable, user-authorized data sources.

### FR-016 --- Web drawer and launcher

The application shall provide configurable shortcuts and a web drawer.
Any shell replacement shall be optional and reversible.

### FR-017 --- Personalization

The application shall support themes, module visibility, layout,
position, startup behavior, accessibility, privacy, and notification
settings.

### FR-018 --- Persistence

User settings and supported local history shall persist across restarts
using versioned storage migrations.

### FR-019 --- Updates and diagnostics

The application shall provide a documented update strategy, diagnostic
logs, and a way to export logs without exposing sensitive content by
default.

## 4. Non-functional requirements

### NFR-001 --- Responsiveness

The island shall respond promptly to user input and system events.
Establish measurable latency budgets during the first performance
baseline.

### NFR-002 --- Idle resource use

The app shall minimize CPU, memory, and battery use while idle. Prefer
event-driven updates over tight polling loops.

### NFR-003 --- Reliability

A module failure shall not crash the entire application. Isolate module
errors and provide recovery.

### NFR-004 --- Security

-   Follow least privilege.
-   Do not require administrator privileges for ordinary features unless
    unavoidable and explained.
-   Authenticate and encrypt phone-companion connections.
-   Validate all IPC and network inputs.
-   Store secrets using Windows-supported secure storage.
-   Do not execute arbitrary commands received from the network.

### NFR-005 --- Privacy

-   Clipboard capture must be configurable and transparent.
-   Provide retention limits and clear-history controls.
-   Do not collect telemetry by default without clear disclosure and
    consent.
-   Keep data local unless a feature explicitly requires an external
    provider.

### NFR-006 --- Accessibility

Support keyboard navigation, visible focus, readable contrast, scalable
text, and reduced motion.

### NFR-007 --- Maintainability

Use modular projects, documented interfaces, dependency injection where
useful, automated tests, and clear architecture boundaries.

### NFR-008 --- Compatibility

Test supported Windows builds, display configurations, scaling settings,
sleep/resume, and fullscreen scenarios.

## 5. Suggested solution structure

``` text
ISLA/
├── src/
│   ├── ISLA.App/
│   ├── ISLA.Core/
│   ├── ISLA.Island/
│   ├── ISLA.Windows/
│   ├── ISLA.Modules/
│   │   ├── Media/
│   │   ├── Clipboard/
│   │   ├── FileShelf/
│   │   ├── Widgets/
│   │   ├── Notifications/
│   │   ├── SystemControls/
│   │   ├── Gaming/
│   │   ├── PhoneDeck/
│   │   ├── AgentMonitor/
│   │   └── WebDrawer/
│   └── ISLA.Storage/
├── phone-companion/
├── tests/
├── docs/
│   ├── reference-notes/
│   └── architecture/
├── assets/
└── README.md
```

Adjust project boundaries only through documented architecture
decisions.

## 6. Acceptance criteria

A module is accepted only when:

1.  Its observable reference behavior has been documented.
2.  Required states and interactions are implemented.
3.  Visual comparison has been performed at the same display scale and
    window conditions.
4.  Animations have been checked for timing, easing, interruption, and
    smoothness.
5.  Error, empty, loading, and permission-denied states work.
6.  Data persistence and privacy behavior are verified.
7.  Automated or repeatable manual tests pass.
8.  No critical regression is introduced.
9.  Remaining deviations are documented honestly.

## 7. Out of scope unless separately approved

-   Copying NotchPixel source code, private assets, or proprietary
    binaries.
-   Circumventing Windows security, anti-cheat, DRM, or
    protected-process boundaries.
-   Unauthenticated remote access.
-   Replacing Explorer or the Windows shell without explicit opt-in and
    a tested recovery route.
-   Claiming feature parity for behavior that has not been inspected and
    tested.

## 8. Definition of "parity complete"

ISLA is parity complete only when every in-scope reference feature has
been mapped to an ISLA implementation, tested against documented
reference behavior, and either passed or recorded with a specific known
limitation. A similar-looking mockup is not parity.
