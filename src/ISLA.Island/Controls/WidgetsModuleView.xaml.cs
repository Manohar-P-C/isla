using System.Globalization;
using ISLA.Core.Design;
using ISLA.Core.Modules;
using ISLA.Island.Design;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;

namespace ISLA.Island.Controls;

/// <summary>
/// Rich multi-tab panel for <see cref="WidgetsViewPayload"/> covering clocks, timers, tasks/reminders/calendar,
/// Open-Meteo weather, and Windows power/device indicators.
/// </summary>
public sealed partial class WidgetsModuleView : UserControl
{
    public WidgetsModuleView()
    {
        InitializeComponent();
    }

    public event EventHandler<string>? ActionInvoked;

    public event EventHandler? TextInputInteractionStarted;

    public void Render(WidgetsViewPayload payload, IslandThemePalette palette)
    {
        ArgumentNullException.ThrowIfNull(payload);
        ArgumentNullException.ThrowIfNull(palette);

        SolidColorBrush primary = IslandThemeResources.ToBrush(palette.PrimaryText);
        SolidColorBrush secondary = IslandThemeResources.ToBrush(palette.SecondaryText);
        SolidColorBrush controlBg = IslandThemeResources.ToBrush(palette.ControlBackground);
        SolidColorBrush controlBorder = IslandThemeResources.ToBrush(palette.ControlBorder);
        SolidColorBrush accent = IslandThemeResources.ToBrush(palette.Accent);
        SolidColorBrush errorBrush = IslandThemeResources.ToBrush(palette.StatusError);

        bool showTasksTab = payload.Visibility.Calendar || payload.Visibility.Reminders || payload.Visibility.Todo;
        ClockTabButton.Visibility = payload.Visibility.Clock ? Visibility.Visible : Visibility.Collapsed;
        TimerTabButton.Visibility = payload.Visibility.Timer ? Visibility.Visible : Visibility.Collapsed;
        TasksTabButton.Visibility = showTasksTab ? Visibility.Visible : Visibility.Collapsed;
        WeatherTabButton.Visibility = payload.Visibility.Weather ? Visibility.Visible : Visibility.Collapsed;
        PowerTabButton.Visibility = payload.Visibility.Power ? Visibility.Visible : Visibility.Collapsed;

        string effectiveTab = ResolveVisibleTab(payload.ActiveTab, payload.Visibility);
        ClockPanel.Visibility = Visibility.Collapsed;
        TimerPanel.Visibility = Visibility.Collapsed;
        TasksPanel.Visibility = Visibility.Collapsed;
        WeatherPanel.Visibility = Visibility.Collapsed;
        PowerPanel.Visibility = Visibility.Collapsed;
        AllHiddenText.Visibility = effectiveTab == "none" ? Visibility.Visible : Visibility.Collapsed;
        AllHiddenText.Foreground = secondary;

        IslandThemeResources.ApplyControlButtonTheme(ClockTabButton, palette, isPrimary: effectiveTab == "clock");
        IslandThemeResources.ApplyControlButtonTheme(TimerTabButton, palette, isPrimary: effectiveTab == "timer");
        IslandThemeResources.ApplyControlButtonTheme(TasksTabButton, palette, isPrimary: effectiveTab == "tasks");
        IslandThemeResources.ApplyControlButtonTheme(WeatherTabButton, palette, isPrimary: effectiveTab == "weather");
        IslandThemeResources.ApplyControlButtonTheme(PowerTabButton, palette, isPrimary: effectiveTab == "power");

        switch (effectiveTab)
        {
            case "clock":
                ClockPanel.Visibility = Visibility.Visible;
                RenderClock(payload, palette, primary, secondary, controlBg, controlBorder, accent);
                break;
            case "timer":
                TimerPanel.Visibility = Visibility.Visible;
                RenderTimer(payload, palette, primary, secondary, controlBg, controlBorder);
                break;
            case "tasks":
                TasksPanel.Visibility = Visibility.Visible;
                RenderTasks(payload, palette, primary, secondary, controlBg, controlBorder, accent, errorBrush);
                break;
            case "weather":
                WeatherPanel.Visibility = Visibility.Visible;
                RenderWeather(payload, palette, primary, secondary, controlBg, controlBorder, errorBrush);
                break;
            case "power":
                PowerPanel.Visibility = Visibility.Visible;
                RenderPowerContent(payload, primary, secondary, controlBg, controlBorder, accent);
                break;
        }
    }

    private void RenderClock(
        WidgetsViewPayload payload,
        IslandThemePalette palette,
        SolidColorBrush primary,
        SolidColorBrush secondary,
        SolidColorBrush controlBg,
        SolidColorBrush controlBorder,
        SolidColorBrush accent)
    {
        LocalTimeText.Foreground = primary;
        LocalTimeText.Text = payload.LocalTimeText;
        LocalDateZoneText.Foreground = secondary;
        LocalDateZoneText.Text = string.Create(CultureInfo.InvariantCulture, $"{payload.LocalDateText} · {payload.LocalTimeZoneName}");

        IslandThemeResources.ApplyControlButtonTheme(Toggle24HourButton, palette, isPrimary: payload.Use24HourClock);
        IslandThemeResources.ApplyControlButtonTheme(ToggleSecondsButton, palette, isPrimary: payload.ShowSeconds);
        IslandThemeResources.ApplyControlButtonTheme(AddClockButton, palette, isPrimary: false);

        WorldClocksStack.Children.Clear();
        if (payload.WorldClocks.Count == 0)
        {
            WorldClocksStack.Children.Add(new TextBlock
            {
                Text = "Pin world clocks above to track time zones and DST shifts.",
                Foreground = secondary,
                FontSize = 11,
            });
            return;
        }

        foreach (WorldClockSummary clock in payload.WorldClocks)
        {
            Grid row = new() { ColumnSpacing = 8 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            StackPanel meta = new() { Spacing = 1 };
            meta.Children.Add(new TextBlock
            {
                Text = clock.Label,
                Foreground = primary,
                FontSize = 11.5,
                FontWeight = Microsoft.UI.Text.FontWeights.Medium,
            });
            meta.Children.Add(new TextBlock
            {
                Text = clock.IsDaylightSaving
                    ? string.Create(CultureInfo.InvariantCulture, $"{clock.FormattedDate} · {clock.OffsetText} (DST)")
                    : string.Create(CultureInfo.InvariantCulture, $"{clock.FormattedDate} · {clock.OffsetText}"),
                Foreground = clock.IsDaylightSaving ? accent : secondary,
                FontSize = 10.5,
            });

            TextBlock timeText = new()
            {
                Text = clock.FormattedTime,
                Foreground = primary,
                FontFamily = new FontFamily("Consolas"),
                FontSize = 13,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                VerticalAlignment = VerticalAlignment.Center,
            };
            Grid.SetColumn(timeText, 1);

            Button removeBtn = CreateSmallButton("×", palette, isPrimary: false);
            removeBtn.Click += (_, _) => ActionInvoked?.Invoke(this, $"clock-remove:{clock.Id}");
            Grid.SetColumn(removeBtn, 2);

            row.Children.Add(meta);
            row.Children.Add(timeText);
            row.Children.Add(removeBtn);

            WorldClocksStack.Children.Add(new Border
            {
                Padding = new Thickness(8, 5, 8, 5),
                CornerRadius = new CornerRadius(8),
                Background = controlBg,
                BorderBrush = controlBorder,
                BorderThickness = new Thickness(1),
                Child = row,
            });
        }
    }

    private void RenderTimer(
        WidgetsViewPayload payload,
        IslandThemePalette palette,
        SolidColorBrush primary,
        SolidColorBrush secondary,
        SolidColorBrush controlBg,
        SolidColorBrush controlBorder)
    {
        TimerCard.Background = controlBg;
        TimerCard.BorderBrush = controlBorder;
        TimerHeadingText.Foreground = secondary;
        TimerDisplayText.Foreground = primary;
        TimerDisplayText.Text = FormatTimerSpan(payload.Timer.Remaining);
        TimerToggleButton.Content = payload.Timer.IsRunning ? "Pause" : (payload.Timer.IsCompleted ? "Restart" : "Start");

        IslandThemeResources.ApplyControlButtonTheme(TimerStart5mButton, palette, isPrimary: false);
        IslandThemeResources.ApplyControlButtonTheme(TimerStart15mButton, palette, isPrimary: false);
        IslandThemeResources.ApplyControlButtonTheme(TimerStart25mButton, palette, isPrimary: false);
        IslandThemeResources.ApplyControlButtonTheme(TimerPlus1mButton, palette, isPrimary: false);
        IslandThemeResources.ApplyControlButtonTheme(TimerToggleButton, palette, isPrimary: true);
        IslandThemeResources.ApplyControlButtonTheme(TimerResetButton, palette, isPrimary: false);

        StopwatchCard.Background = controlBg;
        StopwatchCard.BorderBrush = controlBorder;
        StopwatchHeadingText.Foreground = secondary;
        StopwatchDisplayText.Foreground = primary;
        StopwatchDisplayText.Text = FormatTimerSpan(payload.Stopwatch.Elapsed);
        StopwatchToggleButton.Content = payload.Stopwatch.IsRunning ? "Pause" : "Start";
        StopwatchLastLapText.Foreground = secondary;
        StopwatchLastLapText.Text = payload.Stopwatch.Laps.Count > 0
            ? string.Create(CultureInfo.InvariantCulture, $"Laps: {payload.Stopwatch.Laps.Count} (Latest {FormatTimerSpan(payload.Stopwatch.Laps[0])})")
            : "No laps yet";

        IslandThemeResources.ApplyControlButtonTheme(StopwatchToggleButton, palette, isPrimary: payload.Stopwatch.IsRunning);
        IslandThemeResources.ApplyControlButtonTheme(StopwatchLapButton, palette, isPrimary: false);
        IslandThemeResources.ApplyControlButtonTheme(StopwatchResetButton, palette, isPrimary: false);
    }

    private void RenderTasks(
        WidgetsViewPayload payload,
        IslandThemePalette palette,
        SolidColorBrush primary,
        SolidColorBrush secondary,
        SolidColorBrush controlBg,
        SolidColorBrush controlBorder,
        SolidColorBrush accent,
        SolidColorBrush errorBrush)
    {
        IslandThemeResources.ApplyControlButtonTheme(AddTodoButton, palette, isPrimary: false);
        IslandThemeResources.ApplyControlButtonTheme(AddReminderButton, palette, isPrimary: false);
        AddTodoButton.Visibility = payload.Visibility.Todo ? Visibility.Visible : Visibility.Collapsed;
        AddReminderButton.Visibility = payload.Visibility.Reminders ? Visibility.Visible : Visibility.Collapsed;

        TasksStack.Children.Clear();

        if (payload.Visibility.Calendar)
        {
            if (payload.CalendarEvents.Count > 0)
            {
                foreach (CalendarEventSummary evt in payload.CalendarEvents.Take(3))
                {
                    TasksStack.Children.Add(BuildInfoRow(
                        evt.Title,
                        string.Create(CultureInfo.InvariantCulture, $"{evt.StartTime.LocalDateTime:g} · {evt.Source}"),
                        primary,
                        accent,
                        controlBg,
                        controlBorder));
                }
            }
            else if (!string.IsNullOrWhiteSpace(payload.CalendarStatusMessage))
            {
                TasksStack.Children.Add(new TextBlock
                {
                    Text = payload.CalendarStatusMessage,
                    Foreground = secondary,
                    FontSize = 10.5,
                    TextWrapping = TextWrapping.Wrap,
                });
            }
        }

        if (payload.Visibility.Reminders)
        {
            foreach (ReminderSummary rem in payload.Reminders.Where(r => !r.IsCompleted))
            {
                DateTimeOffset effectiveLocal = (rem.SnoozedUntilUtc ?? rem.DueUtc).ToLocalTime();
                Grid row = new() { ColumnSpacing = 6 };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                StackPanel text = new() { Spacing = 1 };
                text.Children.Add(new TextBlock
                {
                    Text = rem.Title,
                    Foreground = primary,
                    FontSize = 11.5,
                    FontWeight = Microsoft.UI.Text.FontWeights.Medium,
                    MaxLines = 1,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                });
                text.Children.Add(new TextBlock
                {
                    Text = rem.IsOverdue
                        ? string.Create(CultureInfo.InvariantCulture, $"Due now · {effectiveLocal:t}")
                        : string.Create(CultureInfo.InvariantCulture, $"Reminder · {effectiveLocal:t}"),
                    Foreground = rem.IsOverdue ? errorBrush : accent,
                    FontSize = 10.5,
                });
                row.Children.Add(text);

                StackPanel actions = new() { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
                Button doneBtn = CreateSmallButton("Done", palette, isPrimary: false);
                doneBtn.Click += (_, _) => ActionInvoked?.Invoke(this, $"reminder-complete:{rem.Id}");
                Button snoozeBtn = CreateSmallButton("+10m", palette, isPrimary: false);
                snoozeBtn.Click += (_, _) => ActionInvoked?.Invoke(this, $"reminder-snooze:{rem.Id}|10");
                Button delBtn = CreateSmallButton("×", palette, isPrimary: false);
                delBtn.Click += (_, _) => ActionInvoked?.Invoke(this, $"reminder-delete:{rem.Id}");
                actions.Children.Add(doneBtn);
                actions.Children.Add(snoozeBtn);
                actions.Children.Add(delBtn);
                Grid.SetColumn(actions, 1);
                row.Children.Add(actions);

                TasksStack.Children.Add(WrapRowCard(row, controlBg, rem.IsOverdue ? errorBrush : controlBorder));
            }
        }

        if (payload.Visibility.Todo)
        {
            foreach (TodoSummary todo in payload.Todos)
            {
                Grid row = new() { ColumnSpacing = 6 };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                TextBlock title = new()
                {
                    Text = todo.IsCompleted ? $"✓ {todo.Title}" : todo.Title,
                    Foreground = todo.IsCompleted ? secondary : primary,
                    FontSize = 11.5,
                    VerticalAlignment = VerticalAlignment.Center,
                    MaxLines = 1,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                };
                row.Children.Add(title);

                StackPanel actions = new() { Orientation = Orientation.Horizontal, Spacing = 4 };
                Button toggleBtn = CreateSmallButton(todo.IsCompleted ? "Undo" : "Check", palette, isPrimary: !todo.IsCompleted);
                toggleBtn.Click += (_, _) => ActionInvoked?.Invoke(this, $"todo-toggle:{todo.Id}");
                Button pinBtn = CreateSmallButton(todo.IsPinned ? "Unpin" : "Pin", palette, isPrimary: todo.IsPinned);
                pinBtn.Click += (_, _) => ActionInvoked?.Invoke(this, $"todo-pin:{todo.Id}");
                Button delBtn = CreateSmallButton("×", palette, isPrimary: false);
                delBtn.Click += (_, _) => ActionInvoked?.Invoke(this, $"todo-delete:{todo.Id}");
                actions.Children.Add(toggleBtn);
                actions.Children.Add(pinBtn);
                actions.Children.Add(delBtn);
                Grid.SetColumn(actions, 1);
                row.Children.Add(actions);

                TasksStack.Children.Add(WrapRowCard(row, controlBg, todo.IsPinned ? accent : controlBorder));
            }

            if (payload.Todos.Any(t => t.IsCompleted))
            {
                Button clearDone = CreateSmallButton("Clear Completed", palette, isPrimary: false);
                clearDone.Click += (_, _) => ActionInvoked?.Invoke(this, "todo-clear-done");
                TasksStack.Children.Add(clearDone);
            }
        }
    }

    private void RenderWeather(
        WidgetsViewPayload payload,
        IslandThemePalette palette,
        SolidColorBrush primary,
        SolidColorBrush secondary,
        SolidColorBrush controlBg,
        SolidColorBrush controlBorder,
        SolidColorBrush errorBrush)
    {
        WeatherSummary weather = payload.Weather;
        if (WeatherCityBox.FocusState == FocusState.Unfocused &&
            !string.Equals(WeatherCityBox.Text, weather.LocationName, StringComparison.Ordinal) &&
            weather.IsConfigured &&
            string.IsNullOrWhiteSpace(WeatherCityBox.Text))
        {
            WeatherCityBox.Text = weather.LocationName;
        }

        IslandThemeResources.ApplyControlButtonTheme(SetWeatherCityButton, palette, isPrimary: true);
        IslandThemeResources.ApplyControlButtonTheme(WeatherRefreshButton, palette, isPrimary: false);
        IslandThemeResources.ApplyControlButtonTheme(WeatherUnitButton, palette, isPrimary: false);
        WeatherUnitButton.Content = weather.UseFahrenheit ? "°F" : "°C";

        WeatherCard.Background = controlBg;
        WeatherCard.BorderBrush = controlBorder;
        WeatherLocationText.Foreground = primary;
        WeatherLocationText.Text = weather.IsConfigured ? weather.LocationName : "Open-Meteo Weather";
        WeatherTempText.Foreground = primary;
        WeatherTempText.Text = weather.TemperatureText;
        WeatherConditionText.Foreground = primary;
        WeatherConditionText.Text = weather.ConditionText;
        WeatherDetailsText.Foreground = secondary;
        WeatherDetailsText.Text = weather.UpdatedUtc is { } updated
            ? string.Create(CultureInfo.InvariantCulture, $"{weather.DetailsText} · Updated {updated.LocalDateTime:t}")
            : weather.DetailsText;

        if (!string.IsNullOrWhiteSpace(weather.ErrorMessage))
        {
            WeatherStatusText.Foreground = errorBrush;
            WeatherStatusText.Text = weather.IsStaleCache
                ? string.Create(CultureInfo.InvariantCulture, $"Cached (offline): {weather.ErrorMessage}")
                : weather.ErrorMessage;
            WeatherStatusText.Visibility = Visibility.Visible;
        }
        else
        {
            WeatherStatusText.Visibility = Visibility.Collapsed;
        }
    }

    private void RenderPowerContent(
        WidgetsViewPayload payload,
        SolidColorBrush primary,
        SolidColorBrush secondary,
        SolidColorBrush controlBg,
        SolidColorBrush controlBorder,
        SolidColorBrush accent)
    {
        PowerStack.Children.Clear();
        DevicePowerSummary power = payload.Power;
        string sub = power.TimeRemainingText ?? (power.IsBatterySaverOn ? "Battery Saver enabled" : (power.IsOnAcPower ? "AC Connected" : "Battery active"));
        PowerStack.Children.Add(BuildInfoRow(power.StatusText, sub, primary, power.HasBattery ? accent : secondary, controlBg, controlBorder));

        if (power.Peripherals.Count == 0)
        {
            PowerStack.Children.Add(new TextBlock
            {
                Text = "No connected Bluetooth/HID peripherals currently report battery percentage.",
                Foreground = secondary,
                FontSize = 11,
                TextWrapping = TextWrapping.Wrap,
            });
            return;
        }

        foreach (PeripheralPowerSummary device in power.Peripherals)
        {
            PowerStack.Children.Add(BuildInfoRow(device.Name, $"{device.Kind} · {device.StatusText}", primary, accent, controlBg, controlBorder));
        }
    }

    private static Border BuildInfoRow(
        string title,
        string subtitle,
        SolidColorBrush primary,
        SolidColorBrush subtitleBrush,
        SolidColorBrush bg,
        SolidColorBrush border)
    {
        StackPanel stack = new() { Spacing = 1 };
        stack.Children.Add(new TextBlock
        {
            Text = title,
            Foreground = primary,
            FontSize = 11.5,
            FontWeight = Microsoft.UI.Text.FontWeights.Medium,
            MaxLines = 1,
            TextTrimming = TextTrimming.CharacterEllipsis,
        });
        stack.Children.Add(new TextBlock
        {
            Text = subtitle,
            Foreground = subtitleBrush,
            FontSize = 10.5,
            MaxLines = 1,
            TextTrimming = TextTrimming.CharacterEllipsis,
        });
        return new Border
        {
            Padding = new Thickness(8, 6, 8, 6),
            CornerRadius = new CornerRadius(8),
            Background = bg,
            BorderBrush = border,
            BorderThickness = new Thickness(1),
            Child = stack,
        };
    }

    private static Border WrapRowCard(UIElement child, SolidColorBrush bg, SolidColorBrush border) =>
        new()
        {
            Padding = new Thickness(8, 5, 8, 5),
            CornerRadius = new CornerRadius(8),
            Background = bg,
            BorderBrush = border,
            BorderThickness = new Thickness(1),
            Child = child,
        };

    private static Button CreateSmallButton(string text, IslandThemePalette palette, bool isPrimary)
    {
        Button btn = new()
        {
            Content = text,
            Padding = new Thickness(7, 2, 7, 2),
            MinHeight = 22,
            MinWidth = 0,
            FontSize = 10.5,
            CornerRadius = new CornerRadius(6),
        };
        IslandThemeResources.ApplyControlButtonTheme(btn, palette, isPrimary);
        return btn;
    }

    private static string ResolveVisibleTab(string requested, WidgetVisibilitySummary visibility)
    {
        bool showTasks = visibility.Calendar || visibility.Reminders || visibility.Todo;
        if (IsTabEnabled(requested, visibility, showTasks))
        {
            return requested;
        }

        if (visibility.Clock)
        {
            return "clock";
        }

        if (visibility.Timer)
        {
            return "timer";
        }

        if (showTasks)
        {
            return "tasks";
        }

        if (visibility.Weather)
        {
            return "weather";
        }

        if (visibility.Power)
        {
            return "power";
        }

        return "none";
    }

    private static bool IsTabEnabled(string tab, WidgetVisibilitySummary v, bool showTasks) =>
        tab switch
        {
            "clock" => v.Clock,
            "timer" => v.Timer,
            "tasks" => showTasks,
            "weather" => v.Weather,
            "power" => v.Power,
            _ => false,
        };

    private static string FormatTimerSpan(TimeSpan span)
    {
        if (span <= TimeSpan.Zero)
        {
            return "00:00";
        }

        return span.TotalHours >= 1.0
            ? span.ToString(@"h\:mm\:ss", CultureInfo.InvariantCulture)
            : span.ToString(@"mm\:ss", CultureInfo.InvariantCulture);
    }

    private void OnSubTabClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string tag })
        {
            ActionInvoked?.Invoke(this, tag);
        }
    }

    private void OnActionTagClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string tag })
        {
            ActionInvoked?.Invoke(this, tag);
        }
    }

    private void OnInputPointerPressed(object sender, PointerRoutedEventArgs e) =>
        TextInputInteractionStarted?.Invoke(this, EventArgs.Empty);

    private void OnAddTodoClick(object sender, RoutedEventArgs e)
    {
        string text = TaskInputBox.Text?.Trim() ?? string.Empty;
        if (string.IsNullOrEmpty(text))
        {
            return;
        }

        TaskInputBox.Text = string.Empty;
        ActionInvoked?.Invoke(this, $"todo-add:{text}");
    }

    private void OnAddReminderClick(object sender, RoutedEventArgs e)
    {
        string text = TaskInputBox.Text?.Trim() ?? string.Empty;
        if (string.IsNullOrEmpty(text))
        {
            return;
        }

        TaskInputBox.Text = string.Empty;
        ActionInvoked?.Invoke(this, $"reminder-add:{text}|+15");
    }

    private void OnSetWeatherCityClick(object sender, RoutedEventArgs e)
    {
        string city = WeatherCityBox.Text?.Trim() ?? string.Empty;
        ActionInvoked?.Invoke(this, $"weather-city:{city}");
    }

    private void OnAddClockClick(object sender, RoutedEventArgs e)
    {
        string zone = ClockZoneBox.Text?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(zone))
        {
            return;
        }

        string label = ClockLabelBox.Text?.Trim() ?? string.Empty;
        string spec = string.IsNullOrWhiteSpace(label) ? zone : $"{label}|{zone}";
        ClockLabelBox.Text = string.Empty;
        ClockZoneBox.Text = string.Empty;
        ActionInvoked?.Invoke(this, $"clock-add:{spec}");
    }
}
