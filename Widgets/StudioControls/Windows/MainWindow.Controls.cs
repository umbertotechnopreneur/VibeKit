using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using VibeKit.StudioControls.Core;

namespace VibeKit.StudioControls.Windows;

public sealed partial class MainWindow
{
    private sealed record SceneStyle(string Name, string Glyph, string Subtitle, uint Light, uint Dark);
    private static readonly SceneStyle[] SceneStyles =
    [
        new("Test card", "\uE7F4", "Retro standby", 0x7243A1, 0xC9A2F0),
        new("Intro", "\uE768", "Project introduction", 0x0D6B64, 0x5ED4C7),
        new("That's me", "\uE77B", "Full-screen webcam", 0x1A61A8, 0x86B9F4),
        new("Software Demo", "\uE7F8", "Screen + corner webcam", 0x4C4AA9, 0xABA7FF),
        new("Screen Only", "\uE7F4", "Screen, no webcam", 0x00677E, 0x69C7E4),
        new("Detail", "\uE8A3", "Screen zoom & presets", 0x964700, 0xF9B367),
        new("Comparison A-B", "\uE89F", "Two apps side by side", 0x8C3E83, 0xE3A1D9),
        new("Chapter", "\uE8FD", "Next section", 0x3F6A25, 0xA5CF7B),
        new("Hardware Demo", "\uE90F", "Screen, webcam + table", 0x775900, 0xE1C266),
        new("On the Table", "\uE714", "Table + corner webcam", 0x994332, 0xF3A18F),
        new("Thank you", "\uE735", "You, links + credits", 0x9E325D, 0xF59DBD),
        new("Privacy", "\uE72E", "Video hidden · audio as set", 0x49616D, 0xA3BECD)
    ];

    private UIElement BuildCameraAndScenes()
    {
        var left = Column();
        var device = Column();
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(cameras, "Camera device");
        cameras.PlaceholderText = "Choose a camera";
        cameras.MinWidth = 0;
        device.Children.Add(cameras);
        var cameraActions = new ActionStrip();
        cameraActions.Children.Add(ActionButton("Refresh cameras", RefreshCamerasAsync));
        cameraActions.Children.Add(ActionButton("Open controls", OpenCameraAsync));
        device.Children.Add(cameraActions);
        device.Children.Add(cameraNotice);
        left.Children.Add(DetailSection("Camera device", "Refresh the list, choose a camera, then open its controls. Pick the video source separately in OBS.", device, open: true));
        var framing = Column();
        foreach (var property in new[] { CameraProperty.Zoom, CameraProperty.Pan, CameraProperty.Tilt })
        {
            var slider = Slider(0, 1, 0, property + " · device units");
            slider.ValueChanged += (_, _) =>
            {
                if (syncing || cameraValues.Count == 0) return;
                pendingCamera[property] = (int)Math.Round(slider.Value);
                cameraTimer.Start();
            };
            cameraSliders[property] = slider;
            framing.Children.Add(slider);
        }
        framing.Children.Add(ActionButton("Reset camera framing", () => CameraFrameAsync(null)));
        left.Children.Add(DetailSection("Camera framing", "Zoom, pan and tilt on supported cameras.", framing));
        var presets = Column(8);
        foreach (string name in new[] { "Wide", "Medium", "Close-up" })
        {
            var group = new ActionStrip();
            var recall = ActionButton("Apply preset", async () =>
            {
                if (!settings.CameraPresets.TryGetValue(name, out var frame))
                    throw new InvalidOperationException("Adjust the camera and save this preset first.");
                await CameraFrameAsync(frame);
            });
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(recall, "Apply preset · " + name);
            group.Children.Add(recall);
            var save = ActionButton("Save preset", () =>
            {
                if (cameraValues.Count == 0) throw new InvalidOperationException("Open camera controls first.");
                settings.CameraPresets[name] = new((int)cameraSliders[CameraProperty.Zoom].Value,
                    (int)cameraSliders[CameraProperty.Pan].Value, (int)cameraSliders[CameraProperty.Tilt].Value);
                SavePreferences(); cameraNotice.Text = name + " camera preset saved.";
                return Task.CompletedTask;
            });
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(save, "Save preset · " + name);
            group.Children.Add(save);
            var slot = Column(4);
            slot.Children.Add(Text(name));
            slot.Children.Add(group);
            presets.Children.Add(slot);
        }
        left.Children.Add(DetailSection("Framing presets", "Adjust the camera, then click “Save preset”.", presets));
        var blurControls = Column();
        blurControls.Children.Add(blur);
        blurControls.Children.Add(blurIntensity);
        Help(blurIntensity, "1 = light, 20 = strong. Use Background blur ON/OFF to enable or disable the effect.");
        left.Children.Add(DetailSection("Background blur", "OBS camera effect", blurControls));
        blur.Toggled += (_, _) => QueueEffect("blur", async token => SetState(await service!.SetBlurEnabledAsync(blur.IsOn, token)));
        blurIntensity.ValueChanged += (_, _) => QueueEffect("blur-intensity", async token => SetState(await service!.SetBlurIntensityAsync((int)blurIntensity.Value, token)));

        var right = Column();
        right.Children.Add(Heading("SCENES · choose what to record"));
        var sceneTiles = new List<FrameworkElement>();
        for (int index = 0; index < SceneStyles.Length; index++)
        {
            var style = SceneStyles[index];
            var definition = StudioCatalog.Default.Scenes.First(scene => scene.Name == style.Name);
            var button = new Button { HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Padding = new(12), CornerRadius = new(8), IsEnabled = false };
            var content = new Grid { ColumnSpacing = 12 };
            content.ColumnDefinitions.Add(new() { Width = new(30) });
            content.ColumnDefinitions.Add(new() { Width = new(1, GridUnitType.Star) });
            var icon = new FontIcon { Glyph = style.Glyph, FontFamily = new("Segoe Fluent Icons"), FontSize = 30 };
            content.Children.Add(icon);
            var labels = Column(6);
            labels.Children.Add(new TextBlock { Text = definition.Title, FontWeight = Microsoft.UI.Text.FontWeights.Bold, TextTrimming = TextTrimming.CharacterEllipsis });
            labels.Children.Add(new TextBlock { Text = style.Subtitle, TextTrimming = TextTrimming.CharacterEllipsis });
            Grid.SetColumn(labels, 1); content.Children.Add(labels);
            button.Content = content;
            AddSceneHelp(button, style, definition, "Select scene");
            button.Click += async (_, _) =>
            {
                bool takeover = LiveCheckActive;
                InterruptLivePlayback("Manual scene selection.");
                await CommandAsync("scene", token => service!.SetSceneAsync(style.Name, token), takeover);
            };
            sceneTiles.Add(button);
            sceneButtons[style.Name] = button; sceneIcons[style.Name] = icon;
        }
        right.Children.Add(ResponsiveColumns(450, 2, sceneTiles.ToArray()));
        right.Children.Add(Text("Scene changes use OBS’s configured transition. Privacy hides video; audio keeps its current mute state."));
        return ResponsiveColumns(940, left, right);
    }

    private UIElement BuildEffects()
    {
        var content = Column();
        var screen = Column();
        screen.Children.Add(screenZoom); screen.Children.Add(screenX); screen.Children.Add(screenY);
        Help(screenZoom, "Adjustments apply to the recorded video. Reset screen returns to the full view.");
        Help(screenX, "Zoom in to move horizontally or vertically.");
        Help(screenY, "Zoom in to move horizontally or vertically.");
        foreach (var slider in new[] { screenZoom, screenX, screenY }) slider.ValueChanged += (_, _) => QueueScreen();
        screen.Children.Add(ActionButton("Reset screen · 1×, centred", () => { SetScreenValues(new()); QueueScreen(); return Task.CompletedTask; }));
        screen.Children.Add(Text("Zoom in to move horizontally or vertically."));
        content.Children.Add(DetailSection("SCREEN · zoom & position", "Choose a scene with a captured screen.", screen, open: true));
        var presets = Column(8);
        foreach (string name in new[] { "Overview", "Detail", "Close-up" })
        {
            var group = new ActionStrip();
            var recall = ActionButton("Apply screen preset", () => { SetScreenValues(settings.ScreenPresets[name]); QueueScreen(); return Task.CompletedTask; });
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(recall, "Apply screen preset · " + name);
            group.Children.Add(recall);
            var save = ActionButton("Save position", () =>
            {
                if (state?.Screen is null) throw new InvalidOperationException("Choose a scene with a captured screen first.");
                settings.ScreenPresets[name] = new(screenZoom.Value, screenX.Value, screenY.Value);
                SavePreferences(); notice.Text = name + " screen position saved.";
                return Task.CompletedTask;
            });
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(save, "Save position · " + name);
            group.Children.Add(save);
            var slot = Column(4);
            slot.Children.Add(Text(name));
            slot.Children.Add(group);
            presets.Children.Add(slot);
        }
        content.Children.Add(DetailSection("Framing presets", "Screen zoom & presets", presets));
        var effects = Column();
        effects.Children.Add(Heading("VIGNETTES · independent controls"));
        foreach (var definition in StudioCatalog.Default.Vignettes)
        {
            var toggle = new ToggleSwitch { Header = definition.Label, IsEnabled = false };
            var intensity = Slider(0, 100, 25, definition.Label + " intensity");
            vignettes[definition.Key] = (toggle, intensity);
            void Changed() => QueueEffect("vignette-" + definition.Key, async token =>
                SetState(await service!.SetVignetteAsync(definition.Key, toggle.IsOn, intensity.Value, token)));
            toggle.Toggled += (_, _) => Changed();
            intensity.ValueChanged += (_, _) => Changed();
            var controls = Column(6);
            controls.Children.Add(toggle);
            controls.Children.Add(intensity);
            Help(toggle, "Each vignette stays inside its own video box. OFF keeps the selected intensity.");
            Help(intensity, "Vignette darkens only the edges. 0% = clear, 100% = strongest.");
            effects.Children.Add(DetailSection(definition.Label, "Vignette darkens only the edges. 0% = clear, 100% = strongest.", controls));
        }
        effects.Children.Add(Text("Each vignette is confined to its own screen, webcam or hardware box. Switching it off keeps the chosen intensity."));
        content.Children.Add(effects);
        return content;
    }

    private void SetScreenValues(Framing values)
    {
        syncing = true;
        try { screenZoom.Value = values.Zoom; screenX.Value = values.X; screenY.Value = values.Y; }
        finally { syncing = false; }
    }

    private void QueueScreen()
    {
        if (syncing || state?.Screen is not { } screen) return;
        // Capture identity with the gesture; a later scene switch must not reuse its item ID.
        string scene = screen.SceneName;
        long item = screen.ItemId;
        var framing = new Framing(screenZoom.Value, screenX.Value, screenY.Value);
        screenX.IsEnabled = screenY.IsEnabled = framing.Zoom > 1 && state.ConnectionAvailable && !commandBusy;
        QueueEffect("screen", async token =>
        {
            if (state?.Screen?.SceneName != scene || state.Screen.ItemId != item) return;
            if (await service!.SetScreenFramingAsync(scene, item, framing.Zoom, framing.X, framing.Y, token))
                SetState(await service.GetStatusAsync(token));
        });
    }
}
