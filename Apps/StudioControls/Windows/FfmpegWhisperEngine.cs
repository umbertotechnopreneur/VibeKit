namespace VibeKit.StudioControls.Windows;

internal static class FfmpegWhisperEngine
{
    internal const string FilterError = "Check that FFmpeg includes the Whisper filter, the recording contains the selected audio track and the model can be opened.";

    internal static async Task<string> ExtractAsync(string ffmpeg, string model, string media, string language,
        string format, string temporaryDirectory, int audioTrack, CancellationToken token)
    {
        // FFmpeg reads the model option from a file. User paths never become filtergraph syntax.
        await File.WriteAllTextAsync(Path.Combine(temporaryDirectory, "model-path.txt"), model, token).ConfigureAwait(false);
        const string srt = "recognition.srt";
        string filter = $"aresample=async=1:first_pts=0,whisper=/model=model-path.txt:language={language}" +
            $":queue=10:use_gpu=0:format=srt:destination={srt}";
        await SubtitleTranscriber.RunAsync(ffmpeg, ["-nostdin", "-v", "error", "-protocol_whitelist", "file",
            "-i", media, "-map", $"0:a:{audioTrack - 1}", "-af", filter, "-f", "null", "-"],
            temporaryDirectory, FilterError, token).ConfigureAwait(false);

        string result = Path.Combine(temporaryDirectory, srt);
        if (!File.Exists(result) || new FileInfo(result).Length == 0)
            return result;

        // Some filter versions number the first SRT cue zero. The muxer normalizes SRT and WebVTT.
        string output = "transcript." + format;
        string codec = format == "vtt" ? "webvtt" : "srt";
        await SubtitleTranscriber.RunAsync(ffmpeg, ["-nostdin", "-v", "error", "-f", "srt", "-i", srt,
            "-c:s", codec, output], temporaryDirectory, SubtitleTranscriber.RecognitionError, token).ConfigureAwait(false);
        return Path.Combine(temporaryDirectory, output);
    }
}
