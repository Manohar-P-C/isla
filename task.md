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

-   [ ] Create transparent floating island window.
-   [ ] Implement window styles, Z-order, activation, and taskbar
    behavior.
-   [ ] Implement top-edge positioning and configurable offsets.
-   [ ] Implement display enumeration and display selection.
-   [ ] Handle monitor changes and mixed DPI scaling.
-   [ ] Implement collapsed, compact, and expanded layout states.
-   [ ] Implement hover and click interactions.
-   [ ] Implement keyboard focus and escape/dismiss behavior.
-   [ ] Test fullscreen and maximized applications.
-   [ ] Test sleep, resume, resolution changes, and app restart.

**Exit criteria:** Stable, correctly positioned island with real desktop
interaction.

## Milestone 3 --- Design system and motion engine

-   [ ] Define design tokens from reference measurements.
-   [ ] Implement reusable surfaces, typography, icons, and spacing.
-   [ ] Implement reusable animation and transition primitives.
-   [ ] Match reference expansion/collapse behavior.
-   [ ] Support animation interruption and reversal.
-   [ ] Add reduced-motion support.
-   [ ] Add theme and appearance infrastructure.
-   [ ] Perform screenshot-based visual comparisons.

**Exit criteria:** Core island visuals and transitions meet the agreed
reference baseline.

## Milestone 4 --- Module framework

-   [ ] Define module contracts and lifecycle.
-   [ ] Define event bus and state model.
-   [ ] Define module registration and activation.
-   [ ] Define shared loading, empty, error, and permission states.
-   [ ] Define module settings and persistence interfaces.
-   [ ] Add module isolation and error recovery.
-   [ ] Add module framework tests.

**Exit criteria:** A sample module can be registered, activated,
deactivated, and tested without modifying the island shell.

## Milestone 5 --- Everyday modules

### Media

-   [ ] Detect Windows media sessions.
-   [ ] Display metadata and artwork when available.
-   [ ] Implement playback controls.
-   [ ] Implement progress and seek where supported.
-   [ ] Add lyrics provider integration only after provider/licensing
    review.
-   [ ] Test unsupported and unavailable media sessions.

### Clipboard

-   [ ] Implement clipboard monitoring with user consent.
-   [ ] Support text, image, and link previews.
-   [ ] Add history, search, pin, delete, and clear-all.
-   [ ] Add retention settings and sensitive-app exclusions.
-   [ ] Test large content and clipboard permission failures.

### File shelf

-   [ ] Implement drag-and-drop.
-   [ ] Implement recent and pinned files.
-   [ ] Add open and reveal-in-Explorer actions.
-   [ ] Add safe copy/transfer progress and error states.
-   [ ] Test file names, large files, and interrupted operations.

**Exit criteria:** Each module works end-to-end and passes its
acceptance checklist.

## Milestone 6 --- Widgets and notifications

-   [ ] Clock and world clock.
-   [ ] Calendar integration.
-   [ ] Reminders and to-do.
-   [ ] Timer and stopwatch.
-   [ ] Weather provider and failure handling.
-   [ ] Supported battery/device indicators.
-   [ ] Windows notification integration.
-   [ ] Notification history and quiet hours.
-   [ ] Per-widget and per-app settings.
-   [ ] Persistence and time-zone/DST tests.

## Milestone 7 --- System and performance integrations

-   [ ] Inventory supported Windows system-control APIs.
-   [ ] Implement only verified controls.
-   [ ] Add permission and unsupported-device messaging.
-   [ ] Implement CPU and memory metrics.
-   [ ] Investigate reliable GPU and temperature data sources.
-   [ ] Investigate FPS measurement with safe, supported methods.
-   [ ] Implement overlay suppression and fullscreen behavior.
-   [ ] Test performance overhead and anti-cheat compatibility
    boundaries.

## Milestone 8 --- Phone companion / PC Deck

-   [ ] Define pairing flow and threat model.
-   [ ] Implement authenticated pairing.
-   [ ] Implement encrypted local communication.
-   [ ] Build companion PWA.
-   [ ] Implement remote media controls.
-   [ ] Implement authorized pointer and keyboard controls.
-   [ ] Implement file transfer with confirmation and progress.
-   [ ] Add device revocation and connection status.
-   [ ] Test network changes, reconnects, and unauthorized clients.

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
