using ISLA.Core.Settings;

namespace ISLA.Core.Island;

public enum IslandVisualState
{
    Hidden,
    Collapsed,
    Compact,
    Expanded,
}

public enum IslandStatusKind
{
    Idle,
    Active,
    Loading,
    Error,
}

public sealed record IslandStateSnapshot(
    IslandVisualState VisualState,
    IslandStatusKind StatusKind,
    bool IsPinnedExpanded,
    bool IsSuppressedByFullscreen,
    bool IsKeyboardFocused,
    string CompactLabel,
    string DetailSubtitle,
    double TargetWidthDip,
    double TargetHeightDip,
    double CornerRadiusDip);

/// <summary>
/// Pure, deterministic state machine controlling collapsed, compact, expanded, hover, focus, and fullscreen island states.
/// </summary>
public sealed class IslandStateController
{
    public const double CollapsedWidthDip = 156.0;
    public const double CollapsedHeightDip = 32.0;
    public const double CompactWidthDip = 264.0;
    public const double CompactHeightDip = 36.0;
    public const double ExpandedWidthDip = 508.0;
    public const double ExpandedHeightDip = 432.0;

    private IslandShellSettings _settings;
    private IslandStatusKind _statusKind = IslandStatusKind.Idle;
    private string _compactLabel = "ISLA";
    private string _detailSubtitle = "Desktop companion ready";
    private bool _hasActiveStatus;
    private bool _isPinnedExpanded;
    private bool _isHoverExpanded;
    private bool _isPointerInside;
    private bool _isSuppressedByFullscreen;
    private string? _foregroundProcessName;
    private bool _isProtectedForeground;
    private bool _isKeyboardFocused;
    private bool _isTopEdgeTriggered;

    public IslandStateController(IslandShellSettings? initialSettings = null)
    {
        _settings = initialSettings ?? new IslandShellSettings();
        Current = BuildSnapshot();
    }

    public IslandStateSnapshot Current { get; private set; }

    public string? ForegroundProcessName => _foregroundProcessName;

    public bool IsProtectedForeground => _isProtectedForeground;

    public event EventHandler<IslandStateSnapshot>? StateChanged;

    public void UpdateSettings(IslandShellSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        _settings = settings;
        if (!_settings.IsEnabled)
        {
            _isPinnedExpanded = false;
            _isHoverExpanded = false;
            _isKeyboardFocused = false;
        }

        RefreshState();
    }

    public void UpdateFullscreenState(bool isFullscreenActive) =>
        UpdateForegroundContext(isFullscreenActive, foregroundProcessName: null, isProtectedProcess: false);

    public void UpdateForegroundContext(bool isFullscreenActive, string? foregroundProcessName, bool isProtectedProcess)
    {
        string? normalizedProcess = NormalizeProcessStem(foregroundProcessName);
        if (_isSuppressedByFullscreen == isFullscreenActive &&
            string.Equals(_foregroundProcessName, normalizedProcess, StringComparison.OrdinalIgnoreCase) &&
            _isProtectedForeground == isProtectedProcess)
        {
            return;
        }

        _isSuppressedByFullscreen = isFullscreenActive;
        _foregroundProcessName = normalizedProcess;
        _isProtectedForeground = isProtectedProcess;

        (_, FullscreenBehavior effectiveBehavior) = ResolveEffectiveSuppression();
        if (effectiveBehavior != FullscreenBehavior.KeepVisible && (_isSuppressedByFullscreen || IsMatchedAppSuppressionActive()))
        {
            _isPinnedExpanded = false;
            _isHoverExpanded = false;
            _isKeyboardFocused = false;
        }

        RefreshState();
    }

    public void SetTopEdgeTrigger(bool isNearTopEdge)
    {
        if (_isTopEdgeTriggered == isNearTopEdge)
        {
            return;
        }

        _isTopEdgeTriggered = isNearTopEdge;
        RefreshState();
    }

    public void OnPointerEntered()
    {
        _isPointerInside = true;
        RefreshState();
    }

    public void OnHoverOpenDelayElapsed()
    {
        if (_isPointerInside && _settings.HoverToExpand && _settings.IsEnabled)
        {
            _isHoverExpanded = true;
            RefreshState();
        }
    }

    public void OnPointerExited()
    {
        _isPointerInside = false;
        RefreshState();
    }

    public void OnHoverCloseDelayElapsed()
    {
        if (!_isPointerInside && !_isPinnedExpanded && !_isKeyboardFocused)
        {
            _isHoverExpanded = false;
            RefreshState();
        }
    }

    public void ToggleExpanded(bool fromKeyboard = false)
    {
        if (!_settings.IsEnabled)
        {
            return;
        }

        if (_isPinnedExpanded || _isHoverExpanded)
        {
            _isPinnedExpanded = false;
            _isHoverExpanded = false;
            _isKeyboardFocused = false;
        }
        else
        {
            _isPinnedExpanded = true;
            _isHoverExpanded = true;
            _isKeyboardFocused = fromKeyboard;
        }

        RefreshState();
    }

    public void FocusExpanded()
    {
        if (!_settings.IsEnabled)
        {
            return;
        }

        _isPinnedExpanded = true;
        _isHoverExpanded = true;
        _isKeyboardFocused = true;
        RefreshState();
    }

    public void Dismiss()
    {
        _isPinnedExpanded = false;
        _isHoverExpanded = false;
        _isKeyboardFocused = false;
        RefreshState();
    }

    public void SetStatus(IslandStatusKind statusKind, string compactLabel, string detailSubtitle)
    {
        _statusKind = statusKind;
        _compactLabel = string.IsNullOrWhiteSpace(compactLabel) ? "ISLA" : compactLabel.Trim();
        _detailSubtitle = string.IsNullOrWhiteSpace(detailSubtitle) ? "Desktop companion ready" : detailSubtitle.Trim();
        _hasActiveStatus = statusKind != IslandStatusKind.Idle;
        RefreshState();
    }

    private void RefreshState()
    {
        IslandStateSnapshot next = BuildSnapshot();
        if (next == Current)
        {
            return;
        }

        Current = next;
        StateChanged?.Invoke(this, next);
    }

    private IslandStateSnapshot BuildSnapshot()
    {
        if (!_settings.IsEnabled)
        {
            return new IslandStateSnapshot(
                IslandVisualState.Hidden,
                _statusKind,
                false,
                _isSuppressedByFullscreen,
                false,
                _compactLabel,
                _detailSubtitle,
                0,
                0,
                0);
        }

        (bool effectiveSuppressed, FullscreenBehavior effectiveBehavior) = ResolveEffectiveSuppression();
        if (effectiveSuppressed && effectiveBehavior == FullscreenBehavior.Hide)
        {
            return new IslandStateSnapshot(
                IslandVisualState.Hidden,
                _statusKind,
                false,
                true,
                false,
                _compactLabel,
                _detailSubtitle,
                0,
                0,
                0);
        }

        bool suppressExpansion = effectiveSuppressed && effectiveBehavior == FullscreenBehavior.KeepCompact;

        IslandVisualState visualState;
        if (!suppressExpansion && (_isPinnedExpanded || _isHoverExpanded))
        {
            visualState = IslandVisualState.Expanded;
        }
        else if (_settings.AutoHideWhenIdle && !_hasActiveStatus && !_isPointerInside && !_isTopEdgeTriggered && !_isPinnedExpanded)
        {
            visualState = IslandVisualState.Hidden;
        }
        else if (_hasActiveStatus || suppressExpansion)
        {
            visualState = IslandVisualState.Compact;
        }
        else
        {
            visualState = IslandVisualState.Collapsed;
        }

        double sizeScale = _settings.SizePreset switch
        {
            IslandSizePreset.Compact => 0.90,
            IslandSizePreset.Large => 1.12,
            _ => 1.0,
        };

        (double baseWidth, double baseHeight, double radius) = visualState switch
        {
            IslandVisualState.Hidden => (0.0, 0.0, 0.0),
            IslandVisualState.Collapsed => (CollapsedWidthDip, CollapsedHeightDip, 16.0),
            IslandVisualState.Compact => (CompactWidthDip, CompactHeightDip, 18.0),
            IslandVisualState.Expanded => (ExpandedWidthDip, ExpandedHeightDip, 22.0),
            _ => (CollapsedWidthDip, CollapsedHeightDip, 16.0),
        };

        double width = visualState == IslandVisualState.Hidden ? 0.0 : Math.Round(baseWidth * sizeScale);
        double height = visualState == IslandVisualState.Hidden ? 0.0 : Math.Max(30.0, Math.Round(baseHeight * sizeScale));

        return new IslandStateSnapshot(
            visualState,
            _statusKind,
            _isPinnedExpanded,
            effectiveSuppressed,
            _isKeyboardFocused,
            _compactLabel,
            _detailSubtitle,
            width,
            height,
            radius);
    }

    private (bool Suppressed, FullscreenBehavior Behavior) ResolveEffectiveSuppression()
    {
        if (_foregroundProcessName is not null && _settings.OverlayAppRules is { Count: > 0 })
        {
            OverlayAppRule? match = _settings.OverlayAppRules.FirstOrDefault(r =>
                string.Equals(NormalizeProcessStem(r.ProcessName), _foregroundProcessName, StringComparison.OrdinalIgnoreCase));

            if (match is not null)
            {
                return match.Behavior == FullscreenBehavior.KeepVisible
                    ? (false, FullscreenBehavior.KeepVisible)
                    : (true, match.Behavior);
            }
        }

        if (_isSuppressedByFullscreen)
        {
            return (true, _settings.FullscreenBehavior);
        }

        return (false, FullscreenBehavior.KeepVisible);
    }

    private bool IsMatchedAppSuppressionActive()
    {
        (bool suppressed, _) = ResolveEffectiveSuppression();
        return suppressed;
    }

    private static string? NormalizeProcessStem(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        string trimmed = raw.Trim();
        if (trimmed.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            trimmed = trimmed[..^4].TrimEnd();
        }

        return trimmed.Length == 0 ? null : trimmed.ToLowerInvariant();
    }
}
