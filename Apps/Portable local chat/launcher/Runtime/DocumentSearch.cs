using System.IO.Compression;
using System.Text.Json;
using System.Xml;

namespace PortableLocalChat;

internal sealed partial class DocumentWorker
{
    private const int SearchDirectoryLimit = 5000;
    private const int SearchFileLimit = 64;
    private const int SearchByteLimit = 64 * TextLimit;
    private const int SearchMatchLimit = 24;
    private const int SearchMatchesPerFile = 3;
    private const int SearchQueryLimit = 160;
    private const int SearchExcerptLimit = 320;
    private const FileAttributes SearchExcludedAttributes =
        FileAttributes.ReparsePoint | FileAttributes.Hidden | FileAttributes.System | FileAttributes.Device;

    private static object DescribeDocumentSearch() => new
    {
        name = "search_documents",
        description = "Find a literal word or phrase in the direct TXT, Markdown and DOCX files in the authorized folder. " +
            "Matches are case-insensitive. Cite the file name and the 1-based line or paragraph number from the result. " +
            "If next_after_name is present, call again with that value as after_name to continue.",
        inputSchema = new
        {
            type = "object",
            properties = new
            {
                query = new
                {
                    type = "string",
                    minLength = 1,
                    maxLength = SearchQueryLimit,
                    description = "Literal word or phrase to find on a line or in a Word paragraph."
                },
                after_name = new { type = "string", description = "Continuation name from the previous result." }
            },
            required = new[] { "query" }
        }
    };

    private string SearchDocuments(JsonElement args, CancellationToken token)
    {
        var query = StringValue(args, "query").Trim();
        if (query.Length == 0 || query.Length > SearchQueryLimit || query.Any(char.IsControl))
            throw new InvalidOperationException($"Enter a single-line query of 1 to {SearchQueryLimit} characters.");

        string? afterName = null;
        if (args.TryGetProperty("after_name", out var cursor) && cursor.ValueKind != JsonValueKind.Null)
        {
            afterName = StringValue(args, "after_name");
            if (!IsDocumentName(afterName, DocumentExtensions))
                throw new InvalidOperationException("Use the continuation name from the previous search result.");
        }

        var folder = new DirectoryInfo(directory);
        var entries = folder.EnumerateFiles().Take(SearchDirectoryLimit + 1).ToArray();
        if (entries.Length > SearchDirectoryLimit)
            throw new InvalidOperationException($"Search supports folders with up to {SearchDirectoryLimit} direct files.");

        var comparer = StringComparer.Ordinal;
        var files = entries
            .Where(file => IsDocumentName(file.Name, DocumentExtensions)
                && (file.Attributes & SearchExcludedAttributes) == 0
                && (afterName is null || comparer.Compare(file.Name, afterName) > 0))
            .OrderBy(file => file.Name, comparer)
            .ToArray();

        var matches = new List<DocumentSearchMatch>();
        var skippedFiles = new List<string>();
        var examined = 0;
        long bytesRemaining = SearchByteLimit;
        foreach (var file in files)
        {
            token.ThrowIfCancellationRequested();
            if (examined >= SearchFileLimit || matches.Count > SearchMatchLimit - SearchMatchesPerFile) break;
            RequireRegularDirectory(folder);
            var firstFileMatch = matches.Count;
            try
            {
                var isWord = WordExtensions.Contains(file.Extension, StringComparer.OrdinalIgnoreCase);
                using var source = isWord ? OpenWordDocument(file.Name, SearchExcludedAttributes)
                    : OpenTextDocument(file.Name, SearchExcludedAttributes);
                var sourceBytes = source.Length;
                if (sourceBytes > bytesRemaining) break;
                bytesRemaining -= sourceBytes;
                if (isWord)
                {
                    using var archive = OpenZip(source, ZipArchiveMode.Read);
                    var entry = FindWordDocumentEntry(archive);
                    if (entry.Length > SearchByteLimit - sourceBytes)
                        throw new InvalidOperationException("DOCX exceeds the search byte limit.");
                    if (entry.Length > bytesRemaining) break;
                    bytesRemaining -= entry.Length;
                    var paragraphs = FindParagraphs(ReadWordXml(entry));
                    CollectSearchMatches(file.Name, "paragraph", paragraphs.Select(paragraph => paragraph.InnerText),
                        query, matches, token);
                }
                else
                {
                    using var reader = new StreamReader(source, TextEncoding, detectEncodingFromByteOrderMarks: true);
                    CollectSearchMatches(file.Name, "line", ReadSearchLines(reader), query, matches, token);
                }
            }
            catch (Exception ex) when (ex is IOException or ArgumentException or InvalidOperationException or
                                      InvalidDataException or UnauthorizedAccessException or XmlException)
            {
                matches.RemoveRange(firstFileMatch, matches.Count - firstFileMatch);
                skippedFiles.Add(file.Name);
            }
            examined++;
        }

        return JsonSerializer.Serialize(new
        {
            query,
            files_searched = examined - skippedFiles.Count,
            skipped_files = skippedFiles,
            excerpts_per_file_limit = SearchMatchesPerFile,
            matches = matches.Select(match => new
            {
                file = match.File,
                location = match.Location,
                number = match.Number,
                excerpt = match.Excerpt
            }),
            next_after_name = examined > 0 && examined < files.Length ? files[examined - 1].Name : null
        }, JsonOptions);
    }

    private static IEnumerable<string> ReadSearchLines(StreamReader reader)
    {
        while (reader.ReadLine() is { } line) yield return line;
    }

    private static void CollectSearchMatches(string file, string location, IEnumerable<string> lines,
        string query, List<DocumentSearchMatch> matches, CancellationToken token)
    {
        var number = 0;
        var fileMatches = 0;
        foreach (var line in lines)
        {
            token.ThrowIfCancellationRequested();
            number++;
            var index = line.IndexOf(query, StringComparison.OrdinalIgnoreCase);
            if (index < 0) continue;

            var start = Math.Max(0, index - 64);
            var end = Math.Min(line.Length, start + SearchExcerptLimit);
            if (start > 0 && char.IsLowSurrogate(line[start])) start--;
            if (end < line.Length && char.IsLowSurrogate(line[end])) end++;
            var excerpt = (start > 0 ? "…" : "") + line[start..end].Trim() + (end < line.Length ? "…" : "");
            matches.Add(new DocumentSearchMatch(file, location, number, excerpt));
            if (++fileMatches == SearchMatchesPerFile) break;
        }
    }

    private sealed record DocumentSearchMatch(string File, string Location, int Number, string Excerpt);
}
