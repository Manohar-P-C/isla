# ISLA --- Design Specification

> **Product objective:** Build an independently implemented Windows
> desktop companion that targets the same observable feature set,
> interaction quality, visual polish, and animation fidelity as
> NotchPixel.
>
> **Important scope clarification:** "Exact first copy" is the product
> ambition: pursue feature and experience parity with the reference. Do
> not copy or redistribute NotchPixel's proprietary source code, private
> assets, branding, or licensed material. Recreate behavior and visual
> patterns independently, using original code and assets. Where a
> reference behavior cannot be verified, document the assumption rather
> than inventing parity.

## 1. Product vision

ISLA is a native Windows desktop companion centered on a floating,
interactive island near the top edge of the display. It should feel
cohesive, responsive, unobtrusive, and polished---not like a web page
placed over the desktop.

The island is the primary interaction surface. It hosts compact live
indicators and expands into contextual panels for modules such as media,
clipboard, file shelf, widgets, notifications, system controls, gaming,
phone connectivity, and AI-agent status.

## 2. Design principles

1.  **Reference-led fidelity:** inspect the current NotchPixel
    application and record exact dimensions, spacing, colors, states,
    transitions, timing, and behavior before implementing each
    corresponding feature.
2.  **Native desktop behavior:** use Windows windowing, input, media,
    notification, and system APIs where appropriate.
3.  **Motion with purpose:** animations must communicate state changes,
    preserve continuity, and avoid unnecessary movement.
4.  **One coherent system:** all modules use shared typography, spacing,
    surfaces, icons, motion tokens, and interaction rules.
5.  **Functional UI:** no decorative controls that do nothing;
    unsupported actions must be clearly disabled or marked as not yet
    implemented.
6.  **Accessibility:** keyboard navigation, readable contrast, scalable
    text, and reduced-motion support.
7.  **Performance:** remain responsive and low-overhead while idle;
    avoid polling when event-driven APIs are available.

## 3. Reference capture and parity process

Before implementing a module, capture and document:

-   Default/collapsed state.
-   Hover, focus, pressed, expanded, loading, empty, error, and disabled
    states.
-   Exact layout proportions and alignment.
-   Typography, icon style, surface treatment, opacity, blur, borders,
    shadows, and corner radii.
-   Animation entry/exit, easing, duration, interruption, and reversal
    behavior.
-   Keyboard, mouse, touch, and system-event behavior.
-   Multi-monitor, DPI scaling, fullscreen, and taskbar interactions.
-   Settings and persistence behavior.

Maintain a `reference-notes/` folder with screenshots, measurements, and
behavior notes created through lawful observation. Do not include
proprietary binaries or extracted assets.

## 4. Main desktop experience

### 4.1 Island shell

-   Floating, top-positioned window with transparent regions.
-   Configurable horizontal position and display selection.
-   Collapsed, compact, expanded, and contextual-panel states.
-   Hover and click interactions, with configurable activation behavior.
-   Correct Z-order and taskbar behavior.
-   Multi-monitor and mixed-DPI support.
-   Respect fullscreen applications and user-selected suppression rules.
-   Restore state after application restart.

### 4.2 Visual language

Create a shared design-token system for:

-   Colors and semantic status colors.
-   Typography scale and weights.
-   Spacing and layout grid.
-   Corner radii.
-   Surface opacity, blur, border, and shadow.
-   Icon sizing and stroke.
-   Motion durations and easing curves.

The exact values must be measured from the reference during the visual
audit. Do not guess and label guessed values as exact.

### 4.3 Motion system

Implement reusable transitions for:

-   Island appearance and dismissal.
-   Width and height expansion.
-   Content cross-fades and slides.
-   Module switching.
-   Progress and waveform updates.
-   Notification arrival and expiry.
-   Hover and pressed feedback.

Animations must be interruptible, avoid layout jumps, and support
Windows reduced-motion preferences.

## 5. Module experience

The following is the target module inventory. Each module must be
validated against the reference before being considered parity-complete.

### Media

-   Detect active media sessions.
-   Display track title, artist, artwork, and playback state when
    available.
-   Play/pause, previous, next, and seek where supported.
-   Lyrics and media details where a reliable provider exists.
-   Handle unavailable metadata and unsupported players gracefully.

### Clipboard

-   Capture supported clipboard formats with user consent and privacy
    controls.
-   History, search, pinning, deletion, and clear-all.
-   Preview text, images, and links.
-   Exclude sensitive applications or content where feasible.
-   Configurable retention and maximum storage.

### File shelf

-   Drag-and-drop files and folders.
-   Recent and pinned items.
-   Copy, open, reveal in Explorer, and remove actions.
-   Clear progress and error states for transfers.
-   Never silently move or delete user files.

### Widgets and productivity

-   Clock and world clocks.
-   Calendar and reminders.
-   Weather, subject to a configured provider.
-   Timers, stopwatch, and to-do items.
-   Battery and device indicators where available.
-   Widget visibility and layout settings.

### Notifications

-   Show supported Windows notifications or app-generated notifications.
-   Notification history, dismissal, and supported actions.
-   Per-app controls and quiet hours.
-   Respect Windows notification privacy settings.

### System controls

-   Expose only controls supported by documented Windows APIs or clearly
    identified integrations.
-   Show actual system state and report permission or hardware
    limitations.
-   Do not present a control as functional if Windows does not permit
    the requested operation.

### Gaming and performance

-   CPU, memory, GPU, temperature, and FPS only where reliable data
    sources exist.
-   Overlay behavior must be tested with fullscreen and protected
    applications.
-   Avoid invasive process injection or anti-cheat circumvention.
-   Clearly identify unavailable metrics.

### PC Deck / phone companion

-   Secure local pairing and explicit authorization.
-   Remote keyboard, pointer, media, and approved control actions.
-   File transfer with confirmation and progress.
-   Authenticated encrypted communication; no unauthenticated
    remote-control endpoint.

### AI-agent monitor

-   Integrate through documented local APIs, files, or user-authorized
    connectors.
-   Display detected agent activity and status with source attribution.
-   Never claim an agent is active without evidence.
-   Treat external agent output as untrusted data.

### Web drawer, launcher, and taskbar-related features

-   Pinned web destinations and app shortcuts.
-   Clear separation between ISLA's launcher/dock and Windows shell
    replacement.
-   Shell-level replacement must be optional, reversible, and separately
    tested.
-   Never disable or replace the user's shell without explicit opt-in
    and a recovery path.

## 6. Settings and personalization

Provide settings for:

-   Launch at startup.
-   Display and position.
-   Island size and behavior.
-   Theme and appearance.
-   Module visibility and ordering.
-   Notifications and quiet hours.
-   Privacy, clipboard retention, and exclusions.
-   Phone pairing and trusted devices.
-   Reduced motion and accessibility.
-   Diagnostics, logs, reset, and update channel.

Persist settings locally and validate migrations.

## 7. Quality bar

A feature is not complete merely because its panel renders. It must
have:

-   Working interactions.
-   Correct success, empty, loading, and error states.
-   Keyboard and accessibility support.
-   Persistence where appropriate.
-   Unit/integration tests where practical.
-   Visual comparison against the reference.
-   Performance and regression checks.
-   Documentation of any known difference from the reference.
