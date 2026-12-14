using Microsoft.UI.Xaml;

namespace ISLA.App;

/// <summary>
/// Application entry point for ISLA.
/// </summary>
public sealed partial class App : Application
{
    private Window? _mainWindow;

    public App()
    {
        InitializeComponent();
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        _mainWindow = new MainWindow();
        _mainWindow.Activate();
    }
}
