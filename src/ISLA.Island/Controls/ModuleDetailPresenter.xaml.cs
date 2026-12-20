using ISLA.Core.Design;
using ISLA.Core.Modules;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace ISLA.Island.Controls;

/// <summary>
/// Routes typed <see cref="ModulePresentationSnapshot.DetailModel"/> payloads from <see cref="ISLA.Core.Modules"/>
/// into rich WinUI module panels without coupling the island shell directly to <c>ISLA.Modules</c>.
/// </summary>
public sealed partial class ModuleDetailPresenter : UserControl
{
    public ModuleDetailPresenter()
    {
        InitializeComponent();
    }

    public event EventHandler<string>? ActionInvoked;

    public event EventHandler? TextInputInteractionStarted;

    public event EventHandler? PickFilesRequested;

    public bool RenderSnapshot(ModulePresentationSnapshot? snapshot, IslandThemePalette palette)
    {
        ArgumentNullException.ThrowIfNull(palette);

        MediaView.Visibility = Visibility.Collapsed;
        ClipboardView.Visibility = Visibility.Collapsed;
        FileShelfView.Visibility = Visibility.Collapsed;
        WidgetsView.Visibility = Visibility.Collapsed;
        NotificationsView.Visibility = Visibility.Collapsed;
        SystemControlsView.Visibility = Visibility.Collapsed;
        GamingView.Visibility = Visibility.Collapsed;
        PhoneDeckView.Visibility = Visibility.Collapsed;
        AgentMonitorView.Visibility = Visibility.Collapsed;
        WebDrawerView.Visibility = Visibility.Collapsed;

        switch (snapshot?.DetailModel)
        {
            case MediaViewPayload mediaPayload:
                MediaView.Visibility = Visibility.Visible;
                MediaView.Render(mediaPayload, palette);
                return true;

            case ClipboardViewPayload clipboardPayload:
                ClipboardView.Visibility = Visibility.Visible;
                ClipboardView.Render(clipboardPayload, palette);
                return true;

            case FileShelfViewPayload shelfPayload:
                FileShelfView.Visibility = Visibility.Visible;
                FileShelfView.Render(shelfPayload, palette);
                return true;

            case WidgetsViewPayload widgetsPayload:
                WidgetsView.Visibility = Visibility.Visible;
                WidgetsView.Render(widgetsPayload, palette);
                return true;

            case NotificationsViewPayload notificationsPayload:
                NotificationsView.Visibility = Visibility.Visible;
                NotificationsView.Render(notificationsPayload, palette);
                return true;

            case SystemControlsViewPayload systemControlsPayload:
                SystemControlsView.Visibility = Visibility.Visible;
                SystemControlsView.Render(systemControlsPayload, palette);
                return true;

            case GamingMetricsViewPayload gamingPayload:
                GamingView.Visibility = Visibility.Visible;
                GamingView.Render(gamingPayload, palette);
                return true;

            case PhoneDeckViewPayload phoneDeckPayload:
                PhoneDeckView.Visibility = Visibility.Visible;
                PhoneDeckView.Render(phoneDeckPayload, palette);
                return true;

            case AgentMonitorViewPayload agentMonitorPayload:
                AgentMonitorView.Visibility = Visibility.Visible;
                AgentMonitorView.Render(agentMonitorPayload, palette);
                return true;

            case WebDrawerViewPayload webDrawerPayload:
                WebDrawerView.Visibility = Visibility.Visible;
                WebDrawerView.Render(webDrawerPayload, palette);
                return true;

            default:
                return false;
        }
    }

    private void OnChildActionInvoked(object? sender, string actionId) => ActionInvoked?.Invoke(this, actionId);

    private void OnChildTextInputInteractionStarted(object? sender, EventArgs e) =>
        TextInputInteractionStarted?.Invoke(this, EventArgs.Empty);

    private void OnChildPickFilesRequested(object? sender, EventArgs e) =>
        PickFilesRequested?.Invoke(this, EventArgs.Empty);
}
