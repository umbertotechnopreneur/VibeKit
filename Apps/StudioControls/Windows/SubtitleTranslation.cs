using System.IO.Compression;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using VibeKit.StudioControls.Core;

namespace VibeKit.StudioControls.Windows;

internal static class SubtitleTranslation
{
    private const string InstallError = "Could not install the translation tools. Check your internet connection and available storage.";
    private const string MissingTools = "Install the translation tools for the selected languages first.";
    private const string TranslationError = "Could not translate the subtitles. Check the source SRT and installed language models.";
    private const string LanguageError = "Choose a spoken language before installing or generating translations.";
    private const string PythonUrl = "https://www.python.org/ftp/python/3.12.10/python-3.12.10-embed-amd64.zip";
    private const string PythonDigest = "4ACBED6DD1C744B0376E3B1CF57CE906F9DC9E95E68824584C8099A63025A3C3";
    private static readonly HttpClient Client = new() { Timeout = TimeSpan.FromMinutes(3) };
    internal static string DirectoryPath => Path.Combine(LocalSettings.DirectoryPath, "translation");
    private static string RuntimePath => Path.Combine(DirectoryPath, "runtime-ct2-4.9.1");
    private static string Python => Path.Combine(RuntimePath, "python.exe");
    internal static string Models => Path.Combine(DirectoryPath, "models");
    private static string Worker => Path.Combine(AppContext.BaseDirectory, "SubtitleTranslation.py");

    private static bool Supported(string code) => code is "it" or "en" or "vi" or "fr" or "de" or "ko" or "zh" or "ja";

    private static bool HasModel(string from, string to) =>
        File.Exists(Path.Combine(Models, from + "-" + to, "model", "model.bin"))
        && File.Exists(Path.Combine(Models, from + "-" + to, "sentencepiece.model"));

    public static bool IsReady(string sourceLanguage, string targetLanguage) =>
        Supported(sourceLanguage) && Supported(targetLanguage) && (sourceLanguage == targetLanguage ||
            File.Exists(Python) && (HasModel(sourceLanguage, targetLanguage) ||
                                    HasModel(sourceLanguage, "en") && HasModel("en", targetLanguage)));

    public static async Task InstallAsync(string sourceLanguage, IReadOnlyList<string> targetLanguages,
        IProgress<string>? progress, CancellationToken token, IProgress<FileDownloadProgress>? downloads = null)
    {
        token.ThrowIfCancellationRequested();
        var targets = targetLanguages.Distinct(StringComparer.Ordinal).Where(code => code != sourceLanguage).ToArray();
        if (targets.Length == 0) return;
        if (!Supported(sourceLanguage) || targets.Any(code => !Supported(code))) throw new SubtitleExtractionException(LanguageError);
        if (targets.All(target => IsReady(sourceLanguage, target))) return;
        try
        {
            Directory.CreateDirectory(DirectoryPath);
            using var gate = new FileStream(Path.Combine(DirectoryPath, "setup.lock"), FileMode.OpenOrCreate,
                FileAccess.Write, FileShare.None);
            if (!File.Exists(Python))
            {
                progress?.Report("Installing the local translation engine…");
                string stage = Path.Combine(DirectoryPath, ".runtime-" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(stage);
                try
                {
                    await StageEmbeddedPythonAsync(stage, InstallError, token, downloads).ConfigureAwait(false);
                    progress?.Report("Installing the local translation engine…");
                    await SubtitleTranscriber.RunAsync(Path.Combine(stage, "python.exe"), ["-I", Worker, "bootstrap"],
                        stage, InstallError, token, phase: progress, downloads: downloads).ConfigureAwait(false);
                    token.ThrowIfCancellationRequested();
                    Directory.Move(stage, RuntimePath);
                }
                finally { CleanDirectory(stage); }
            }

            progress?.Report("Installing the selected language models…");
            string modelStaging = Path.Combine(DirectoryPath, ".models-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(modelStaging);
            try
            {
                await SubtitleTranscriber.RunAsync(Python, ["-I", Worker, "install", Models, sourceLanguage, .. targets],
                    modelStaging, InstallError, token, phase: progress, downloads: downloads).ConfigureAwait(false);
            }
            finally { CleanDirectory(modelStaging); }
            if (!targets.All(target => IsReady(sourceLanguage, target))) throw new SubtitleExtractionException(InstallError);
        }
        catch (Exception error) when (error is IOException or InvalidDataException or HttpRequestException or UnauthorizedAccessException
                                      || error is OperationCanceledException && !token.IsCancellationRequested)
        { throw new SubtitleExtractionException(InstallError); }
    }

    // Both post-production workers use the same verified interpreter distribution, in separate directories.
    internal static async Task StageEmbeddedPythonAsync(string stage, string failure, CancellationToken token,
        IProgress<FileDownloadProgress>? downloads = null)
    {
        string archive = Path.Combine(stage, "python.zip");
        using (var response = await Client.GetAsync(PythonUrl, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false))
        {
            response.EnsureSuccessStatusCode();
            await using var destination = File.Create(archive);
            await using var source = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
            await new DownloadProgressReporter(Path.GetFileName(new Uri(PythonUrl).AbsolutePath), downloads)
                .CopyAsync(source, destination, response.Content.Headers.ContentLength, token).ConfigureAwait(false);
        }
        await using (var input = File.OpenRead(archive))
        {
            byte[] digest = await SHA256.HashDataAsync(input, token).ConfigureAwait(false);
            if (!Convert.ToHexString(digest).Equals(PythonDigest, StringComparison.Ordinal))
                throw new SubtitleExtractionException(failure);
        }
        ZipFile.ExtractToDirectory(archive, stage);
        File.Delete(archive);
        Directory.CreateDirectory(Path.Combine(stage, "Lib", "site-packages"));
        await File.WriteAllTextAsync(Path.Combine(stage, "python312._pth"),
            "python312.zip\n.\nLib/site-packages\nimport site\n", token).ConfigureAwait(false);
    }

    public static async Task<string> TranslateAsync(string sourceSrtPath, string mediaPath, string sourceLanguage,
        string targetLanguage, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!Supported(sourceLanguage) || !Supported(targetLanguage)) throw new SubtitleExtractionException(LanguageError);
        if (sourceLanguage == targetLanguage) return sourceSrtPath;
        if (!IsReady(sourceLanguage, targetLanguage)) throw new SubtitleExtractionException(MissingTools);
        var work = Directory.CreateTempSubdirectory("StudioControls-translation-");
        try
        {
            var document = await SubtitleDocument.ReadAsync(sourceSrtPath, token).ConfigureAwait(false);
            string inputPath = Path.Combine(work.FullName, "input.json");
            string outputPath = Path.Combine(work.FullName, "output.json");
            await File.WriteAllTextAsync(inputPath, JsonSerializer.Serialize(document.Texts), token).ConfigureAwait(false);
            await SubtitleTranscriber.RunAsync(Python, ["-I", Worker, "translate-text", Models, sourceLanguage,
                targetLanguage, inputPath, outputPath], work.FullName, TranslationError, token).ConfigureAwait(false);
            string[]? translated = JsonSerializer.Deserialize<string[]>(await File.ReadAllTextAsync(outputPath, token).ConfigureAwait(false));
            if (translated is null || translated.Length != document.Texts.Count || translated.Any(string.IsNullOrWhiteSpace))
                throw new SubtitleExtractionException(TranslationError);
            return await document.PublishAsync(sourceSrtPath, sourceLanguage, targetLanguage, translated, token).ConfigureAwait(false);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
        { throw new SubtitleExtractionException(TranslationError); }
        finally { CleanDirectory(work.FullName); }
    }

    private static void CleanDirectory(string path)
    {
        try { if (Directory.Exists(path)) Directory.Delete(path, recursive: true); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { Diagnostics.Record("translations.cleanup", error); }
    }
}
