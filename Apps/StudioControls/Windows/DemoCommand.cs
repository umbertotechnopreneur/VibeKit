using System.Buffers.Binary;
using System.IO.Pipes;
using System.Text.Json;
using VibeKit.StudioControls.Core;

namespace VibeKit.StudioControls.Windows;

internal sealed record DemoCommandResult(int ExitCode, string Message);
internal sealed record DemoCommand(string Action, string Path)
{
    internal const string Export = "--export-demo", Import = "--import-and-apply";
    internal const string Usage = "StudioControls.Windows.exe --export-demo FILE.json | --import-and-apply FILE.json [--data-dir DIRECTORY]";

    internal static DemoCommand Parse(string[] args, out string? offlineRoot)
    {
        offlineRoot = null;
        if (args.Length is not (2 or 4) || args[0] is not (Export or Import) ||
            string.IsNullOrWhiteSpace(args[1]) || (args.Length == 4 && (args[2] != "--data-dir" || string.IsNullOrWhiteSpace(args[3]))))
            throw new ArgumentException(Usage);
        if (args.Length == 4)
        {
            offlineRoot = System.IO.Path.TrimEndingDirectorySeparator(System.IO.Path.GetFullPath(args[3]));
            string normal = System.IO.Path.GetFullPath(LocalSettings.DirectoryPath);
            if (string.Equals(offlineRoot, normal, StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("Omit --data-dir to use the active Studio Controls library.");
        }
        return new(args[0], System.IO.Path.GetFullPath(args[1]));
    }

    internal async Task<DemoCommandResult> RunHeadlessAsync(bool isolated)
    {
        DemoFiles.RecoverPendingImport();
        string fallbackName = File.Exists(DemoFiles.LibraryPath) ? new ProjectSettings().Name :
            SettingsStore.Load<ProjectSettings>(LocalSettings.ProjectPath).Name;
        var library = WorkflowLibrary.Load(DemoFiles.LibraryPath, fallbackName);
        if (Action == Export)
        {
            var model = new StudioLiveModel();
            model.SetLibrary(library);
            var project = model.ActiveProject!;
            var workflow = model.ActiveWorkflow!;
            DemoFiles.Export(Path, project, workflow, DemoFiles.ReadSettings(project), CancellationToken.None);
            return new(0, $"Exported {workflow.Steps.Length} steps.");
        }
        ObsClient? client = null;
        try
        {
            StudioService? service = null;
            if (!isolated)
            {
                try
                {
                    client = new ObsClient(MainWindow.ReadLocalObsConnection());
                    await client.ConnectAsync(timeout: TimeSpan.FromSeconds(4)).ConfigureAwait(false);
                    service = new StudioService(client);
                }
                catch (Exception error) when (error is IOException or InvalidOperationException or ObsConnectionException
                    or UnauthorizedAccessException or JsonException or OperationCanceledException)
                { service = null; }
            }
            if (service is not null)
            {
                var state = await service.GetStatusAsync().ConfigureAwait(false);
                if (!state.IsFresh || !state.ConnectionAvailable || state.IsRecording)
                    throw new InvalidOperationException("Import requires OBS to be idle with a confirmed recording status.");
            }
            var demo = await DemoFiles.ImportAsync(Path, library, CancellationToken.None).ConfigureAwait(false);
            if (service is null) return new(2, "Demo imported locally. Connect Studio Controls to OBS and apply the project.");
            try
            {
                var state = await MainWindow.ApplyDemoToObsAsync(service, demo,
                    DemoFiles.AssetsDirectory(demo.Library.ActiveProjectId), CancellationToken.None).ConfigureAwait(false);
                return state.ActionSucceeded && state.ConnectionAvailable && state.IsFresh && state.ActionWarnings.Count == 0
                    ? new(0, "Demo imported and applied to OBS.") : new(3, "Demo imported locally. Check the OBS scene collection and apply again.");
            }
            catch (Exception error)
            {
                Diagnostics.Record("demo.apply", error);
                return new(3, "Demo imported locally. The OBS update was incomplete. Check the scene collection and apply again.");
            }
        }
        finally { if (client is not null) await client.DisposeAsync().ConfigureAwait(false); }
    }
}

// A CLI caller gets the result of the same action as the visible editor, including
// its current selection. A pipe belongs to one Windows user and desktop session.
internal static class DemoCommandPipe
{
    internal static async Task<DemoCommandResult> SendAsync(string pipeName, DemoCommand command)
    {
        using var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        try { await pipe.ConnectAsync(4000).ConfigureAwait(false); }
        catch (TimeoutException)
        { throw new InvalidOperationException("The running Studio Controls did not accept the demo command. Close the older version and open the updated build."); }
        await WriteAsync(pipe, command, CancellationToken.None).ConfigureAwait(false);
        // A command may already have committed when a client disconnects. Never replay it.
        return await ReadAsync<DemoCommandResult>(pipe, CancellationToken.None).ConfigureAwait(false);
    }

    internal static async Task ListenAsync(string pipeName, MainWindow window, CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            try
            {
                using var pipe = new NamedPipeServerStream(pipeName, PipeDirection.InOut, 1,
                    PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await pipe.WaitForConnectionAsync(token).ConfigureAwait(false);
                using var reading = CancellationTokenSource.CreateLinkedTokenSource(token);
                reading.CancelAfter(TimeSpan.FromSeconds(5));
                var command = await ReadAsync<DemoCommand>(pipe, reading.Token).ConfigureAwait(false);
                if (command.Action is not (DemoCommand.Export or DemoCommand.Import) || !System.IO.Path.IsPathFullyQualified(command.Path))
                    throw new InvalidDataException("Invalid demo command.");
                var completion = new TaskCompletionSource<DemoCommandResult>(TaskCreationOptions.RunContinuationsAsynchronously);
                if (!window.DispatcherQueue.TryEnqueue(async () =>
                {
                    try
                    {
                        var result = command.Action == DemoCommand.Export
                            ? new DemoCommandResult(0, await window.ExportDemoAsync(command.Path))
                            : await window.ImportDemoAsync(command.Path);
                        completion.TrySetResult(result);
                    }
                    catch (Exception error) { completion.TrySetResult(new(1, error.Message)); }
                })) return;
                var result = await completion.Task.WaitAsync(token).ConfigureAwait(false);
                await WriteAsync(pipe, result, token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { return; }
            catch (Exception error) when (error is IOException or JsonException or OperationCanceledException or ArgumentException)
            { Diagnostics.Record("demo.pipe", error); }
        }
    }

    private static async Task<T> ReadAsync<T>(Stream stream, CancellationToken token)
    {
        byte[] prefix = new byte[4];
        await stream.ReadExactlyAsync(prefix, token).ConfigureAwait(false);
        int length = BinaryPrimitives.ReadInt32LittleEndian(prefix);
        if (length is < 1 or > 128 * 1024) throw new InvalidDataException("Invalid demo command length.");
        byte[] data = new byte[length];
        await stream.ReadExactlyAsync(data, token).ConfigureAwait(false);
        return JsonSerializer.Deserialize<T>(data) ?? throw new InvalidDataException("Empty demo command.");
    }

    private static async Task WriteAsync<T>(Stream stream, T value, CancellationToken token)
    {
        byte[] data = JsonSerializer.SerializeToUtf8Bytes(value);
        byte[] prefix = new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(prefix, data.Length);
        await stream.WriteAsync(prefix, token).ConfigureAwait(false);
        await stream.WriteAsync(data, token).ConfigureAwait(false);
        await stream.FlushAsync(token).ConfigureAwait(false);
    }
}
