namespace VibeKit.StudioControls.Windows;

internal static class ClosedRecording
{
    internal const string Unavailable = "Finish saving the recording and close any program writing to the file, then try again.";

    internal static FileStream Open(string path)
    {
        try
        {
            // Windows rejects this share mode if OBS still owns a writable handle, even while paused.
            return new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            throw new SubtitleExtractionException(Unavailable);
        }
    }
}
