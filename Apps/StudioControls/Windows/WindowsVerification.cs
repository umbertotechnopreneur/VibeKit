using System.Drawing;
using System.Drawing.Imaging;
using System.Security.Cryptography;
using System.Text.Json;
using VibeKit.StudioControls.Core;

namespace VibeKit.StudioControls.Windows;

/// <summary>Synthetic Windows CI checks. No window, camera, OBS connection or device enumeration.</summary>
internal static class WindowsVerification
{
    public static int Run()
    {
        string temporary = Path.Combine(Path.GetTempPath(), "StudioControls-verify-" + Guid.NewGuid().ToString("N"));
        LocalSettings.VerificationDirectory = temporary;
        try
        {
            var fitted = MainWindow.FitWindow(new(-1280, 40, 1280, 680), int.MaxValue, -80, 960, 900);
            Require(fitted.X == -960 && fitted.Y == 40 && fitted.Width == 960 && fitted.Height == 680,
                "Window bounds must fit the work area on a repositioned or smaller monitor.");
            var primary = new MainWindow.MonitorInfo("primary", new(0, 35, 1920, 1045), true, 96);
            var presenter = new MainWindow.MonitorInfo("presenter", new(-1800, 50, 1800, 1100), false, 144);
            var ownerBounds = new global::Windows.Graphics.RectInt32(-1500, 180, 1200, 800);
            var initial = MainWindow.ResolvePlacement([primary, presenter], null, presenter.Id, ownerBounds, new(680, 440));
            Require(initial.Monitor == presenter && initial.Bounds.Equals(new global::Windows.Graphics.RectInt32(-1240, 360, 680, 440)),
                "A new timer must be centered over its owner on the owner's monitor.");
            var savedTimer = new MainWindow.Placement(presenter.Id, 240, 120, 720, 420, false, 144);
            var restored = MainWindow.ResolvePlacement([primary, presenter], savedTimer, primary.Id, ownerBounds, new(680, 440));
            Require(restored.Monitor == presenter && restored.Bounds.Equals(new global::Windows.Graphics.RectInt32(-1560, 170, 720, 420)),
                "The timer must restore independently of its owner's position.");
            var missing = MainWindow.ResolvePlacement([primary], savedTimer, primary.Id, ownerBounds, new(680, 440));
            Require(missing.Monitor == primary && missing.Bounds.Equals(new global::Windows.Graphics.RectInt32(720, 417, 480, 280)),
                "A missing timer display must recover on the primary work area at the new DPI.");
            var smaller = presenter with { Dpi = 192, WorkArea = new(-600, 0, 600, 500) };
            var bounded = MainWindow.ResolvePlacement([primary, smaller], savedTimer, primary.Id, ownerBounds, new(680, 440));
            Require(bounded.Bounds.Equals(smaller.WorkArea), "An enlarged timer must stay wholly inside a smaller work area.");
            using var configured = JsonDocument.Parse("""{"server_enabled":true,"server_port":4466,"auth_required":true,"server_password":"synthetic"}""");
            var connection = MainWindow.ParseLocalObsConnection(configured.RootElement);
            Require(connection.Port == 4466 && connection.Password == "synthetic", "Local OBS settings were not detected.");
            string LocalHost(string host) => MainWindow.NormalizeLocalObsHost(host, () => [System.Net.IPAddress.Parse("192.0.2.1")]);
            Require(LocalHost("192.0.2.1") == "127.0.0.1" && LocalHost(" ::1 ") == "::1" && LocalHost("192.0.2.2") == "192.0.2.2",
                "Only an address owned by this PC may be converted to loopback.");
            Require(MainWindow.ConnectionErrorMessage(new ObsConnectionException("Connect", inner:
                new System.Security.Authentication.AuthenticationException()), true).Contains("password"),
                "An authentication failure must identify the password field.");
            using var disabled = JsonDocument.Parse("""{"server_enabled":false,"server_port":4455}""");
            bool blocked = false;
            try { MainWindow.ParseLocalObsConnection(disabled.RootElement); }
            catch (InvalidOperationException) { blocked = true; }
            Require(blocked, "A disabled OBS WebSocket server must prompt the operator.");
            Directory.CreateDirectory(temporary);
            var settings = new PanelSettings { Theme = "Dark", ProtectedPassword = LocalSettings.ProtectPassword("synthetic-test-password") };
            LocalSettings.Save(settings);
            var loaded = LocalSettings.Load(out string? warning);
            Require(warning is null && loaded.Theme == "Dark", "Settings round trip failed.");
            Require(LocalSettings.ReadPassword(loaded) == "synthetic-test-password", "DPAPI round trip failed.");
            Require(!File.ReadAllText(Path.Combine(temporary, "panel.json")).Contains("synthetic-test-password", StringComparison.Ordinal), "Plain password was persisted.");
            string logo = Path.Combine(temporary, "logo.png");
            using (var bitmap = new Bitmap(100, 100))
            {
                using var graphics = Graphics.FromImage(bitmap);
                graphics.Clear(Color.CornflowerBlue);
                bitmap.Save(logo, ImageFormat.Png);
            }
            var project = new ProjectSettings { Name = "Synthetic verification", Description = "A local, synthetic renderer test.",
                Links = ["https://example.invalid", "", ""], Logo = logo, VibeWare = true };
            ProjectSettings saved = CardRenderer.Prepare(project, CancellationToken.None);
            DemoFileVerification.RunAsync(temporary, logo).GetAwaiter().GetResult();
            VerifyWorkflowAssetsAsync(logo).GetAwaiter().GetResult();
            Require(saved.Logo == "Project-logo.png", "Logo was not copied into the project assets.");
            var hashes = new Dictionary<string, byte[]>();
            foreach (var card in StudioCatalog.Default.CardSources)
            {
                string path = Path.Combine(LocalSettings.AssetsPath, card.FileName);
                using var bitmap = new Bitmap(path);
                Require(bitmap.Width == 2560 && bitmap.Height == 1440, "Invalid artwork dimensions.");
                if (card.FileName == "Thank-you-card.png") Require(bitmap.GetPixel(500, 500).A == 0, "Outro webcam opening is opaque.");
                if (card.FileName == "Compare-frame.png") Require(bitmap.GetPixel(500, 500).A == 0 && bitmap.GetPixel(1800, 500).A == 0, "Comparison openings are opaque.");
                hashes[path] = SHA256.HashData(File.ReadAllBytes(path));
            }
            string secondDirectory = Path.Combine(temporary, "Projects", WorkflowLibrary.NewId(), "Cards");
            var secondProject = project with { Name = "Second project", Logo = "" };
            CardRenderer.Prepare(secondProject, CancellationToken.None, secondDirectory);
            Require(SettingsStore.Load<ProjectSettings>(Path.Combine(secondDirectory, "project.json")).Name == secondProject.Name &&
                SettingsStore.Load<ProjectSettings>(LocalSettings.ProjectPath).Name == project.Name,
                "Rendering another project overwrote card metadata.");
            Require(!hashes[Path.Combine(LocalSettings.AssetsPath, "Intro-card.png")].SequenceEqual(
                SHA256.HashData(File.ReadAllBytes(Path.Combine(secondDirectory, "Intro-card.png")))),
                "Project artwork was not rendered independently.");
            VerifyWorkflowCards(secondDirectory, secondProject);
            string brokenLogo = Path.Combine(temporary, "broken.png");
            File.WriteAllText(brokenLogo, "synthetic malformed image");
            bool rejected = false;
            try { CardRenderer.Prepare(project with { Logo = brokenLogo }, CancellationToken.None); }
            catch (Exception error) when (error is ArgumentException or OutOfMemoryException or System.Runtime.InteropServices.ExternalException) { rejected = true; }
            Require(rejected, "Malformed image was not rejected.");
            foreach (var (path, hash) in hashes)
                Require(hash.SequenceEqual(SHA256.HashData(File.ReadAllBytes(path))), "Render failure changed an existing card.");
            Diagnostics.Record("synthetic.verification", new InvalidOperationException("synthetic private detail",
                new IOException("synthetic private inner detail")));
            string exported = Path.Combine(temporary, "logs.zip");
            Diagnostics.Export(exported);
            using (var archive = System.IO.Compression.ZipFile.OpenRead(exported))
            {
                Require(archive.Entries.All(entry => entry.Name == "environment.txt" || entry.Name.StartsWith("studio", StringComparison.Ordinal)), "Diagnostics exported configuration.");
                using var log = new StreamReader(archive.GetEntry("studio.log")!.Open());
                string text = log.ReadToEnd();
                Require(text.Contains("System.IO.IOException", StringComparison.Ordinal), "Diagnostic cause type was lost.");
                Require(!text.Contains("synthetic private", StringComparison.Ordinal), "Diagnostic messages exposed private details.");
            }
            File.WriteAllText(Path.Combine(AppContext.BaseDirectory, "windows-verification.txt"), "PASS: isolated DPAPI, settings, six GDI+ cards, per-step chapter and comparison artwork, transparency, failed-render preservation and diagnostic archive. No devices or OBS contacted.\n");
            return 0;
        }
        catch (Exception error)
        {
            File.WriteAllText(Path.Combine(AppContext.BaseDirectory, "windows-verification.txt"), "FAIL: " + error + "\n");
            return 1;
        }
        finally
        {
            StudioLog.Close();
            LocalSettings.VerificationDirectory = null;
            try { Directory.Delete(temporary, true); }
            catch (IOException) { }
        }
    }

    private static async Task VerifyWorkflowAssetsAsync(string logo)
    {
        var service = new StudioService(new AssetTestClient(logo));
        var workflow = new Workflow(WorkflowLibrary.NewId(), "Synthetic assets", null,
            [new(WorkflowLibrary.NewId(), "Intro", 10), new(WorkflowLibrary.NewId(), "Thank you", 10)]);
        var issues = await service.CheckWorkflowAssetsAsync(workflow);
        Require(issues.SequenceEqual(new (string Scene, string? Source)[] { ("Artwork group", "Missing video"), ("Thank you", null) }),
            "Asset verification did not distinguish a readable image, a missing group asset and an absent scene.");
    }

    private sealed class AssetTestClient(string logo) : IObsClient
    {
        public long ConnectionGeneration => 1;

        public Task<JsonElement> CallAsync(string requestType, object? data = null, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            object response = requestType switch
            {
                "GetSceneCollectionList" => new { currentSceneCollectionName = "Synthetic assets" },
                "GetSceneList" => new { scenes = new[] { new { sceneName = "Intro" } } },
                "GetSceneItemList" => new { sceneItems = new[]
                {
                    new { sourceName = "Artwork group", inputKind = (string?)null, isGroup = (bool?)true },
                    new { sourceName = "Readable image", inputKind = (string?)"image_source", isGroup = (bool?)null }
                } },
                "GetGroupSceneItemList" => new { sceneItems = new[] { new { sourceName = "Missing video", inputKind = "ffmpeg_source" } } },
                "GetInputSettings" when JsonSerializer.SerializeToElement(data).GetProperty("inputName").GetString() == "Readable image"
                    => new { inputSettings = new { file = logo } },
                "GetInputSettings" => new { inputSettings = new { local_file = logo + ".missing.mp4" } },
                _ => throw new InvalidOperationException($"Unexpected asset verification request: {requestType}.")
            };
            return Task.FromResult(JsonSerializer.SerializeToElement(response));
        }
    }

    private static void VerifyWorkflowCards(string directory, ProjectSettings project)
    {
        var first = new WorkflowStepCards("Start", "First chapter", "Before", "After");
        var second = first with { Chapter = "Finish", ChapterDescription = "Second chapter", CompareA = "Then", CompareB = "Now" };
        WorkflowStep Step(string scene, WorkflowStepCards? cards) => new(WorkflowLibrary.NewId(), scene, 10, Cards: cards);
        var steps = new[] { Step("Chapter", first), Step("Chapter", second), Step("Comparison A-B", first),
            Step("Comparison A-B", second), Step("Chapter", null), Step("Intro", null) };
        var flow = new Workflow(WorkflowLibrary.NewId(), "Synthetic", null, steps);
        var inputs = new Dictionary<string, string> { ["Chapter"] = "", ["Comparison A-B"] = "" };
        string Hash(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));
        string legacy = Hash(Path.Combine(directory, "Chapter-card.png"));
        CardRenderer.Prepare(project, default, directory, flow);
        var files = CardRenderer.PrepareWorkflow(flow, project, directory, inputs, default);
        string HashStep(int index) => Hash(files[steps[index].Id]);
        Require(files.Count == 5 && HashStep(0) == Hash(Path.Combine(directory, "Chapter-card.png")) &&
            HashStep(2) == Hash(Path.Combine(directory, "Compare-frame.png")) && HashStep(4) == legacy &&
            HashStep(0) != HashStep(1) && HashStep(2) != HashStep(3), "Per-step artwork or project preview is incorrect.");
        inputs["Chapter"] = files[steps[0].Id];
        string onAirHash = Hash(inputs["Chapter"]);
        var nextFlow = flow with { Steps = [steps[0] with { Cards = second }] };
        var next = CardRenderer.PrepareWorkflow(nextFlow, project, directory, inputs, default);
        Require(next[steps[0].Id] != inputs["Chapter"] && Hash(inputs["Chapter"]) == onAirHash,
            "Preparing a new workflow overwrote an image currently displayed in OBS.");
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
