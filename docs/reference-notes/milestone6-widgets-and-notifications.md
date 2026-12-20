# ISLA — Widgets & Notifications Baseline (Milestone 6)

> **Purpose:** Document the architecture, platform boundaries, time-zone/DST correctness, external provider resilience, and persistence tables for ISLA's Widgets and Notifications modules.

## 1. SQLite Schema v4 (`ISLA.Storage`)

Migration `004_create_widgets_and_notifications_tables` adds four persistent tables:
- `world_clocks`: saved remote time-zone clocks (`id`, `label`, `time_zone_id`, `sort_order`, `created_utc`).
- `todo_items`: pinnable and completable tasks (`id`, `title`, `is_completed`, `is_pinned`, `due_utc`, `created_utc`).
- `reminder_items`: due and snoozable reminders (`id`, `title`, `due_utc`, `is_completed`, `snoozed_until_utc`, `notified`, `created_utc`).
- `notifications_history`: active/historical notifications (`id`, `source_app`, `source_display_name`, `title`, `body`, `category`, `is_read`, `is_dismissed`, `external_id`, `created_utc`).

## 2. Widgets Module (`isla.widgets`)

- **Clock & World Clock (`ClockWorldClockHelper`):** Formats local and saved world times across 12h/24h + optional seconds, resolves `TimeZoneInfo` safely (including IANA & Windows zone IDs and spring-forward/fall-back DST transitions), and displays UTC offsets and DST indicators.
- **Timer & Stopwatch:** Anchored against `TimeProvider` UTC deltas rather than frame counters, preventing drift across sleep/resume; timer completion publishes `AppNotificationEvent` on `IIslaEventBus`.
- **Calendar (`WindowsCalendarBackend`) & Reminders/To-Do:** Attempts read-only access to `Windows.ApplicationModel.Appointments.AppointmentManager`, surfacing honest status/permission messaging when unavailable or empty. Reminders evaluate due timestamps (including snoozes) and emit `AppNotificationEvent` once per due window.
- **Weather (`OpenMeteoWeatherProvider`):** Uses keyless Open-Meteo geocoding + forecast APIs (`8s` request timeout, `128 KB` bounded response guard, `15`-minute auto-refresh throttle, and geocode caching). External lookups remain idle until the user explicitly sets a city; network/timeout/429/JSON errors preserve cached readings marked stale (`IsStaleCache`).
- **Battery & Device Indicators (`Win32PowerBatteryService`):** Queries Win32 `GetSystemPowerStatus` for battery presence, AC/charging status, Battery Saver, and remaining time (`300 ms` bounded AEP probe for connected Bluetooth/HID battery levels), explicitly noting desktop AC systems and unsupported peripherals.
- **Per-Widget Settings:** `WidgetSettingsModel` persists visibility flags (`Clock`, `Timer`, `Calendar`, `Reminders`, `Todo`, `Weather`, `Power`) configurable in `MainWindow` Settings.

## 3. Notifications Module (`isla.notifications`)

- **Unified Sources:** Subscribes to `AppNotificationEvent` via `IIslaEventBus` (timer completions, due reminders) alongside `IWindowsNotificationBridge` (`Windows.UI.Notifications.Management.UserNotificationListener`).
- **Unpackaged Desktop Identity Handling:** On unpackaged WinUI 3 builds (`WindowsPackageType=None`), Windows `UserNotificationListener` may report packaged-identity restriction; `WindowsNotificationListenerBridge` classifies permission/support states safely so ISLA internal alerts, Quiet Hours, history, and per-app mute rules continue working without error dialogs.
- **Quiet Hours & Per-App Mute Rules (`QuietHoursEvaluator`):** Evaluates same-day and midnight-crossing schedules (e.g., `22:00`–`07:00`) against `TimeZoneInfo.ConvertTime` across DST transitions, plus manual Do-Not-Disturb (`toggle-dnd`) and per-app mute toggles persisted in module settings JSON.
