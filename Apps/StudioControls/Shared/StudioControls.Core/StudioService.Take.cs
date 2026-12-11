using System.Text.Json;

namespace VibeKit.StudioControls.Core;

public sealed partial class StudioService
{
    private sealed record PrivacyInput(string Name, string Id, bool Muted);
    private sealed record PrivacySnapshot(long Generation, string Collection, string Scene, string SceneId,
        string PrivacyId, PrivacyInput[] Inputs);

    private volatile PrivacySnapshot? privacy;
    public bool CanRestorePrivacy => privacy is not null;

    public Task<StudioStatus> SetPrivacyAsync(bool enabled, CancellationToken token = default) =>
        RunAsync(async deadline =>
        {
            if (enabled)
            {
                if (privacy is not null) throw new InvalidOperationException("Restore the previous scene and audio first.");
                var original = await CapturePrivacyAsync(deadline).ConfigureAwait(false);
                // Keep this even on a partial write. Only an explicit Restore may reopen an input.
                privacy = original;
                foreach (var input in original.Inputs.Where(input => !input.Muted))
                    await WriteMuteAsync(input, true, deadline).ConfigureAwait(false);
                await SwitchPrivacySceneAsync("Privacy", original.PrivacyId, deadline).ConfigureAwait(false);
            }
            else
            {
                var original = privacy ?? throw new InvalidOperationException("No privacy state to restore.");
                if (original.Generation != client.ConnectionGeneration ||
                    original.Collection != await CurrentCollectionAsync(deadline).ConfigureAwait(false))
                {
                    privacy = null;
                    throw new InvalidOperationException("OBS changed. Check the current scene and audio in OBS.");
                }
                var current = await CallAsync("GetCurrentProgramScene", null, deadline).ConfigureAwait(false);
                if (MatchesScene(current, "Privacy", original.PrivacyId))
                    await SwitchPrivacySceneAsync(original.Scene, original.SceneId, deadline).ConfigureAwait(false);
                else if (!MatchesScene(current, original.Scene, original.SceneId))
                {
                    privacy = null;
                    throw new InvalidOperationException("The scene changed. Check the current scene and audio in OBS.");
                }
                // Restore audio only once the original program scene is confirmed.
                foreach (var input in original.Inputs)
                {
                    var observed = await CallAsync("GetInputMute", InputKey(input), deadline).ConfigureAwait(false);
                    if (observed.GetProperty("inputMuted").GetBoolean() != input.Muted)
                        await WriteMuteAsync(input, input.Muted, deadline).ConfigureAwait(false);
                }
                privacy = null;
            }
            return await ReadStatusAsync(deadline).ConfigureAwait(false);
        }, token);

    private async Task<PrivacySnapshot> CapturePrivacyAsync(CancellationToken token)
    {
        long generation = client.ConnectionGeneration;
        string collection = await CurrentCollectionAsync(token).ConfigureAwait(false);
        var scenes = await CallAsync("GetSceneList", null, token).ConfigureAwait(false);
        string original = scenes.GetProperty("currentProgramSceneName").GetString() ?? "";
        if (original.Length == 0 || original == "Privacy")
            throw new InvalidOperationException("Choose the scene to return to before enabling privacy.");
        var hidden = scenes.GetProperty("scenes").EnumerateArray()
            .FirstOrDefault(scene => JsonRead.String(scene, "sceneName") == "Privacy");
        if (hidden.ValueKind != JsonValueKind.Object)
            throw new InvalidOperationException("The privacy scene is missing in OBS.");
        var names = catalog.AudioInputs.ToHashSet(StringComparer.Ordinal);
        var special = await CallAsync("GetSpecialInputs", null, token).ConfigureAwait(false);
        foreach (var slot in new[] { "desktop1", "desktop2", "mic1", "mic2", "mic3", "mic4" })
            if (JsonRead.String(special, slot) is { Length: > 0 } name) names.Add(name);
        var list = await CallAsync("GetInputList", null, token).ConfigureAwait(false);
        var inputs = new List<PrivacyInput>();
        foreach (var item in list.GetProperty("inputs").EnumerateArray())
        {
            string name = JsonRead.String(item, "inputName");
            if (!names.Contains(name)) continue;
            var input = new PrivacyInput(name, JsonRead.String(item, "inputUuid"), false);
            var state = await CallAsync("GetInputMute", InputKey(input), token).ConfigureAwait(false);
            inputs.Add(input with { Muted = state.GetProperty("inputMuted").GetBoolean() });
        }
        string sceneId = JsonRead.String(scenes, "currentProgramSceneUuid");
        var current = await CallAsync("GetCurrentProgramScene", null, token).ConfigureAwait(false);
        if (generation != client.ConnectionGeneration || !MatchesScene(current, original, sceneId) ||
            collection != await CurrentCollectionAsync(token).ConfigureAwait(false))
            throw new InvalidOperationException("OBS changed. Check the current scene and audio in OBS.");
        return new(generation, collection, original, sceneId, JsonRead.String(hidden, "sceneUuid"), [.. inputs]);
    }

    private static bool MatchesScene(JsonElement observed, string name, string id) =>
        JsonRead.String(observed, "currentProgramSceneName") == name &&
        (id.Length == 0 || JsonRead.String(observed, "currentProgramSceneUuid") == id);

    private static Dictionary<string, object> InputKey(PrivacyInput input) => input.Id.Length > 0
        ? new() { ["inputUuid"] = input.Id } : new() { ["inputName"] = input.Name };

    private Task<JsonElement> WriteMuteAsync(PrivacyInput input, bool muted, CancellationToken token)
    {
        var data = InputKey(input);
        data["inputMuted"] = muted;
        return CallAsync("SetInputMute", data, token);
    }

    private async Task SwitchPrivacySceneAsync(string name, string id, CancellationToken token)
    {
        object target = id.Length > 0 ? new { sceneUuid = id } : new { sceneName = name };
        await CallAsync("SetCurrentProgramScene", target, token).ConfigureAwait(false);
        if (!MatchesScene(await CallAsync("GetCurrentProgramScene", null, token).ConfigureAwait(false), name, id))
            throw new InvalidOperationException("OBS did not confirm the scene. Check the current scene and audio in OBS.");
    }

    private (long Connection, long Take)? heldRecording;

    public Task<StudioStatus> SetTakePausedAsync(bool paused, string expectedScene, CancellationToken token = default) =>
        RunAsync(async deadline =>
        {
            var take = TakeIdentity;
            if (!paused && heldRecording != take)
                throw new InvalidOperationException("Recording state changed. Check OBS.");
            var session = workflowSession ?? throw new InvalidOperationException("Check the workflow scenes before playback.");
            await CheckWorkflowSessionAsync(session, deadline).ConfigureAwait(false);
            var scene = await CallAsync("GetCurrentProgramScene", null, deadline).ConfigureAwait(false);
            if (!session.SceneIds.TryGetValue(expectedScene, out var uuid) || !MatchesScene(scene, expectedScene, uuid))
                throw new InvalidOperationException("OBS scene changed manually.");
            var record = await CallAsync("GetRecordStatus", null, deadline).ConfigureAwait(false);
            if (take != TakeIdentity || !record.GetProperty("outputActive").GetBoolean() || record.GetProperty("outputPaused").GetBoolean() == paused)
                throw new InvalidOperationException("Recording state changed. Check OBS.");
            heldRecording = null;
            await CallAsync(paused ? "PauseRecord" : "ResumeRecord", null, deadline).ConfigureAwait(false);
            var result = await ReadStatusAsync(deadline).ConfigureAwait(false);
            if (take != TakeIdentity || !result.IsFresh || !result.ConnectionAvailable || !result.IsRecording || result.IsPaused != paused || result.SceneName != expectedScene)
                throw new InvalidOperationException("Recording state changed. Check OBS.");
            if (paused) heldRecording = take;
            return result;
        }, token);
}
