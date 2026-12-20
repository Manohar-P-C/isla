# ISLA --- Implementation Task Plan

## Working rules

-   Build ISLA independently; do not fork or copy proprietary
    implementation or assets.
-   Treat NotchPixel as the behavioral and visual reference.
-   Inspect and document reference behavior before implementing each
    feature.
-   Do not mark a task complete because a static UI exists.
-   Keep `main` buildable. Use short-lived feature branches and
    pull-request-style reviews.
-   Add tests and update documentation with every meaningful feature.
-   Record deviations and blockers rather than silently reducing scope.

## Milestone 0 --- Project discovery and reference audit

-   [x] Confirm target Windows versions and x64 support.
-   [x] Confirm installed Visual Studio / Windows SDK / .NET tooling.
-   [ ] Inspect the available NotchPixel version and make a feature
    inventory.
-   [ ] Capture reference screenshots for every accessible module and
    state.
-   [ ] Record dimensions, typography, colors, spacing, blur, shadows,
    radii, and opacity.
-   [ ] Record hover, click, keyboard, expanded, dismissed, loading, and
    error behavior.
-   [ ] Record animation timing, easing, and interruption behavior.
-   [ ] Record startup, settings, persistence, multi-monitor, DPI, and
    fullscreen behavior.
-   [x] Create a feature-to-ISLA parity matrix.
-   [x] Record uncertain or unavailable reference behaviors as open
    questions.

**Exit criteria:** Reference inventory and measurable first-milestone
specification are reviewed.

## Milestone 1 --- Repository and application foundation

-   [x] Create Git repository and initial `main` branch.
-   [x] Create solution and modular project structure.
-   [x] Pin .NET, Windows App SDK, and package versions.
-   [x] Configure nullable reference types, analyzers, formatting, and
    build warnings.
-   [x] Add dependency injection and application startup lifecycle.
-   [x] Add structured logging with privacy-safe defaults.
-   [x] Add CI build and test workflow.
-   [x] Add README with setup, build, run, and troubleshooting
    instructions.
-   [x] Add architecture decision record for major technology choices.

**Exit criteria:** Clean checkout builds and launches a minimal ISLA
app.

## Milestone 2 --- Island window and native desktop behavior

-   [x] Create transparent floating island window.
-   [x] Implement window styles, Z-order, activation, and taskbar
    behavior.
-   [x] Implement top-edge positioning and configurable offsets.
-   [x] Implement display enumeration and display selection.
-   [x] Handle monitor changes and mixed DPI scaling.
-   [x] Implement collapsed, compact, and expanded layout states.
-   [x] Implement hover and click interactions.
-   [x] Implement keyboard focus and escape/dismiss behavior.
-   [ ] Test fullscreen and maximized applications.
-   [ ] Test sleep, resume, resolution changes, and app restart.

**Exit criteria:** Stable, correctly positioned island with real desktop
interaction.

## Milestone 3 --- Design system and motion engine

-   [x] Define design tokens from reference measurements.
-   [x] Implement reusable surfaces, typography, icons, and spacing.
-   [x] Implement reusable animation and transition primitives.
-   [x] Match reference expansion/collapse behavior.
-   [x] Support animation interruption and reversal.
-   [x] Add reduced-motion support.
-   [x] Add theme and appearance infrastructure.
-   [x] Perform screenshot-based visual comparisons.

**Exit criteria:** Core island visuals and transitions meet the agreed
reference baseline.

## Milestone 4 --- Module framework

-   [x] Define module contracts and lifecycle.
-   [x] Define event bus and state model.
-   [x] Define module registration and activation.
-   [x] Define shared loading, empty, error, and permission states.
-   [x] Define module settings and persistence interfaces.
-   [x] Add module isolation and error recovery.
-   [x] Add module framework tests.

**Exit criteria:** A sample module can be registered, activated,
deactivated, and tested without modifying the island shell.

## Milestone 5 --- Everyday modules

### Media

-   [x] Detect Windows media sessions.
-   [x] Display metadata and artwork when available.
-   [x] Implement playback controls.
-   [x] Implement progress and seek where supported.
-   [ ] Add lyrics provider integration only after provider/licensing
    review.
-   [x] Test unsupported and unavailable media sessions.

### Clipboard

-   [x] Implement clipboard monitoring with user consent.
-   [x] Support text, image, and link previews.
-   [x] Add history, search, pin, delete, and clear-all.
-   [x] Add retention settings and sensitive-app exclusions.
-   [x] Test large content and clipboard permission failures.

### File shelf

-   [x] Implement drag-and-drop.
-   [x] Implement recent and pinned files.
-   [x] Add open and reveal-in-Explorer actions.
-   [x] Add safe copy/transfer progress and error states.
-   [x] Test file names, large files, and interrupted operations.

**Exit criteria:** Each module works end-to-end and passes its
acceptance checklist.

## Milestone 6 --- Widgets and notifications

-   [x] Clock and world clock.
-   [x] Calendar integration.
-   [x] Reminders and to-do.
-   [x] Timer and stopwatch.
-   [x] Weather provider and failure handling.
-   [x] Supported battery/device indicators.
-   [x] Windows notification integration.
-   [x] Notification history and quiet hours.
-   [x] Per-widget and per-app settings.
-   [x] Persistence and time-zone/DST tests.

## Milestone 7 --- System and performance integrations

-   [x] Inventory supported Windows system-control APIs.
-   [x] Implement only verified controls.
-   [x] Add permission and unsupported-device messaging.
-   [x] Implement CPU and memory metrics.
-   [x] Investigate reliable GPU and temperature data sources.
-   [x] Investigate FPS measurement with safe, supported methods.
-   [x] Implement overlay suppression and fullscreen behavior.
-   [x] Test performance overhead and anti-cheat compatibility
    boundaries.

## Milestone 8 --- Phone companion / PC Deck

-   [x] Define pairing flow and threat model.
-   [x] Implement authenticated pairing.
-   [x] Implement encrypted local communication.
-   [x] Build companion PWA.
-   [x] Implement remote media controls.
-   [x] Implement authorized pointer and keyboard controls.
-   [x] Implement file transfer with confirmation and progress.
-   [x] Add device revocation and connection status.
-   [x] Test network changes, reconnects, and unauthorized clients.

## Milestone 9 --- AI-agent monitor and web drawer

-   [ ] Identify documented, user-authorized agent status sources.
-   [ ] Implement source adapters.
-   [ ] Display agent status with source and freshness.
-   [ ] Handle missing, stale, and malformed status data.
-   [ ] Implement pinned web destinations.
-   [ ] Implement app shortcuts and launcher.
-   [ ] Review shell-related features for reversibility and safety.

## Milestone 10 --- Settings, startup, and release readiness

-   [ ] Complete settings UI.
-   [ ] Implement startup behavior with clear user consent.
-   [ ] Implement versioned SQLite migrations.
-   [ ] Add diagnostics export with sensitive-data safeguards.
-   [ ] Add update strategy and release channel.
-   [ ] Add installer and uninstall behavior.
-   [ ] Test clean install, upgrade, rollback, and uninstall.
-   [ ] Test supported Windows versions and hardware configurations.
-   [ ] Run accessibility and performance audits.
-   [ ] Complete feature-by-feature parity review.
-   [ ] Document known differences and release notes.

## Suggested Git workflow

-   `main` --- stable, buildable branch.
-   `feature/island-window`
-   `feature/animation-engine`
-   `feature/media-module`
-   `feature/clipboard-module`
-   `feature/file-shelf`
-   `feature/widgets`
-   `feature/phone-companion`

Merge only after build, tests, and review pass.

## Definition of done for every task

-   [ ] Implementation is functional, not a placeholder.
-   [ ] Reference behavior has been checked.
-   [ ] Loading, empty, error, and permission states are handled.
-   [ ] Tests pass.
-   [ ] No known critical regression.
-   [ ] Accessibility and privacy have been considered.
-   [ ] Documentation and parity notes are updated.
