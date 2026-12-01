using System.Text.Json;
using VibeKit.StudioControls.Core;

internal static class TakeTests
{
    private sealed class Set
    {
        internal FakeObs Obs { get; } = new() { Scene = "Software Demo", Recording = true };
        internal string Collection = "demo";
        internal bool Paused;
        internal bool RejectScene;
        internal Dictionary<string, bool> Mutes = new() { ["Mic/Aux"] = false, ["Desktop Audio"] = true, ["Guest mic"] = false };

        internal Set() => Obs.Handle = (method, data) =>
        {
            object? reply = method switch
            {
                "GetRecordStatus" => new { outputActive = Obs.Recording, outputPaused = Paused, outputTimecode = "00:01:04" },
                "GetSceneCollectionList" => new { currentSceneCollectionName = Collection },
                "GetSceneList" => new { currentProgramSceneName = Obs.Scene, currentProgramSceneUuid = Obs.Scene + "-id",
                    scenes = new[] { Obs.Scene, "Privacy" }.Distinct().Select(n => new { sceneName = n, sceneUuid = n + "-id" }) },
                "GetCurrentProgramScene" => new { currentProgramSceneName = Obs.Scene, currentProgramSceneUuid = Obs.Scene + "-id" },
                "GetSpecialInputs" => new { mic1 = "Mic/Aux", mic2 = "Guest mic", desktop1 = "Desktop Audio" },
                "GetInputList" => new { inputs = Mutes.Keys.Select(n => new { inputName = n, inputUuid = n + "-id" }) },
                "GetInputMute" => new { inputMuted = Mutes[Input(data)] },
                _ => null
            };
            if (reply is not null) return JsonSerializer.SerializeToElement(reply);
            if (method == "PauseRecord") Paused = true;
            if (method == "ResumeRecord") Paused = false;
            if (method == "SetInputMute") Mutes[Input(data)] = data.GetProperty("inputMuted").GetBoolean();
            if (method == "SetCurrentProgramScene")
            {
                if (RejectScene) throw new InvalidOperationException("Synthetic scene rejection.");
                Obs.Scene = data.GetProperty("sceneUuid").GetString()![..^3];
            }
            return null;
        };
        private static string Input(JsonElement data) => data.TryGetProperty("inputUuid", out var uuid)
            ? uuid.GetString()![..^3] : data.GetProperty("inputName").GetString()!;
    }

    private static void Require(bool condition)
    {
        if (!condition) throw new Exception("Live take expectation failed.");
    }

    private static async Task Rejected(Func<Task> action)
    {
        try { await action(); }
        catch (InvalidOperationException) { return; }
        throw new Exception("Expected a rejected command.");
    }

    public static async Task Privacy()
    {
        var fixture = new Set();
        var service = new StudioService(fixture.Obs);
        Require((await service.SetPrivacyAsync(true)).PrivacyRestoreAvailable && fixture.Obs.Scene == "Privacy" &&
            fixture.Mutes.Values.All(muted => muted));
        var recovered = await service.SetPrivacyAsync(false);
        Require(!recovered.PrivacyRestoreAvailable && fixture.Obs.Scene == "Software Demo" && !fixture.Mutes["Mic/Aux"] &&
            fixture.Mutes["Desktop Audio"] && !fixture.Mutes["Guest mic"]);
        fixture.RejectScene = true;
        await Rejected(() => service.SetPrivacyAsync(true));
        Require(service.CanRestorePrivacy && fixture.Mutes["Mic/Aux"]);
        fixture.RejectScene = false;
        await service.SetPrivacyAsync(false);
        Require(!fixture.Mutes["Mic/Aux"]);
        await service.SetPrivacyAsync(true);
        fixture.Collection = "other";
        await Rejected(() => service.SetPrivacyAsync(false));
        Require(!service.CanRestorePrivacy && fixture.Obs.Scene == "Privacy" && fixture.Mutes["Mic/Aux"]);
    }

    public static async Task Pause()
    {
        var fixture = new Set();
        var service = new StudioService(fixture.Obs);
        await service.GetWorkflowScenesAsync(requiredScenes: ["Software Demo"]);
        Require((await service.SetTakePausedAsync(true, "Software Demo")).IsPaused);
        fixture.Obs.Scene = "Detail";
        await Rejected(() => service.SetTakePausedAsync(false, "Software Demo"));
        Require(fixture.Paused && !fixture.Obs.Requests.Any(r => r.Type == "ResumeRecord"));
        fixture.Obs.Scene = "Software Demo";
        Require(!(await service.SetTakePausedAsync(false, "Software Demo")).IsPaused);
        Require(!fixture.Obs.Requests.Any(r => r.Type is "StartRecord" or "StopRecord" or "SetCurrentProgramScene"));
        await Rejected(() => service.SetTakePausedAsync(false, "Software Demo"));
        await service.SetTakePausedAsync(true, "Software Demo");
        fixture.Obs.RecordingEpoch++;
        await Rejected(() => service.SetTakePausedAsync(false, "Software Demo"));
        Require(fixture.Paused && fixture.Obs.Requests.Count(r => r.Type == "ResumeRecord") == 1);
    }
}
