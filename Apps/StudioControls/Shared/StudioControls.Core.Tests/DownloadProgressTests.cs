using VibeKit.StudioControls.Core;

internal static class DownloadProgressTests
{
    public static async Task OllamaFiles()
    {
        const string packets = """
            {"status":"pulling manifest"}
            {"status":"pulling model","digest":"sha256:weights","total":100,"completed":40}
            {"status":"pulling model","digest":"sha256:weights","total":100,"completed":100}
            {"status":"pulling metadata","digest":"sha256:config","total":20,"completed":5}
            {"status":"pulling metadata","digest":"sha256:config","total":20,"completed":20}
            {"status":"verifying sha256 digest"}
            {"status":"success"}
            """;
        using var client = new HttpClient(new PullReply(packets)) { BaseAddress = new("http://127.0.0.1/") };
        var progress = new Capture<FileDownloadProgress>();
        var phases = new Capture<string>();
        await OllamaSubtitleTranslation.PullAsync(client, "test:1", phases, progress, CancellationToken.None);
        if (!progress.Items.Select(item => item.Percent).SequenceEqual(new double?[] { 40, 100, 25, 100 }) ||
            progress.Items.Select(item => item.Name).Distinct().Count() != 2 ||
            !phases.Items.SequenceEqual(["Verifying the Ollama model…"]))
            throw new Exception("Ollama must report independent byte progress and verification for each file.");

        if (new FileDownloadProgress("unknown", 10, null).Percent is not null)
            throw new Exception("An unknown download size must not manufacture a percentage.");

        using var interrupted = new HttpClient(new PullReply(packets[..packets.LastIndexOf('\n')]))
        { BaseAddress = new("http://127.0.0.1/") };
        try { await OllamaSubtitleTranslation.PullAsync(interrupted, "test:1", null, null, CancellationToken.None); }
        catch (EndOfStreamException) { return; }
        throw new Exception("An incomplete Ollama progress stream was accepted as success.");
    }

    private sealed class Capture<T> : IProgress<T>
    {
        public List<T> Items { get; } = [];
        public void Report(T item) => Items.Add(item);
    }

    private sealed class PullReply(string packets) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new StringContent(packets) });
    }
}
