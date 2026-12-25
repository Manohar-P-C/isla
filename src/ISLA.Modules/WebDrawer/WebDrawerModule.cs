using System.Globalization;
using ISLA.Core.Modules;
using ISLA.Windows;

namespace ISLA.Modules.WebDrawer;

/// <summary>
/// ISLA Web Drawer &amp; App Launcher managing validated pinned web destinations, app shortcuts,
/// companion drawer requests, and an optional reversible floating dock strip (strictly separated from Windows shell replacement).
/// </summary>
public sealed class WebDrawerModule : IIslaModule, IDisposable
{
    public const string ModuleId = "isla.webdrawer";

    public const string RefreshActionId = "refresh";
    public const string ToggleDockActionId = "toggle-dock";
    public const string CloseDrawerActionId = "close-drawer";

    public const string AddPresetPrefix = "add-preset:";
    public const string AddWebPrefix = "add-web:"; // add-web:<true|false>|<title>|<url>
    public const string OpenWebPrefix = "open-web:";
    public const string OpenExternalPrefix = "open-external:";
    public const string RemoveWebPrefix = "remove-web:";
    public const string AddShortcutPrefix = "add-shortcut:"; // add-shortcut:<name>|<path>
    public const string LaunchShortcutPrefix = "launch-shortcut:";
    public const string RemoveShortcutPrefix = "remove-shortcut:";

    private static readonly Dictionary<string, (string Title, string Url, bool InDrawer)> Presets =
        new(StringComparer.OrdinalIgnoreCase)
        {
            ["github"] = ("GitHub", "https://github.com", true),
            ["chatgpt"] = ("ChatGPT", "https://chatgpt.com", true),
            ["claude"] = ("Claude", "https://claude.ai", true),
            ["twitch"] = ("Twitch", "https://www.twitch.tv", true),
        };

    private readonly IWebDrawerStore _store;
    private readonly IAppLauncherService _launcher;
    private readonly TimeProvider _timeProvider;
    private readonly SemaphoreSlim _gate = new(1, 1);

    private IModuleContext? _context;
    private WebDrawerSettingsModel _settings = new();
    private List<PinnedWebDestination> _destinations = [];
    private List<AppShortcutItem> _shortcuts = [];
    private string? _activeDrawerUrl;
    private string? _activeDrawerTitle;
    private string? _statusMessage;
    private ModulePresentationSnapshot _snapshot;
    private bool _disposed;

    public WebDrawerModule(
        IWebDrawerStore store,
        IAppLauncherService launcher,
        TimeProvider? timeProvider = null)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(launcher);

        _store = store;
        _launcher = launcher;
        _timeProvider = timeProvider ?? TimeProvider.System;

        Descriptor = new ModuleDescriptor(
            Id: ModuleId,
            DisplayName: "Drawer",
            Description: "Pinned web destinations (embedded drawer or browser), app shortcuts, and reversible quick dock.",
            Glyph: "Drawer",
            DefaultOrder: 100,
            EnabledByDefault: false);

        _snapshot = BuildSnapshot();
    }

    public ModuleDescriptor Descriptor { get; }

    public async Task InitializeAsync(IModuleContext context, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            _context = context;
            ModuleSettingsRecord rec = await context.LoadSettingsAsync(cancellationToken).ConfigureAwait(false);
            _settings = WebDrawerSettingsModel.Parse(rec.SettingsJson);

            _destinations = [.. await _store.LoadDestinationsAsync(cancellationToken).ConfigureAwait(false)];
            _shortcuts = [.. await _store.LoadShortcutsAsync(cancellationToken).ConfigureAwait(false)];

            await PublishDockStateLockedAsync(cancellationToken).ConfigureAwait(false);
            PublishSnapshotLocked();
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task ActivateAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            _destinations = [.. await _store.LoadDestinationsAsync(cancellationToken).ConfigureAwait(false)];
            _shortcuts = [.. await _store.LoadShortcutsAsync(cancellationToken).ConfigureAwait(false)];
            PublishSnapshotLocked();
        }
        finally
        {
            _gate.Release();
        }
    }

    public Task DeactivateAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

    public async Task HandleActionAsync(string actionId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(actionId);

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (string.Equals(actionId, RefreshActionId, StringComparison.OrdinalIgnoreCase))
            {
                _statusMessage = null;
            }
            else if (string.Equals(actionId, ToggleDockActionId, StringComparison.OrdinalIgnoreCase))
            {
                _settings = _settings with { IsBottomDockEnabled = !_settings.IsBottomDockEnabled };
                await SaveSettingsLockedAsync(cancellationToken).ConfigureAwait(false);
                _statusMessage = _settings.IsBottomDockEnabled
                    ? "Optional Quick Dock enabled (Windows taskbar stays untouched and reversible)."
                    : "Optional Quick Dock closed.";
                await PublishDockStateLockedAsync(cancellationToken).ConfigureAwait(false);
            }
            else if (string.Equals(actionId, CloseDrawerActionId, StringComparison.OrdinalIgnoreCase))
            {
                _activeDrawerUrl = null;
                _activeDrawerTitle = null;
                if (_context is not null)
                {
                    await _context.EventBus.PublishAsync(new WebDrawerCloseRequestedEvent(), cancellationToken).ConfigureAwait(false);
                }
            }
            else if (actionId.StartsWith(AddPresetPrefix, StringComparison.OrdinalIgnoreCase))
            {
                string key = actionId[AddPresetPrefix.Length..].Trim();
                if (Presets.TryGetValue(key, out var preset))
                {
                    await AddDestinationLockedAsync(preset.Title, preset.Url, preset.InDrawer, cancellationToken).ConfigureAwait(false);
                }
            }
            else if (actionId.StartsWith(AddWebPrefix, StringComparison.OrdinalIgnoreCase))
            {
                string[] parts = actionId[AddWebPrefix.Length..].Split('|', 3);
                if (parts.Length == 3)
                {
                    bool inDrawer = bool.TryParse(parts[0].Trim(), out bool parsedBool) && parsedBool;
                    await AddDestinationLockedAsync(parts[1], parts[2], inDrawer, cancellationToken).ConfigureAwait(false);
                }
            }
            else if (actionId.StartsWith(OpenWebPrefix, StringComparison.OrdinalIgnoreCase))
            {
                string id = actionId[OpenWebPrefix.Length..].Trim();
                PinnedWebDestination? dest = _destinations.FirstOrDefault(d => string.Equals(d.Id, id, StringComparison.Ordinal));
                if (dest is not null)
                {
                    if (!WebDestinationValidator.TryValidateWebUrl(dest.Url, out string cleanUrl, out string? urlErr))
                    {
                        _statusMessage = urlErr;
                    }
                    else if (dest.OpenInDrawer && _context is not null)
                    {
                        _activeDrawerUrl = cleanUrl;
                        _activeDrawerTitle = dest.Title;
                        _statusMessage = string.Create(CultureInfo.InvariantCulture, $"Opened '{dest.Title}' in Web Drawer.");
                        await _context.EventBus.PublishAsync(new WebDrawerOpenRequestedEvent(cleanUrl, dest.Title), cancellationToken).ConfigureAwait(false);
                    }
                    else
                    {
                        _statusMessage = _launcher.TryOpenWebUrl(cleanUrl, out string? launchErr)
                            ? string.Create(CultureInfo.InvariantCulture, $"Opened '{dest.Title}' in browser.")
                            : $"Failed opening browser: {launchErr}";
                    }
                }
            }
            else if (actionId.StartsWith(OpenExternalPrefix, StringComparison.OrdinalIgnoreCase))
            {
                string target = actionId[OpenExternalPrefix.Length..].Trim();
                PinnedWebDestination? byId = _destinations.FirstOrDefault(d => string.Equals(d.Id, target, StringComparison.Ordinal));
                string url = byId?.Url ?? target;
                _statusMessage = _launcher.TryOpenWebUrl(url, out string? err)
                    ? "Opened destination in default browser."
                    : err ?? "Could not launch URL.";
            }
            else if (actionId.StartsWith(RemoveWebPrefix, StringComparison.OrdinalIgnoreCase))
            {
                string id = actionId[RemoveWebPrefix.Length..].Trim();
                if (_destinations.RemoveAll(d => string.Equals(d.Id, id, StringComparison.Ordinal)) > 0)
                {
                    await _store.DeleteDestinationAsync(id, cancellationToken).ConfigureAwait(false);
                    await PublishDockStateLockedAsync(cancellationToken).ConfigureAwait(false);
                }
            }
            else if (actionId.StartsWith(AddShortcutPrefix, StringComparison.OrdinalIgnoreCase))
            {
                string[] parts = actionId[AddShortcutPrefix.Length..].Split('|', 2);
                if (parts.Length == 2)
                {
                    string safeName = WebDestinationValidator.SanitizeLabel(parts[0], 32, "App");
                    string target = parts[1].Trim();
                    if (!string.IsNullOrWhiteSpace(target))
                    {
                        if (_shortcuts.Any(s => string.Equals(s.TargetPath, target, StringComparison.OrdinalIgnoreCase)))
                        {
                            _statusMessage = string.Create(CultureInfo.InvariantCulture, $"Shortcut '{safeName}' already exists.");
                        }
                        else
                        {
                            AppShortcutItem item = new(
                                Guid.NewGuid().ToString("N")[..12],
                                safeName,
                                target,
                                _shortcuts.Count,
                                _timeProvider.GetUtcNow());
                            _shortcuts.Add(item);
                            await _store.SaveShortcutAsync(item, cancellationToken).ConfigureAwait(false);
                            await PublishDockStateLockedAsync(cancellationToken).ConfigureAwait(false);
                            _statusMessage = string.Create(CultureInfo.InvariantCulture, $"Added shortcut '{safeName}'.");
                        }
                    }
                }
            }
            else if (actionId.StartsWith(LaunchShortcutPrefix, StringComparison.OrdinalIgnoreCase))
            {
                string id = actionId[LaunchShortcutPrefix.Length..].Trim();
                AppShortcutItem? shortcut = _shortcuts.FirstOrDefault(s => string.Equals(s.Id, id, StringComparison.Ordinal));
                if (shortcut is not null)
                {
                    _statusMessage = _launcher.TryLaunchShortcutTarget(shortcut.TargetPath, out string? err)
                        ? string.Create(CultureInfo.InvariantCulture, $"Launched {shortcut.Name}.")
                        : err ?? $"Failed launching {shortcut.Name}.";
                }
            }
            else if (actionId.StartsWith(RemoveShortcutPrefix, StringComparison.OrdinalIgnoreCase))
            {
                string id = actionId[RemoveShortcutPrefix.Length..].Trim();
                if (_shortcuts.RemoveAll(s => string.Equals(s.Id, id, StringComparison.Ordinal)) > 0)
                {
                    await _store.DeleteShortcutAsync(id, cancellationToken).ConfigureAwait(false);
                    await PublishDockStateLockedAsync(cancellationToken).ConfigureAwait(false);
                }
            }

            PublishSnapshotLocked();
        }
        finally
        {
            _gate.Release();
        }
    }

    public ModulePresentationSnapshot GetSnapshot() => _snapshot;

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _gate.Dispose();
    }

    private async Task AddDestinationLockedAsync(string rawTitle, string rawUrl, bool openInDrawer, CancellationToken cancellationToken)
    {
        if (!WebDestinationValidator.TryValidateWebUrl(rawUrl, out string normalizedUrl, out string? error))
        {
            _statusMessage = error;
            return;
        }

        string safeTitle = WebDestinationValidator.SanitizeLabel(rawTitle, 32, new Uri(normalizedUrl).Host);
        if (_destinations.Any(d => string.Equals(d.Url, normalizedUrl, StringComparison.OrdinalIgnoreCase)))
        {
            _statusMessage = string.Create(CultureInfo.InvariantCulture, $"'{safeTitle}' is already pinned.");
            return;
        }

        PinnedWebDestination dest = new(
            Guid.NewGuid().ToString("N")[..12],
            safeTitle,
            normalizedUrl,
            openInDrawer,
            _destinations.Count,
            _timeProvider.GetUtcNow());
        _destinations.Add(dest);
        await _store.SaveDestinationAsync(dest, cancellationToken).ConfigureAwait(false);
        await PublishDockStateLockedAsync(cancellationToken).ConfigureAwait(false);
        _statusMessage = string.Create(CultureInfo.InvariantCulture, $"Pinned '{safeTitle}'.");
    }

    private async Task PublishDockStateLockedAsync(CancellationToken cancellationToken)
    {
        if (_context is not null)
        {
            await _context.EventBus.PublishAsync(
                new WebDrawerDockStateChangedEvent(_settings.IsBottomDockEnabled, [.. _destinations], [.. _shortcuts]),
                cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task SaveSettingsLockedAsync(CancellationToken cancellationToken)
    {
        if (_context is not null)
        {
            await _context.SaveSettingsJsonAsync(_settings.ToJson(), cancellationToken).ConfigureAwait(false);
        }
    }

    private void PublishSnapshotLocked()
    {
        _snapshot = BuildSnapshot();
        _context?.PublishState(_snapshot);
    }

    private ModulePresentationSnapshot BuildSnapshot()
    {
        WebDrawerViewPayload payload = new(
            Destinations: [.. _destinations],
            Shortcuts: [.. _shortcuts],
            ActiveDrawerUrl: _activeDrawerUrl,
            ActiveDrawerTitle: _activeDrawerTitle,
            IsBottomDockEnabled: _settings.IsBottomDockEnabled,
            StatusMessage: _statusMessage);

        string compactLabel = _settings.IsBottomDockEnabled
            ? string.Create(CultureInfo.InvariantCulture, $"Drawer · Dock")
            : string.Create(CultureInfo.InvariantCulture, $"Drawer ({_destinations.Count + _shortcuts.Count})");

        return ModulePresentationSnapshot.CreateReady(
            ModuleId,
            Descriptor.DisplayName,
            compactLabel,
            string.Create(CultureInfo.InvariantCulture, $"{_destinations.Count} pinned site(s) · {_shortcuts.Count} app shortcut(s)"),
            _settings.IsBottomDockEnabled
                ? "Reversible Quick Dock enabled (Windows taskbar untouched)"
                : "Pin https:// destinations and local app shortcuts cleanly",
            primaryActionId: _destinations.Count > 0 ? $"{OpenWebPrefix}{_destinations[0].Id}" : $"{AddPresetPrefix}github",
            primaryActionLabel: _destinations.Count > 0 ? $"Open {_destinations[0].Title}" : "Pin GitHub",
            secondaryActionId: ToggleDockActionId,
            secondaryActionLabel: _settings.IsBottomDockEnabled ? "Hide Dock" : "Quick Dock") with
        {
            DetailModel = payload,
        };
    }
}
