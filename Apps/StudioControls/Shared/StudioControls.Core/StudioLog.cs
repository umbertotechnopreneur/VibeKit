using Serilog;
using Serilog.Core;
using Serilog.Events;

namespace VibeKit.StudioControls.Core;

/// <summary>Local structured diagnostics. Callers pass fixed operation names and typed metadata only.</summary>
public static class StudioLog
{
    private static readonly object Gate = new();
    private static string? path;
    private static Logger? logger;

    public static void Open(string file)
    {
        lock (Gate)
        {
            if (path == file) return;
            logger?.Dispose();
            logger = null;
            path = file;
            try
            {
                logger = new LoggerConfiguration().MinimumLevel.Information()
                    .WriteTo.File(file, fileSizeLimitBytes: 1024 * 1024, rollOnFileSizeLimit: true,
                        retainedFileCountLimit: 4, shared: true,
                        outputTemplate: "{Timestamp:O} [{Level:u3}] {Message:lj} {Properties:j}\n")
                    .CreateLogger();
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
    }

    public static void Event(string source, string operation, string outcome = "completed", Exception? error = null,
        double? elapsedMs = null, bool debug = false)
    {
        string? cause = error?.InnerException?.GetType().FullName;
        Write(debug ? LogEventLevel.Debug : error is null ? LogEventLevel.Information : LogEventLevel.Warning,
            source, operation, outcome, error?.GetType().Name, cause, elapsedMs,
            (error as ObsRequestException)?.Code, (error as ObsConnectionException)?.RequestSent);
    }

    public static void Native(string level, string source, string operation, string? errorType, double? elapsedMs)
    {
        var severity = level switch
        {
            "debug" => LogEventLevel.Debug, "warning" => LogEventLevel.Warning,
            "error" => LogEventLevel.Error, "fatal" => LogEventLevel.Fatal, _ => LogEventLevel.Information
        };
        Write(severity, source, operation, "event", errorType, null, elapsedMs, null, null);
    }

    private static void Write(LogEventLevel level, string source, string operation, string outcome,
        string? errorType, string? cause, double? elapsedMs, int? code, bool? requestSent)
    {
        lock (Gate)
        {
            if (logger is not { } log || !log.IsEnabled(level)) return;
            log.ForContext("ErrorType", errorType).ForContext("CauseType", cause)
                .ForContext("ElapsedMs", elapsedMs).ForContext("ObsCode", code).ForContext("RequestSent", requestSent)
                .Write(level, "{Source} {Operation} {Outcome}", source, operation, outcome);
        }
    }

    public static void Close()
    {
        lock (Gate)
        {
            logger?.Dispose();
            logger = null;
            path = null;
        }
    }
}
