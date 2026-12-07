using System.Text;
using System.Text.RegularExpressions;

namespace VibeKit.StudioControls.Core;

public sealed class SubtitleDocument
{
    private sealed record Cue(string Id, string Timing, string Text);
    private readonly Cue[] cues;
    public IReadOnlyList<string> Texts { get; }

    private SubtitleDocument(Cue[] items)
    {
        cues = items;
        Texts = Array.AsReadOnly(items.Select(c => c.Text).ToArray());
    }

    public static async Task<SubtitleDocument> ReadAsync(string path, CancellationToken token)
    {
        if (new FileInfo(path).Length > 16 * 1024 * 1024) throw new InvalidDataException("Subtitle file is too large.");
        string text = (await File.ReadAllTextAsync(path, token).ConfigureAwait(false)).ReplaceLineEndings("\n").Trim();
        const string time = @"\d{2,}:\d{2}:\d{2}[,.]\d{3}";
        var cues = new List<Cue>();
        foreach (string block in Regex.Split(text, @"\n[ \t]*\n(?:[ \t]*\n)*"))
        {
            string[] lines = block.Split('\n', 3);
            if (lines.Length != 3 || !Regex.IsMatch(lines[0], @"^\d+$") ||
                !Regex.IsMatch(lines[1], "^" + time + @"\s+-->\s+" + time + @"(?:\s.*)?$") || string.IsNullOrWhiteSpace(lines[2]))
                throw new InvalidDataException("The file contains an invalid SRT cue.");
            cues.Add(new(lines[0], lines[1], lines[2]));
        }
        return new(cues.ToArray());
    }

    public async Task<string> PublishAsync(string sourceSrt, string sourceLanguage, string targetLanguage,
        IReadOnlyList<string> translations, CancellationToken token)
    {
        if (translations.Count != cues.Length || !Regex.IsMatch(targetLanguage, @"\A[a-z]{2,3}\z") ||
            !Regex.IsMatch(sourceLanguage, @"\A[a-z]{2,3}\z") || sourceLanguage == targetLanguage)
            throw new InvalidDataException("The translated subtitles do not match the original.");
        string folder = Path.GetDirectoryName(Path.GetFullPath(sourceSrt))!;
        string stem = Regex.Replace(Path.GetFileNameWithoutExtension(sourceSrt), @"\." + sourceLanguage + @"( \(\d+\))?$", "$1");
        string pending = Path.Combine(folder, $".studio-subtitles-{Guid.NewGuid():N}.tmp");
        try
        {
            await using (var file = new FileStream(pending, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            await using (var writer = new StreamWriter(file, new UTF8Encoding(false)))
            {
                for (int i = 0; i < cues.Length; i++)
                {
                    token.ThrowIfCancellationRequested();
                    string value = translations[i].ReplaceLineEndings("\n").Trim();
                    if (value.Length == 0 || value.Contains("-->", StringComparison.Ordinal) || Regex.IsMatch(value, @"\n[ \t]*\n"))
                        throw new InvalidDataException("The translator returned an invalid subtitle cue.");
                    await writer.WriteLineAsync($"{cues[i].Id}\n{cues[i].Timing}\n{value}\n").ConfigureAwait(false);
                }
            }
            for (int version = 1; ; version++)
            {
                token.ThrowIfCancellationRequested();
                string suffix = version == 1 ? "" : $" ({version})";
                string path = Path.Combine(folder, $"{stem}.{targetLanguage}{suffix}.srt");
                try { File.Move(pending, path); return path; }
                catch (IOException) when (File.Exists(path)) { }
            }
        }
        finally { if (File.Exists(pending)) File.Delete(pending); }
    }
}
