using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Media.Imaging;
using VibeKit.StudioControls.Core;
using global::Windows.UI.ViewManagement;

namespace VibeKit.StudioControls.Windows;

public sealed partial class MainWindow
{
    private static string MinuteClock(int seconds)
    {
        long value = Math.Abs((long)seconds);
        return $"{(seconds < 0 ? "+" : "")}{value / 60:00}:{value % 60:00}";
    }

    private sealed class PresenterFace
    {
        private readonly MainWindow owner;
        private readonly TextBlock mode = DynamicText(16), current = DynamicText(18), next = DynamicText(18);
        private readonly PresenterLedClock clock = new();
        private readonly TextBlock total = DynamicText(14), note = DynamicText(13), obs = DynamicText(12);
        private readonly TextBlock clockCaption = Caption("Scene remaining");
        private readonly Grid progression = Columns(2);
        private readonly StackPanel totalGroup = Row();
        private readonly StackPanel details = Column(3);
        private readonly Grid layout = new(), footer = new();
        private readonly ActionStrip actions = new();
        private readonly Button start = new() { Content = "Start timer" };
        private readonly FontIcon stopIcon;
        private readonly Grid signal = new() { VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false };
        private readonly Viewbox signalSlot = new() { Stretch = Stretch.Uniform, VerticalAlignment = VerticalAlignment.Center };
        private readonly Dictionary<string, Grid> lights = new();
        private readonly Button hold = GlyphButton("\uE769", "Pause"), advance = GlyphButton("\uE893", "Next"), stop = GlyphButton("\uE71A", "Stop workflow");
        private readonly Button add10 = new() { Content = "+10 s", IsEnabled = false };
        private readonly Button add20 = new() { Content = "+20 s", IsEnabled = false };
        private readonly Button options = GlyphButton("\uE713", "Timer settings");
        private readonly Border board = new() { CornerRadius = new(12), BorderThickness = new(1), RequestedTheme = ElementTheme.Dark };
        private readonly AccessibilitySettings accessibility = new();
        private Storyboard? blend;
        private string? displayedSignal;
        internal readonly Grid Body = new();

        public PresenterFace(MainWindow owner)
        {
            this.owner = owner;
            stopIcon = (FontIcon)stop.Content;
            layout.RowDefinitions.Add(new() { Height = GridLength.Auto });
            layout.RowDefinitions.Add(new() { Height = new(1, GridUnitType.Star), MinHeight = 90 });
            layout.RowDefinitions.Add(new() { Height = GridLength.Auto });
            layout.RowDefinitions.Add(new() { Height = GridLength.Auto });
            Body.Children.Add(new ScrollViewer { Content = layout, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollMode = ScrollMode.Disabled, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled });
            // Give the clock all the spare space. Scrolling is reserved for unusually small windows.
            Body.SizeChanged += (_, _) => Reflow();
            mode.FontWeight = FontWeights.SemiBold;
            var header = new Grid { ColumnSpacing = 10 };
            header.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
            header.ColumnDefinitions.Add(new() { Width = new(1, GridUnitType.Star) });
            header.Children.Add(new FontIcon { Glyph = "\uE916", FontSize = 18, Opacity = .72 });
            Grid.SetColumn(mode, 1);
            header.Children.Add(mode);
            options.Style = (Style)Application.Current.Resources["SubtleButtonStyle"];
            layout.Children.Add(WithTrailing(header, options));
            options.Click += async (_, _) => await owner.EditTimerSettingsAsync();

            var display = new Grid { RowSpacing = 7 };
            display.RowDefinitions.Add(new() { Height = GridLength.Auto });
            display.RowDefinitions.Add(new() { Height = new(1, GridUnitType.Star) });
            board.Child = display;
            Grid.SetRow(board, 1);
            layout.Children.Add(board);
            Body.ActualThemeChanged += (_, _) => Paint();
            Paint();
            clockCaption.FontWeight = FontWeights.SemiBold;
            clockCaption.CharacterSpacing = 45;
            total.FontFamily = new FontFamily("Consolas");
            total.FontWeight = FontWeights.SemiBold;
            total.VerticalAlignment = VerticalAlignment.Center;
            var totalCaption = Caption("Workflow remaining");
            totalCaption.VerticalAlignment = VerticalAlignment.Center;
            totalCaption.MaxWidth = 100;
            totalGroup.Spacing = 6;
            totalGroup.Children.Add(totalCaption);
            totalGroup.Children.Add(total);
            display.Children.Add(WithTrailing(clockCaption, totalGroup));
            var clockRow = new Grid { ColumnSpacing = 10 };
            clockRow.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
            clockRow.ColumnDefinitions.Add(new() { Width = new(1, GridUnitType.Star) });
            Grid.SetRow(clockRow, 1);
            display.Children.Add(clockRow);
            foreach (string key in new[] { "off", "green", "amber", "red" })
            {
                var image = new Image { Stretch = Stretch.Uniform,
                    Source = new BitmapImage(new Uri(Path.Combine(AppContext.BaseDirectory, "Assets", "TimerSignals", key + ".png"))) { DecodePixelHeight = 320 } };
                var layer = new Grid { Opacity = 0 };
                layer.Children.Add(image);
                if (key != "off")
                {
                    // Match the reference widget's light spill, aligned with the active lens.
                    var glow = new Grid { IsHitTestVisible = false, Opacity = .48 };
                    for (int i = 0; i < 3; i++) glow.RowDefinitions.Add(new() { Height = new(1, GridUnitType.Star) });
                    var color = ToColor(key == "green" ? 0x44E85Eu : key == "amber" ? 0xFFC336u : 0xFF4330u);
                    var lens = new Border { Margin = new(-4, -2, -4, -2), Background = new RadialGradientBrush
                    {
                        GradientStops =
                        {
                            new() { Color = color, Offset = 0 },
                            new() { Color = global::Windows.UI.Color.FromArgb(115, color.R, color.G, color.B), Offset = .46 },
                            new() { Color = global::Windows.UI.Color.FromArgb(0, color.R, color.G, color.B), Offset = 1 }
                        }
                    }};
                    Grid.SetRow(lens, key == "green" ? 2 : key == "amber" ? 1 : 0);
                    glow.Children.Add(lens);
                    layer.Children.Add(glow);
                }
                lights.Add(key, layer);
                signal.Children.Add(layer);
            }
            signal.Width = 32;
            signal.Height = 100;
            signalSlot.Child = signal;
            clockRow.Children.Add(signalSlot);
            current.FontWeight = next.FontWeight = FontWeights.SemiBold;
            AutomationProperties.SetLabeledBy(clock, clockCaption);
            Grid.SetColumn(clock, 1);
            clockRow.Children.Add(clock);

            var scene = Column(2);
            scene.Children.Add(Caption("Current scene"));
            scene.Children.Add(current);
            progression.ColumnSpacing = 12;
            progression.Children.Add(scene);
            var nextDetails = Column(2);
            nextDetails.Children.Add(Caption("Next scene"));
            nextDetails.Children.Add(next);
            var nextEntry = new Grid { ColumnSpacing = 9 };
            nextEntry.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
            nextEntry.ColumnDefinitions.Add(new() { Width = new(1, GridUnitType.Star) });
            nextEntry.Children.Add(new FontIcon { Glyph = "\uE72A", FontSize = 15, Opacity = .68, VerticalAlignment = VerticalAlignment.Center });
            Grid.SetColumn(nextDetails, 1);
            nextEntry.Children.Add(nextDetails);
            // Keep the progression in two constrained columns at phone-monitor widths.
            Grid.SetColumn(nextEntry, 1);
            progression.Children.Add(nextEntry);
            details.Children.Add(progression);
            details.Children.Add(note);
            Grid.SetRow(details, 2);
            layout.Children.Add(details);

            actions.HorizontalAlignment = HorizontalAlignment.Right;
            actions.Children.Add(start);
            actions.Children.Add(hold);
            actions.Children.Add(add10);
            actions.Children.Add(add20);
            actions.Children.Add(advance);
            actions.Children.Add(stop);
            ActionHelp(start, "Start timer");
            start.Click += (_, _) =>
            {
                if (!owner.CanStartFreeTimer || owner.timerEditor is not null) return;
                owner.player.StartFree(owner.liveModel.Preferences.Timer.FreeSeconds);
                owner.RefreshPlayback();
            };
            ActionHelp(add10, "+10 s");
            ActionHelp(add20, "+20 s");
            ActionHelp(hold, "Pause workflow");
            ActionHelp(advance, "Next");
            ActionHelp(stop, "Stop workflow");
            ActionHelp(options, "Timer settings");
            AutomationProperties.SetAutomationId(add10, "ExtendScene10");
            AutomationProperties.SetAutomationId(add20, "ExtendScene20");
            add10.Click += (_, _) => ExtendScene(10);
            add20.Click += (_, _) => ExtendScene(20);
            hold.Click += (_, _) =>
            {
                if (owner.recordingCue?.IsPending == true) return;
                if (owner.player.State == WorkflowState.Paused) owner.player.Resume();
                else owner.player.Pause();
                owner.RefreshPlayback();
            };
            advance.Click += async (_, _) =>
            {
                if (owner.recordingCue?.IsPending == true) return;
                owner.player.Next(); await owner.AdvanceWorkflowAsync();
            };
            stop.Click += (_, _) =>
            {
                if (owner.recordingCue is not null) owner.CancelRecordingCue();
                else owner.StopWorkflow("Workflow stopped.");
            };
            obs.Opacity = .78;
            obs.VerticalAlignment = VerticalAlignment.Center;
            footer.ColumnSpacing = 8;
            footer.RowSpacing = 4;
            footer.ColumnDefinitions.Add(new() { Width = new(1, GridUnitType.Star) });
            footer.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
            footer.RowDefinitions.Add(new() { Height = GridLength.Auto });
            footer.RowDefinitions.Add(new() { Height = GridLength.Auto });
            footer.Children.Add(obs);
            footer.Children.Add(actions);
            Grid.SetRow(footer, 3);
            layout.Children.Add(footer);
            owner.systemSettings.ColorValuesChanged += ContrastChanged;
        }

        private void ExtendScene(int seconds)
        {
            if (owner.recordingCue is not null) return;
            owner.player.ExtendCurrent(seconds);
            owner.RefreshPlayback();
        }

        private void Paint()
        {
            bool dark = Body.ActualTheme == ElementTheme.Dark;
            if (accessibility.HighContrast)
            {
                var background = new SolidColorBrush(owner.systemSettings.GetColorValue(UIColorType.Background));
                var foreground = new SolidColorBrush(owner.systemSettings.GetColorValue(UIColorType.Foreground));
                Body.Background = board.Background = background;
                board.BorderBrush = foreground;
                clock.SetPalette(foreground, background);
                return;
            }
            Body.Background = Brush(dark ? 0x171A1Eu : 0xF5F2EEu);
            board.Background = Brush(0x141B20u);
            board.BorderBrush = Brush(dark ? 0x3B444Bu : 0x11181Du);
            clock.SetPalette(Brush(0xFFBA80u), Brush(0x292D2Eu));
        }

        private void ContrastChanged(UISettings sender, object args) =>
            Body.DispatcherQueue.TryEnqueue(Paint);

        private void Reflow()
        {
            bool stack = Body.ActualWidth < 405;
            Grid.SetRow(actions, stack ? 1 : 0);
            Grid.SetColumn(actions, stack ? 0 : 1);
            Grid.SetColumnSpan(actions, stack ? 2 : 1);
            Grid.SetColumnSpan(obs, stack ? 2 : 1);
            layout.Height = Math.Max(stack ? 308 : 246, Body.ActualHeight);
        }

        private static TextBlock DynamicText(double size) => new()
        {
            FontSize = size, TextWrapping = TextWrapping.Wrap, TextTrimming = TextTrimming.CharacterEllipsis,
            MaxLines = 2, Tag = NativeLocalization.UserText
        };

        private static TextBlock Caption(string key) => new() { Text = key, FontSize = 12,
            Opacity = .76, TextWrapping = TextWrapping.Wrap, MaxLines = 2 };

        private static Button GlyphButton(string glyph, string label)
        {
            var button = new Button { Content = new FontIcon { Glyph = glyph, FontSize = 16 }, Padding = new(9, 5, 9, 5) };
            AutomationProperties.SetName(button, label);
            ToolTipService.SetToolTip(button, label);
            return button;
        }

        internal void ApplySize(Window window, bool large)
        {
            layout.Padding = new(large ? 18 : 10);
            layout.RowSpacing = large ? 9 : 5;
            board.Padding = new(large ? 24 : 15, large ? 15 : 10, large ? 24 : 15, large ? 16 : 10);
            current.FontSize = next.FontSize = large ? 23 : 17;
            signalSlot.MaxWidth = large ? 43 : 30;
            signalSlot.MaxHeight = large ? 134 : 94;
            Reflow();
            double scale = Body.XamlRoot?.RasterizationScale ?? owner.root.XamlRoot?.RasterizationScale ?? 1;
            window.AppWindow.ResizeClient(new((int)Math.Ceiling((large ? 690 : 458) * scale),
                (int)Math.Ceiling((large ? 406 : 302) * scale)));
        }

        private static void Set(TextBlock field, string value)
        {
            if (field.Text != value) field.Text = value;
        }

        internal void ShowObsStatus()
        {
            string text = owner.linkReading.Text;
            if (owner.RecordingCueSeconds > 0 && owner.recordingCue is { } cue)
                text = owner.localization.Text("Current scene") + " · " + owner.SceneTitle(cue.Scene);
            else if (owner.recordingReading.Face.Visibility == Visibility.Visible)
                text += " · " + owner.recordingReading.Text;
            Set(obs, text);
            if (!Equals(ToolTipService.GetToolTip(obs), text)) ToolTipService.SetToolTip(obs, text);
        }

        internal void UpdateTransport()
        {
            bool cue = owner.recordingCue is not null;
            options.IsEnabled = !cue && !owner.workflowDialogOpen;
            bool paused = owner.player.State == WorkflowState.Paused;
            bool workflow = owner.PlaybackActive && owner.player.Mode != WorkflowMode.Free;
            start.Visibility = !cue && !owner.PlaybackActive ? Visibility.Visible : Visibility.Collapsed;
            start.IsEnabled = owner.CanStartFreeTimer;
            hold.Visibility = !cue && owner.PlaybackActive ? Visibility.Visible : Visibility.Collapsed;
            advance.Visibility = add10.Visibility = add20.Visibility =
                !cue && workflow ? Visibility.Visible : Visibility.Collapsed;
            stop.Visibility = cue || owner.PlaybackActive ? Visibility.Visible : Visibility.Collapsed;
            var glyph = (FontIcon)hold.Content;
            string symbol = paused ? "\uE768" : "\uE769";
            if (glyph.Glyph != symbol) glyph.Glyph = symbol;
            string label = owner.localization.Text(paused ? "Resume" : "Pause");
            if (AutomationProperties.GetName(hold) != label)
            {
                AutomationProperties.SetName(hold, label);
                ActionHelp(hold, paused ? "Resume workflow" : "Pause workflow");
            }
            hold.IsEnabled = !cue && (owner.player.State == WorkflowState.Running || paused);
            advance.IsEnabled = !cue && owner.player.State == WorkflowState.Running && owner.player.Mode != WorkflowMode.Free;
            add10.IsEnabled = add20.IsEnabled = !cue && owner.player.CanExtendCurrent;
            stop.IsEnabled = cue || owner.PlaybackActive;
            string stopLabel = owner.localization.Text(cue ? "Cancel" : "Stop workflow");
            object stopContent = cue ? stopLabel : stopIcon;
            if (!Equals(stop.Content, stopContent)) stop.Content = stopContent;
            if (AutomationProperties.GetName(stop) != stopLabel)
            {
                AutomationProperties.SetName(stop, stopLabel);
                ActionHelp(stop, cue ? "Cancel recording countdown" : "Stop workflow");
            }
        }

        internal void Present(string activity)
        {
            var prefs = owner.liveModel.Preferences.Timer;
            var player = owner.player;
            int count = owner.RecordingCueSeconds;
            bool activeStep = count == 0 && owner.PlaybackActive && player.Current != null;
            string T(string key) => owner.localization.Text(key);
            bool idle = player.State == WorkflowState.Idle && !owner.PlaybackActive;
            string caption = count > 0 ? "Recording in" : idle ? "Free timer" : activeStep ? "Scene remaining" : "Remaining";
            Set(clockCaption, T(caption));
            Set(mode, count > 0 ? "OBS" : activity);
            clock.Show(MinuteClock(count > 0 ? count : idle ? prefs.FreeSeconds : player.RemainingSeconds));
            Set(total, MinuteClock(player.TotalRemainingSeconds));
            Set(current, activeStep && player.Current is { } step ? owner.SceneTitle(step.Scene) : "");
            Set(next, activeStep && player.NextStep is { } upcoming ? owner.SceneTitle(upcoming.Scene) : "");
            Set(note, activeStep ? player.Current?.Note ?? "" : "");
            ShowObsStatus();
            details.Visibility = activeStep ? Visibility.Visible : Visibility.Collapsed;
            progression.Children[1].Visibility = prefs.ShowNext && next.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            Grid.SetColumnSpan((FrameworkElement)progression.Children[0], progression.Children[1].Visibility == Visibility.Visible ? 1 : 2);
            totalGroup.Visibility = activeStep && prefs.ShowTotal ? Visibility.Visible : Visibility.Collapsed;
            note.Visibility = prefs.ShowNote && note.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            obs.Visibility = prefs.ShowObs ? Visibility.Visible : Visibility.Collapsed;
            bool nearEnd = prefs.EndWarning && player.State == WorkflowState.Running && player.RemainingSeconds > 0 && player.RemainingSeconds <= prefs.WarningSeconds;
            signalSlot.Visibility = count > 0 || activeStep && prefs.EndWarning || nearEnd
                ? Visibility.Visible : Visibility.Collapsed;
            ShowSignal(count switch { 3 => "green", 2 => "amber", 1 => "red", _ => nearEnd ? "green" : "off" });
            UpdateTransport();
        }

        private void ShowSignal(string key)
        {
            if (key == displayedSignal) return;
            string? previous = displayedSignal;
            displayedSignal = key;
            blend?.Stop();
            blend = null;
            foreach (var (color, layer) in lights) layer.Opacity = color == key ? 1 : 0;
            if (previous is null || !Body.IsLoaded || !owner.systemSettings.AnimationsEnabled) return;
            var transition = new Storyboard();
            foreach (var (layer, from, to) in new[] { (lights[previous], 1d, 0d), (lights[key], 0d, 1d) })
            {
                var fade = new DoubleAnimation { From = from, To = to,
                    Duration = new(TimeSpan.FromMilliseconds(170)), FillBehavior = FillBehavior.Stop };
                Storyboard.SetTarget(fade, layer); Storyboard.SetTargetProperty(fade, nameof(UIElement.Opacity));
                transition.Children.Add(fade);
            }
            blend = transition;
            transition.Begin();
        }

        internal async Task VerifyTimeExtensionAsync()
        {
            var player = owner.player;
            long ticket = player.Ticket;
            foreach (var (button, seconds) in new[] { (add10, 10), (add20, 20) })
            {
                if (!button.IsEnabled) throw new InvalidOperationException("Scene extension is disabled during rehearsal.");
                int remaining = player.RemainingSeconds;
                UiSmoke.Invoke(button);
                await UiSmoke.WaitForAsync(() => player.RemainingSeconds >= remaining + seconds - 1);
                if (player.Ticket != ticket || player.State != WorkflowState.Running)
                    throw new InvalidOperationException("Scene extension changed or paused the current scene.");
            }
        }

        internal void VerifyDigits()
        {
            var peer = FrameworkElementAutomationPeer.CreatePeerForElement(clock)
                ?? throw new InvalidOperationException("The presenter clock has no accessibility peer.");
            foreach (var time in new[] { "00:00", "+00:01", "1440:00", "+1440:59", "23:45", "67:58" })
            {
                clock.Show(time);
                if (peer.GetName() != time || peer.GetAutomationControlType() != AutomationControlType.Text)
                    throw new InvalidOperationException("The displayed clock must expose one readable time.");
            }
            owner.RefreshPlayback();
        }

        internal void VerifyRecordingCue()
        {
            if (start.Visibility == Visibility.Visible || hold.Visibility == Visibility.Visible ||
                add10.Visibility == Visibility.Visible || advance.Visibility == Visibility.Visible ||
                stop.Visibility != Visibility.Visible || !stop.IsEnabled ||
                !Equals(stop.Content, owner.localization.Text("Cancel")) ||
                AutomationProperties.GetName(clock) != MinuteClock(owner.RecordingCueSeconds))
                throw new InvalidOperationException("The recording cue must show the countdown and its cancel action.");
        }

        internal void VerifyLayout()
        {
            var corner = stop.TransformToVisual(Body).TransformPoint(new(stop.ActualWidth, stop.ActualHeight));
            var sceneCorner = current.TransformToVisual(Body).TransformPoint(new(current.ActualWidth, current.ActualHeight));
            var toolbarTop = hold.TransformToVisual(Body).TransformPoint(new(0, 0));
            if (stop.ActualHeight < 20 || corner.X > Body.ActualWidth + 1 || corner.Y > Body.ActualHeight + 1 ||
                sceneCorner.Y > toolbarTop.Y + 1)
                throw new InvalidOperationException($"Presenter layout outside {Body.ActualWidth} × {Body.ActualHeight}: " +
                    $"stop {stop.ActualHeight} at {corner}, scene bottom {sceneCorner.Y}, toolbar top {toolbarTop.Y}.");
        }

        internal void Close()
        {
            owner.systemSettings.ColorValuesChanged -= ContrastChanged;
            blend?.Stop();
        }
    }
}
