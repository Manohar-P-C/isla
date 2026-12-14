using ISLA.Core;
using Microsoft.UI.Xaml;

namespace ISLA.App;

/// <summary>
/// Initial desktop companion host window for ISLA.
/// </summary>
public sealed partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        AppInfo info = AppInfo.FromEntryAssembly();
        Title = $"{info.ProductName} v{info.VersionText}";
        VersionText.Text = $"Version {info.VersionText} (Milestone 1 foundation)";
    }
}
