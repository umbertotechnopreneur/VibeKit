using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using VibeKit.StudioControls.Core;

namespace VibeKit.StudioControls.Windows;

public sealed partial class MainWindow
{
    private readonly InfoBar connectionBar = new() { IsOpen = true, IsClosable = false };
    private Expander manualConnection = null!;
    private readonly Button connectManual = new() { Content = "Connect manually" };
    private readonly TextBlock unavailableList = Text("");
    private readonly Expander unavailableControls = new()
    {
        HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch
    };
    private (string Title, string Message, InfoBarSeverity Severity)? connectionIssue;
    // This identifies the confirmed peer. Editable fields may describe a different server.
    private string? confirmedEndpoint;
    private bool LastConnectionManual { get; set; }
    private bool ConnectionWasLost { get; set; }
    private bool disconnecting;

    private FrameworkElement BuildConnection()
    {
        var manualFields = Column(10);
        manualConnection = DetailSection("Manual connection",
            "For portable OBS or custom settings, enter the WebSocket details shown in OBS on this PC.", manualFields);
        AutomationProperties.SetAutomationId(connectionBar, "ObsConnectionStatus");
        AutomationProperties.SetLiveSetting(connectionBar, AutomationLiveSetting.Polite);
        AutomationProperties.SetAutomationId(connect, "ObsConnectLocal");
        AutomationProperties.SetAutomationId(disconnect, "ObsDisconnect");
        AutomationProperties.SetAutomationId(manualConnection, "ObsManualSettings");
        AutomationProperties.SetAutomationId(connectManual, "ObsConnectManual");
        AutomationProperties.SetAutomationId(host, "ObsHost");
        AutomationProperties.SetAutomationId(port, "ObsPort");
        AutomationProperties.SetAutomationId(password, "ObsPassword");
        AutomationProperties.SetAutomationId(unavailableControls, "ObsUnavailableControls");

        ActionHelp(connect, "Connect");
        connect.Style = (Style)Application.Current.Resources["AccentButtonStyle"];
        connect.Click += async (_, _) => await ConnectAsync();
        ActionHelp(disconnect, "Disconnect");
        disconnect.Click += async (_, _) =>
        {
            if (disconnecting || connecting || commandBusy || stopPending) return;
            disconnecting = true;
            UpdateEnabled(true);
            try
            {
                await DisconnectAsync();
                ConnectionWasLost = false;
                connectionIssue = state?.IsRecording == true
                    ? ("Disconnected from OBS.", "Check recording directly in OBS. Reconnect to read its current state.", InfoBarSeverity.Warning)
                    : ("Disconnected from OBS.", "", InfoBarSeverity.Informational);
                Diagnostics.Record("obs.disconnect.confirmed");
            }
            catch (OperationCanceledException) when (closed) { }
            catch (Exception error) { Fail("obs.disconnect", error); }
            finally
            {
                disconnecting = false;
                if (!closed) UpdateEnabled(state?.ConnectionAvailable == true);
            }
        };
        // The InfoBar swaps its action with the session state, outside the normal tree traversal.
        localization.Attach(connect);
        localization.Attach(disconnect);
        manualFields.Children.Add(ResponsiveColumns(510, 3,
            Field(host, "OBS host", "Use localhost or this PC’s address from OBS. Remote computers are not supported."),
            Field(port, "WebSocket port", "Use the port shown in OBS under Tools → WebSocket Server Settings. The default is 4455."),
            Field(password, "OBS WebSocket password", "Enter the server password from OBS. Windows protects the saved password for your account.")));
        connectManual.Click += async (_, _) => await ConnectAsync(manual: true);
        manualFields.Children.Add(connectManual);

        var tools = new ActionStrip();
        tools.Children.Add(ActionButton("Export diagnostics…", ExportAsync));
        tools.Children.Add(ActionButton("About", () => { ShowAbout(); return Task.CompletedTask; }));
        var page = Column(10);
        page.Children.Add(connectionBar);
        page.Children.Add(manualConnection);
        unavailableList.Tag = NativeLocalization.UserText;
        unavailableControls.Content = unavailableList;
        page.Children.Add(unavailableControls);
        page.Children.Add(ResponsiveColumns(640,
            Card(Heading("Scene collection"), Text("Create a new JSON scene collection to import into OBS."),
                ActionButton("Prepare OBS scene collection…", PrepareCollectionAsync)),
            Card(Heading("Support"), tools)));
        localization.LanguageChanged += RefreshConnectionPanel;
        RefreshConnectionPanel();
        return page;
    }

    private void RefreshConnectionPanel()
    {
        bool online = service is not null && state?.ConnectionAvailable == true;
        var issue = connectionIssue;
        var (title, message, severity) = (online, connecting, issue) switch
        {
            (_, _, _) when disconnecting => ("Disconnecting from OBS…", "", InfoBarSeverity.Informational),
            (true, _, _) when state?.IsFresh == false => ("Waiting for current OBS status", "", InfoBarSeverity.Warning),
            (true, _, _) => ("Connected to OBS", "", InfoBarSeverity.Success),
            (_, true, null) => ("Connecting to OBS…", "", InfoBarSeverity.Informational),
            (_, _, { } problem) => problem,
            (_, _, _) when ConnectionWasLost => ("OBS connection lost", "Check the recording in OBS before reconnecting.", InfoBarSeverity.Error),
            _ => ("Not connected to OBS", "Open OBS and enable its WebSocket server. Studio Controls reads the local port and password.", InfoBarSeverity.Informational)
        };
        string detail = online && confirmedEndpoint is not null
            ? string.Format(localization.Text(LastConnectionManual ? "Manual connection · {0}" : "Automatic connection · {0}"), confirmedEndpoint)
            : localization.Text(message);
        connectionBar.Title = localization.Text(title);
        connectionBar.Message = detail;
        connectionBar.Severity = severity;
        AutomationProperties.SetName(connectionBar, connectionBar.Title);
        var action = online ? disconnect : connect;
        if (connectionBar.ActionButton != action) connectionBar.ActionButton = action;
        bool idle = !connecting && !disconnecting && !commandBusy && !stopPending;
        connect.IsEnabled = connectManual.IsEnabled = !online && idle;
        disconnect.IsEnabled = online && idle;
        connect.Visibility = online ? Visibility.Collapsed : Visibility.Visible;
        disconnect.Visibility = online ? Visibility.Visible : Visibility.Collapsed;
        manualConnection.Visibility = online ? Visibility.Collapsed : Visibility.Visible;
        manualConnection.IsEnabled = idle;

        var unavailable = state?.UnavailableControls;
        unavailableControls.Visibility = online && state?.IsFresh == true && unavailable?.Count > 0
            ? Visibility.Visible : Visibility.Collapsed;
        if (unavailableControls.Visibility == Visibility.Visible)
        {
            unavailableControls.Header = string.Format(localization.Text("Unavailable OBS controls ({0})"), unavailable!.Count);
            unavailableList.Text = string.Join("  ·  ", unavailable.Select(localization.Text));
        }
    }
}
