using System.Runtime.InteropServices;
using System.Text.Json;
using VibeKit.StudioControls.Core;

namespace VibeKit.StudioControls.Host;

internal static class SubtitleCommand
{
    public static async Task<int> RunAsync(string[] args)
    {
        using var lifetime = new CancellationTokenSource();
        using var signal = OperatingSystem.IsLinux() ? PosixSignalRegistration.Create(PosixSignal.SIGTERM, context =>
            { context.Cancel = true; lifetime.Cancel(); }) : null;
        try
        {
            string path = "";
            if (args is ["--subtitle-ollama", "prepare", var model])
                await OllamaSubtitleTranslation.PrepareAsync(model,
                    new ProgressWriter<string>(status => Console.WriteLine(JsonSerializer.Serialize(new { status }))),
                    lifetime.Token, new ProgressWriter<FileDownloadProgress>(download => Console.WriteLine(
                        JsonSerializer.Serialize(new { download }, Program.Json))));
            else if (args is ["--subtitle-ollama", "translate", var original, var source, var target, var selected])
                path = await OllamaSubtitleTranslation.TranslateAsync(original, source, target, selected, lifetime.Token);
            else throw new ArgumentException("Invalid subtitle command.");
            Console.WriteLine(JsonSerializer.Serialize(new { ok = true, path }));
            return 0;
        }
        catch (Exception error) when (error is OllamaSubtitleException or ArgumentException or OperationCanceledException)
        {
            Console.WriteLine(JsonSerializer.Serialize(new { ok = false, error = error is OperationCanceledException ? "Transcription cancelled." : error.Message }));
            return 1;
        }
    }

    private sealed class ProgressWriter<T>(Action<T> write) : IProgress<T>
    {
        public void Report(T value) => write(value);
    }
}
