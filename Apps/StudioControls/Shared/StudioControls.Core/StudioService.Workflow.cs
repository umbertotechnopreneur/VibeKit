using System.Text.Json;

namespace VibeKit.StudioControls.Core;

public sealed class WorkflowTransitionRecoveryException(Exception error)
    : InvalidOperationException("Check the destination scene's transition override in OBS. Restoration was not confirmed.", error);

public sealed partial class StudioService
{
    // Access only under operations. Explicit preflight binds one run to the current OBS collection.
    private sealed record WorkflowSession(string Collection, string InitialScene, long Generation, bool WasRecording,
        Dictionary<string, string> SceneIds, Dictionary<string, string> ArtworkFiles);
    private WorkflowSession? workflowSession;

    // The host reads this while it still owns the preflight operation slot. A second
    // status poll could otherwise adopt a manual scene change as the starting scene.
    public (string Scene, bool Recording) CheckedWorkflowStart => workflowSession is { } session
        ? (session.InitialScene, session.WasRecording) : throw new InvalidOperationException("Check the workflow first.");

    public IReadOnlyDictionary<string, string> CheckedWorkflowArtwork => workflowSession?.ArtworkFiles
        ?? throw new InvalidOperationException("Check the workflow first.");

    public Task<IReadOnlySet<string>> GetWorkflowScenesAsync(CancellationToken token = default, IEnumerable<string>? requiredScenes = null,
        IEnumerable<string>? transitions = null, bool checkStepArtwork = false) =>
        RunAsync<IReadOnlySet<string>>(async deadline =>
        {
            workflowSession = null;
            string collection = await CurrentCollectionAsync(deadline).ConfigureAwait(false);
            JsonElement response = await CallAsync("GetSceneList", null, deadline).ConfigureAwait(false);
            var sceneIds = response.GetProperty("scenes").EnumerateArray().ToDictionary(
                scene => scene.GetProperty("sceneName").GetString() ?? throw new InvalidDataException("Invalid scene list."),
                scene => JsonRead.String(scene, "sceneUuid"));
            var names = sceneIds.Keys.ToHashSet(StringComparer.Ordinal);
            string[] requested = transitions?.Where(choice => choice != "default").Distinct().ToArray() ?? [];
            if (requested.Length > 0)
            {
                var available = await WorkflowTransitionsAsync(deadline).ConfigureAwait(false);
                foreach (string choice in requested) ResolveTransition(available, choice);
            }
            JsonElement status = await CallAsync("GetRecordStatus", null, deadline).ConfigureAwait(false);
            if (requiredScenes?.Contains("Comparison A-B") == true && names.Contains("Comparison A-B"))
                await CheckComparisonAsync(deadline).ConfigureAwait(false);
            if (status.GetProperty("outputPaused").GetBoolean())
                throw new InvalidOperationException("Recording is paused.");
            var artwork = new Dictionary<string, string>();
            if (checkStepArtwork && requiredScenes is not null)
            {
                foreach (var card in catalog.CardSources)
                {
                    if (card.WorkflowScene is not { } scene || !names.Contains(scene) || !requiredScenes.Contains(scene)) continue;
                    JsonElement items = await CallAsync("GetSceneItemList", new { sceneName = scene }, deadline).ConfigureAwait(false);
                    if (!items.GetProperty("sceneItems").EnumerateArray().Any(item => JsonRead.String(item, "sourceName") == card.SourceName))
                        throw new InvalidOperationException($"Missing workflow image source: {scene} · {card.SourceName}");
                    artwork.Add(scene, await ReadArtworkFileAsync(card.SourceName, deadline).ConfigureAwait(false));
                }
            }
            workflowSession = new(collection, response.GetProperty("currentProgramSceneName").GetString()
                ?? throw new InvalidDataException("Invalid active scene."), client.ConnectionGeneration,
                status.GetProperty("outputActive").GetBoolean(), sceneIds, artwork);
            return names;
        }, token);

    private async Task<string> ReadArtworkFileAsync(string name, CancellationToken token)
    {
        JsonElement input = await CallAsync("GetInputSettings", new { inputName = name }, token).ConfigureAwait(false);
        if (JsonRead.String(input, "inputKind") != "image_source")
            throw new InvalidOperationException($"Expected an OBS image source: {name}");
        return JsonRead.String(input.GetProperty("inputSettings"), "file");
    }

    public Task<IReadOnlyList<(string Scene, string? Source)>> CheckWorkflowAssetsAsync(Workflow workflow,
        CancellationToken token = default) => RunAsync<IReadOnlyList<(string, string?)>>(async deadline =>
    {
        string collection = await CurrentCollectionAsync(deadline).ConfigureAwait(false);
        var response = await CallAsync("GetSceneList", null, deadline).ConfigureAwait(false);
        var scenes = response.GetProperty("scenes").EnumerateArray()
            .Select(scene => JsonRead.String(scene, "sceneName")).ToHashSet(StringComparer.Ordinal);
        var issues = new List<(string, string?)>();
        var visited = new HashSet<string>(StringComparer.Ordinal);
        var checkedInputs = new Dictionary<string, bool>(StringComparer.Ordinal);
        foreach (string scene in workflow.Steps.Select(step => step.Scene).Distinct(StringComparer.Ordinal))
        {
            if (!scenes.Contains(scene)) issues.Add((scene, null));
            else await VisitSceneAsync(scene, isGroup: false).ConfigureAwait(false);
        }
        if (await CurrentCollectionAsync(deadline).ConfigureAwait(false) != collection)
            throw new InvalidOperationException("The OBS scene collection changed.");
        return issues;

        async Task VisitSceneAsync(string scene, bool isGroup)
        {
            if (!visited.Add(scene)) return;
            var items = await CallAsync(isGroup ? "GetGroupSceneItemList" : "GetSceneItemList",
                new { sceneName = scene }, deadline).ConfigureAwait(false);
            foreach (var item in items.GetProperty("sceneItems").EnumerateArray())
            {
                deadline.ThrowIfCancellationRequested();
                string source = JsonRead.String(item, "sourceName");
                bool group = item.TryGetProperty("isGroup", out var flag) && flag.ValueKind == JsonValueKind.True;
                if (group || scenes.Contains(source))
                {
                    await VisitSceneAsync(source, group).ConfigureAwait(false);
                    continue;
                }
                string kind = JsonRead.String(item, "inputKind");
                if (kind is not ("image_source" or "ffmpeg_source" or "slideshow" or "slideshow_v2" or "vlc_source")) continue;
                if (!checkedInputs.TryGetValue(source, out bool valid))
                {
                    var input = await CallAsync("GetInputSettings", new { inputName = source }, deadline).ConfigureAwait(false);
                    valid = CheckLocalInputFiles(kind, input.GetProperty("inputSettings"));
                    checkedInputs.Add(source, valid);
                }
                if (!valid) issues.Add((scene, source));
            }
        }
    }, token);

    private static bool CheckLocalInputFiles(string kind, JsonElement settings)
    {
        if (kind == "image_source") return ReadableAsset(JsonRead.String(settings, "file"));
        if (kind == "ffmpeg_source")
        {
            // OBS omits is_local_file when it uses its default value (true).
            bool local = !settings.TryGetProperty("is_local_file", out var flag) || flag.ValueKind == JsonValueKind.True;
            return !local || ReadableAsset(JsonRead.String(settings, "local_file"));
        }

        string key = kind == "vlc_source" ? "playlist" : "files";
        if (!settings.TryGetProperty(key, out var files) || files.ValueKind != JsonValueKind.Array || files.GetArrayLength() == 0)
            return false;
        return files.EnumerateArray().All(file =>
        {
            string path = JsonRead.String(file, "value");
            return (kind == "vlc_source" && path.Contains("://", StringComparison.Ordinal)) || ReadableAsset(path, allowDirectory: true);
        });
    }

    private static bool ReadableAsset(string path, bool allowDirectory = false)
    {
        if (!Path.IsPathFullyQualified(path)) return false;
        try
        {
            if (allowDirectory && Directory.Exists(path)) return Directory.EnumerateFiles(path).Any();
            if (!File.Exists(path)) return false;
            using var file = File.OpenRead(path);
            return file.Length > 0;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return false;
        }
    }

    private async Task<string> CurrentCollectionAsync(CancellationToken token) =>
        (await CallAsync("GetSceneCollectionList", null, token).ConfigureAwait(false))
            .GetProperty("currentSceneCollectionName").GetString() ?? throw new InvalidDataException("Invalid scene collection.");

    private async Task<Dictionary<string, string>> WorkflowTransitionsAsync(CancellationToken token)
    {
        JsonElement response = await CallAsync("GetSceneTransitionList", null, token).ConfigureAwait(false);
        return response.GetProperty("transitions").EnumerateArray().ToDictionary(
            item => item.GetProperty("transitionName").GetString() ?? throw new InvalidDataException("Invalid transition name."),
            item => item.GetProperty("transitionKind").GetString() ?? throw new InvalidDataException("Invalid transition kind."));
    }

    private static string ResolveTransition(Dictionary<string, string> available, string transition)
    {
        if (transition is "cut" or "fade")
            foreach (var item in available)
                if (item.Value == transition + "_transition") return item.Key;
        throw new InvalidOperationException("The selected workflow transition is unavailable in OBS.");
    }

    private void CheckWorkflowConnection(WorkflowSession session)
    {
        if (session.Generation != client.ConnectionGeneration) throw new InvalidOperationException("OBS connection changed.");
    }

    private async Task CheckWorkflowSessionAsync(WorkflowSession session, CancellationToken token)
    {
        CheckWorkflowConnection(session);
        if (await CurrentCollectionAsync(token).ConfigureAwait(false) != session.Collection)
            throw new InvalidOperationException("The OBS scene collection changed.");
    }

    private async Task<bool> CheckWorkflowInputAsync(WorkflowSession session, string expected, CancellationToken token)
    {
        await CheckWorkflowSessionAsync(session, token).ConfigureAwait(false);
        JsonElement status = await CallAsync("GetRecordStatus", null, token).ConfigureAwait(false);
        bool recording = status.GetProperty("outputActive").GetBoolean();
        if (status.GetProperty("outputPaused").GetBoolean() || (session.WasRecording && !recording))
            throw new InvalidOperationException("Recording was paused or stopped.");
        if (!await IsCurrentSceneAsync(expected, token).ConfigureAwait(false))
            throw new InvalidOperationException("The active OBS scene changed. Playback stopped.");
        CheckWorkflowConnection(session);
        return recording;
    }

    /// <summary>Confirm the target program scene and return the recording state checked during the switch.</summary>
    public Task<bool> SetWorkflowSceneAsync(string scene, string? expectedCurrent, CancellationToken token = default,
        string transition = "default", string? artworkPath = null)
    {
        if (!catalog.Scenes.Any(item => item.Name == scene)) throw new ArgumentException("Unknown workflow scene.");
        return RunAsync(async deadline =>
        {
            var session = workflowSession ?? throw new InvalidOperationException("Check the workflow scenes before playback.");
            workflowSession = null; // Require explicit preflight after an uncertain outcome.
            string expected = expectedCurrent ?? session.InitialScene;
            if (scene == "Comparison A-B")
            {
                await CheckWorkflowSessionAsync(session, deadline).ConfigureAwait(false);
                await CheckComparisonAsync(deadline).ConfigureAwait(false);
            }
            bool recording = await CheckWorkflowInputAsync(session, expected, deadline).ConfigureAwait(false);
            if (artworkPath is not null)
            {
                if (!session.ArtworkFiles.TryGetValue(scene, out string? previous))
                    throw new InvalidOperationException("Check the workflow artwork before playback.");
                string name = catalog.CardSources.Single(card => card.WorkflowScene == scene).SourceName;
                if (await ReadArtworkFileAsync(name, deadline).ConfigureAwait(false) != previous)
                    throw new InvalidOperationException("The OBS artwork changed. Check the workflow again.");
                recording = await CheckWorkflowInputAsync(session with { WasRecording = recording }, expected, deadline).ConfigureAwait(false);
                await CallAsync("SetInputSettings", new { inputName = name, inputSettings = new { file = artworkPath }, overlay = true }, deadline).ConfigureAwait(false);
                // OBS may normalize separators. Use its confirmed spelling for the next step.
                string applied = await ReadArtworkFileAsync(name, deadline).ConfigureAwait(false);
                if (!string.Equals(applied.Replace('\\', '/'), artworkPath.Replace('\\', '/'), StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("OBS did not confirm the workflow artwork.");
                session.ArtworkFiles[scene] = applied;
                recording = await CheckWorkflowInputAsync(session with { WasRecording = recording }, expected, deadline).ConfigureAwait(false);
            }
            if (scene != expected)
            {
                // Prefer the preflight identity; a replacement scene may reuse the display name.
                Dictionary<string, string?> target = session.SceneIds.GetValueOrDefault(scene) is { Length: > 0 } uuid
                    ? new() { ["sceneUuid"] = uuid } : new() { ["sceneName"] = scene };
                if (transition == "default")
                    await CallAsync("SetCurrentProgramScene", target, deadline).ConfigureAwait(false);
                else
                    recording = await SwitchWithTransitionAsync(session with { WasRecording = recording }, target,
                        expected, transition, deadline).ConfigureAwait(false);
            }
            if (!await IsCurrentSceneAsync(scene, deadline).ConfigureAwait(false))
                throw new InvalidOperationException("OBS did not confirm the requested scene.");
            workflowSession = session with { WasRecording = recording };
            return recording;
        }, token);
    }

    private async Task<bool> SwitchWithTransitionAsync(WorkflowSession session,
        Dictionary<string, string?> target, string expected, string transition, CancellationToken token)
    {
        var available = await WorkflowTransitionsAsync(token).ConfigureAwait(false);
        string chosen = ResolveTransition(available, transition);
        async Task<string?> ReadOverrideAsync(CancellationToken ct) =>
            (await CallAsync("GetSceneSceneTransitionOverride", target, ct).ConfigureAwait(false))
                .GetProperty("transitionName").GetString();
        Task WriteOverrideAsync(string? name, CancellationToken ct)
        {
            CheckWorkflowConnection(session);
            var fields = new Dictionary<string, string?>(target) { ["transitionName"] = name };
            return CallAsync("SetSceneSceneTransitionOverride", fields, ct);
        }
        async Task<bool> SwitchAsync()
        {
            bool recording = await CheckWorkflowInputAsync(session, expected, token).ConfigureAwait(false);
            await CallAsync("SetCurrentProgramScene", target, token).ConfigureAwait(false);
            return recording;
        }

        await CheckWorkflowSessionAsync(session, token).ConfigureAwait(false);
        string? previous = await ReadOverrideAsync(token).ConfigureAwait(false);
        if (previous == chosen) return await SwitchAsync().ConfigureAwait(false);
        if (previous is not null && !available.ContainsKey(previous))
            throw new InvalidOperationException("Check the destination scene's existing transition override in OBS.");
        try { await WriteOverrideAsync(chosen, token).ConfigureAwait(false); }
        catch (ObsConnectionException error) when (error.RequestSent)
        { throw new WorkflowTransitionRecoveryException(error); }
        try
        {
            return await SwitchAsync().ConfigureAwait(false);
        }
        finally
        {
            // A manual stop cancels the switch, but still permits restoring our own override.
            using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            try
            {
                await CheckWorkflowSessionAsync(session, cleanup.Token).ConfigureAwait(false);
                if (await ReadOverrideAsync(cleanup.Token).ConfigureAwait(false) == chosen)
                {
                    await WriteOverrideAsync(previous, cleanup.Token).ConfigureAwait(false);
                    if (await ReadOverrideAsync(cleanup.Token).ConfigureAwait(false) != previous)
                        throw new InvalidDataException("The transition override changed.");
                }
            }
            catch (Exception error) when (IsStatusFailure(error))
            { throw new WorkflowTransitionRecoveryException(error); }
        }
    }
}
