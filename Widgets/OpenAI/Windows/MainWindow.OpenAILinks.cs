using System.Net.Http;
using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace OpenAIUsage.Windows;

public sealed partial class MainWindow
{
    private const string CodexUsageUrl = "https://chatgpt.com/codex/settings/usage";
    private const string ModelRatesUrl = "https://learn.chatgpt.com/docs/pricing";
    private const string ApiUsageUrl = "https://platform.openai.com/usage";
    private const string OpenAIStatusUrl = "https://status.openai.com/";
    private const string DesktopComponent = "Codex in ChatGPT Desktop";
    private const string ServiceTitle = "Codex service status";
    private static readonly TimeSpan StatusLifetime = TimeSpan.FromMinutes(10);

    // Anonymous public status feed, separate from Codex access and account polling.
    private static readonly HttpClient StatusClient = new(new HttpClientHandler
    {
        UseCookies = false, UseDefaultCredentials = false, AllowAutoRedirect = false
    })
    {
        Timeout = TimeSpan.FromSeconds(8), MaxResponseContentBufferSize = 256 * 1024
    };

    private readonly SolidColorBrush serviceLight = new();
    private readonly TextBlock serviceValue = Text("", 13);
    private readonly TextBlock serviceAge = Text("", 12);
    private Button serviceAction = null!;
    private bool fetchingStatus;
    private DateTimeOffset lastStatusAttempt, lastStatusSuccess;
    private string? desktopCondition;

    private void AddOpenAILinks()
    {
        var title = Text("OpenAI links", 17);
        title.Margin = new(8, 2, 8, 3);
        commands.Children.Add(title);
        commands.Children.Add(MenuSeparator());
        Link("Codex usage", "\uE943", CodexUsageUrl);
        Link("Model rates", "\uE81E", ModelRatesUrl);
        Link("API usage", "\uE7B8", ApiUsageUrl);
        commands.Children.Add(MenuSeparator());

        var light = new Grid { Width = 16, Height = 16, VerticalAlignment = VerticalAlignment.Top, Margin = new(0, 4, 0, 0) };
        light.Children.Add(new Border { CornerRadius = new(8), Background = serviceLight, Opacity = .25 });
        light.Children.Add(new Border { CornerRadius = new(5), Background = serviceLight, Width = 10, Height = 10 });
        serviceAge.Foreground = serviceValue.Foreground = SecondaryText;
        var label = new StackPanel { Spacing = 2, Children = { Text(ServiceTitle, 14), serviceAge } };
        var readout = new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 10, VerticalAlignment = VerticalAlignment.Top,
            Children = { serviceValue, ExternalArrow() }
        };
        serviceValue.VerticalAlignment = VerticalAlignment.Center;
        serviceAction = MenuAction(ServiceTitle, MenuRow(light, label, readout), () => OpenLink(OpenAIStatusUrl));
        serviceAction.Padding = new(8, 6, 8, 6);
        AutomationProperties.SetAutomationId(serviceAction, "CodexServiceStatus");
        ToolTipService.SetToolTip(serviceAction, $"{DesktopComponent} · {OpenAIStatusUrl}");
        commands.Children.Add(serviceAction);
        commands.Children.Add(MenuSeparator());

        void Link(string caption, string glyph, string url)
        {
            var icon = new FontIcon { Glyph = glyph, FontSize = 17, Foreground = PrimaryText };
            var button = MenuAction(caption, MenuRow(icon, Text(caption, 14), ExternalArrow()), () => OpenLink(url));
            ToolTipService.SetToolTip(button, url);
            AutomationProperties.SetHelpText(button, $"Open {url} in your browser");
            commands.Children.Add(button);
        }
    }

    private static TextBlock ExternalArrow()
    {
        var arrow = Text("↗", 17);
        arrow.VerticalAlignment = VerticalAlignment.Center;
        return arrow;
    }

    private static HyperlinkButton OfficialModelRatesLink()
    {
        var link = new HyperlinkButton
        {
            Content = "Official model rates ↗", Foreground = SecondaryText, FontSize = 14,
            Padding = new(4, 1, 4, 1), MinHeight = 26, VerticalAlignment = VerticalAlignment.Center
        };
        AutomationProperties.SetName(link, "Official model rates on OpenAI");
        ToolTipService.SetToolTip(link, ModelRatesUrl);
        link.Click += (_, _) => OpenLink(ModelRatesUrl);
        return link;
    }

    // Called on opening and by the existing UI clock only while the flyout is open.
    // Failed attempts get the same cooldown. Never show an old green light during an outage.
    private void UpdateCodexStatus()
    {
        var now = DateTimeOffset.UtcNow;
        if (!fetchingStatus && !closed && !exitPending && now - lastStatusAttempt >= StatusLifetime)
        {
            fetchingStatus = true;
            _ = ReadCodexStatusAsync();
        }
        var (text, color) = (fetchingStatus ? null : desktopCondition) switch
        {
            "operational" => ("Operational", 0x13BC73u),
            "degraded_performance" => ("Degraded", 0xE4A22Du),
            "partial_outage" => ("Partial outage", 0xE97F2Fu),
            "major_outage" => ("Major outage", 0xEF5252u),
            "under_maintenance" => ("Maintenance", 0x4B9FE4u),
            _ when fetchingStatus => ("Checking…", 0x8D98A4u),
            _ when lastStatusSuccess != default => ("Stale", 0x8D98A4u),
            _ => ("Unavailable", 0x8D98A4u)
        };
        var at = lastStatusSuccess == default ? lastStatusAttempt : lastStatusSuccess;
        int minutes = Math.Max(0, (int)(now - at).TotalMinutes);
        string age = minutes switch
        {
            0 => "just now",
            < 60 => $"{minutes} min ago",
            < 1440 => $"{minutes / 60} h ago",
            _ => $"{minutes / 1440} d ago"
        };
        string detail = fetchingStatus ? "Desktop" : desktopCondition is not null ? $"Desktop · Checked {age}" :
            lastStatusSuccess == default ? $"Desktop · Tried {age}" : $"Desktop · Last data {age}";
        if (text == serviceValue.Text && detail == serviceAge.Text) return;
        serviceLight.Color = Rgb(color);
        serviceValue.Text = text;
        serviceAge.Text = detail;
        AutomationProperties.SetName(serviceAction, $"{ServiceTitle}, {text}, {detail}. Open OpenAI status.");
    }

    private async Task ReadCodexStatusAsync()
    {
        string? condition = null;
        try
        {
            var bytes = await StatusClient.GetByteArrayAsync(OpenAIStatusUrl + "api/v2/components.json", lifetime.Token);
            using var document = JsonDocument.Parse(bytes);
            if (document.RootElement.TryGetProperty("components", out var components))
            {
                foreach (var item in components.EnumerateArray())
                {
                    if (!item.TryGetProperty("name", out var name) || !name.ValueEquals(DesktopComponent)) continue;
                    if (item.TryGetProperty("status", out var status)) condition = status.GetString();
                    break;
                }
            }
        }
        catch (Exception error) when (error is HttpRequestException or OperationCanceledException or JsonException
                                             or InvalidOperationException or IOException)
        {
            // The public feed is optional. A failure must never change account connectivity.
        }
        if (closed) return;
        fetchingStatus = false;
        lastStatusAttempt = DateTimeOffset.UtcNow;
        desktopCondition = condition is "operational" or "degraded_performance" or "partial_outage"
            or "major_outage" or "under_maintenance" ? condition : null;
        if (desktopCondition is not null) lastStatusSuccess = lastStatusAttempt;
        if (widgetMenu.IsOpen) UpdateCodexStatus();
    }
}
