using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace PortableLocalChat;

// Private MCP worker over stdin and stdout. Only the launcher supplies its
// folder argument. File names supplied by tools address direct files inside it.
internal sealed partial class DocumentWorker(string directory)
{
    private const int TextLimit = 1024 * 1024;
    private const int RequestLimit = 8 * TextLimit;
    private static readonly UTF8Encoding TextEncoding = new(false, true);
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        MaxDepth = 20
    };
    private static readonly string[] TextExtensions = [".txt", ".md"];
    private static readonly string[] WordExtensions = [".docx"];
    private static readonly string[] DocumentExtensions = [".txt", ".md", ".docx"];

    private static readonly object[] ToolSchemas =
    [
        Describe("list_documents", "List direct TXT, Markdown and DOCX files in the authorized folder."),
        DescribeDocumentSearch(),
        Describe("read_document", "Read a TXT or Markdown file from the authorized folder.", ("name", "string")),
        Describe("create_document_copy", "Save the complete revised text to a new file in the authorized folder. Never overwrites a file.",
            ("source_name", "string"), ("new_name", "string"), ("content", "string")),
        Describe("list_docx_paragraphs", "List Word DOCX paragraph indexes and whether each is supported for replacement.",
            ("name", "string")),
        Describe("create_docx_copy", "Create a new DOCX copy with one supported paragraph replaced by index. Never overwrites an existing file.",
            ("source_name", "string"), ("new_name", "string"), ("paragraph_index", "integer"), ("replacement_text", "string"))
    ];

    public static async Task<int> RunAsync(string folder, CancellationToken token)
    {
        try
        {
            if (!Path.IsPathFullyQualified(folder))
                throw new InvalidOperationException("The document worker needs an absolute folder path.");
            var root = new DirectoryInfo(folder);
            RequireRegularDirectory(root);
            using var reader = new StreamReader(Console.OpenStandardInput(), TextEncoding, detectEncodingFromByteOrderMarks: false);
            using var writer = new StreamWriter(Console.OpenStandardOutput(), TextEncoding);
            var worker = new DocumentWorker(root.FullName);
            while (await reader.ReadLineAsync(token) is { } line)
            {
                var reply = worker.Dispatch(line, token);
                if (reply is null) continue;
                await writer.WriteLineAsync(JsonSerializer.Serialize(reply, JsonOptions).AsMemory(), token);
                await writer.FlushAsync(token);
            }
            return 0;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { return 0; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or DecoderFallbackException)
        {
            await Console.Error.WriteLineAsync(ex.Message);
            return 1;
        }
    }

    private object? Dispatch(string line, CancellationToken token)
    {
        JsonElement? id = null;
        try
        {
            if (line.Length > RequestLimit) throw new InvalidOperationException("Request exceeds the document worker limit.");
            using var json = JsonDocument.Parse(line, new JsonDocumentOptions { MaxDepth = 20 });
            var request = json.RootElement;
            if (request.ValueKind != JsonValueKind.Object) throw new InvalidOperationException("Expected an MCP request object.");
            if (!request.TryGetProperty("id", out var requestId)) return null;
            id = requestId.Clone();
            request.TryGetProperty("params", out var parameters);
            var method = StringValue(request, "method");
            object result = method switch
            {
                "initialize" => new
                {
                    protocolVersion = "2024-11-05",
                    capabilities = new { tools = new Dictionary<string, object>() },
                    serverInfo = new { name = "portable-document-tools", version = "0.1.0" }
                },
                "ping" => new Dictionary<string, object>(),
                "tools/list" => new { tools = ToolSchemas },
                "tools/call" => InvokeTool(parameters, token),
                _ => throw new InvalidOperationException("Unknown method.")
            };
            return new { jsonrpc = "2.0", id, result };
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or InvalidOperationException or JsonException)
        {
            return new { jsonrpc = "2.0", id, error = new { code = -32603, message = ex.Message } };
        }
    }

    private object InvokeTool(JsonElement parameters, CancellationToken token)
    {
        try
        {
            RequireRegularDirectory(new DirectoryInfo(directory));
            parameters.TryGetProperty("arguments", out var args);
            var text = StringValue(parameters, "name") switch
            {
                "list_documents" => ListDocuments(),
                "search_documents" => SearchDocuments(args, token),
                "read_document" => ReadText(StringValue(args, "name")),
                "create_document_copy" => CreateTextCopy(
                    StringValue(args, "source_name"), StringValue(args, "new_name"), StringValue(args, "content")),
                "list_docx_paragraphs" => ListWordParagraphs(StringValue(args, "name")),
                "create_docx_copy" => CreateWordCopy(StringValue(args, "source_name"), StringValue(args, "new_name"),
                    ParagraphIndex(args), StringValue(args, "replacement_text")),
                _ => throw new InvalidOperationException("Unknown tool.")
            };
            return TextResult(text, false);
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or InvalidOperationException or InvalidDataException
                                or UnauthorizedAccessException or System.Xml.XmlException)
        {
            return TextResult(ex.Message, true);
        }
    }

    private string ListDocuments()
    {
        var files = new DirectoryInfo(directory).EnumerateFiles()
            .Where(file =>
                (file.Attributes & (FileAttributes.ReparsePoint | FileAttributes.Hidden | FileAttributes.System)) == 0
                && IsDocumentName(file.Name, DocumentExtensions))
            .Select(file => file.Name)
            .Order(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        return JsonSerializer.Serialize(files, JsonOptions);
    }

    private string ReadText(string name)
    {
        using var stream = OpenTextDocument(name);
        using var reader = new StreamReader(stream, TextEncoding, detectEncodingFromByteOrderMarks: true);
        return reader.ReadToEnd();
    }

    private FileStream OpenTextDocument(string name, FileAttributes additionalExcludedAttributes = 0) =>
        OpenRegularDocument(ResolveDocument(name, TextExtensions), TextLimit, "The file exceeds the 1 MiB limit.",
            additionalExcludedAttributes);

    private string CreateTextCopy(string source, string target, string content)
    {
        _ = ReadText(source);
        var destination = ResolveDocument(target, TextExtensions);
        var bytes = TextEncoding.GetBytes(content);
        if (bytes.Length > TextLimit) throw new InvalidOperationException("The output exceeds the 1 MiB limit.");
        using (var staged = CreateStagedDocument())
        {
            staged.Stream.Write(bytes);
            staged.Commit(destination);
        }
        return $"Created {target}. The original was preserved.";
    }

    private string ResolveDocument(string name, string[] extensions)
    {
        if (!IsDocumentName(name, extensions))
        {
            var types = ReferenceEquals(extensions, WordExtensions) ? ".docx" : ".txt or .md";
            throw new InvalidOperationException($"Use a direct {types} file name without path separators.");
        }
        return Path.Combine(directory, name);
    }

    private static bool IsDocumentName(string name, string[] extensions) =>
        !string.IsNullOrWhiteSpace(name) && name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0
        && !name.Contains('/') && !name.Contains('\\') && !name.Contains(':')
        && !name.EndsWith(' ') && !name.EndsWith('.') && !DeviceName().IsMatch(name)
        && extensions.Contains(Path.GetExtension(name), StringComparer.OrdinalIgnoreCase);

    private static FileStream OpenRegularDocument(string path, long maximumBytes, string oversizedMessage,
        FileAttributes additionalExcludedAttributes = 0)
    {
        var forbidden = FileAttributes.Directory | FileAttributes.ReparsePoint | FileAttributes.Device |
            additionalExcludedAttributes;
        if ((File.GetAttributes(path) & forbidden) != 0)
            throw new InvalidOperationException("Choose a regular document file.");
        var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        try
        {
            if ((File.GetAttributes(path) & forbidden) != 0)
                throw new InvalidOperationException("The document changed while it was opening.");
            if (stream.Length > maximumBytes) throw new InvalidOperationException(oversizedMessage);
            return stream;
        }
        catch
        {
            stream.Dispose();
            throw;
        }
    }

    private static void RequireRegularDirectory(DirectoryInfo directory)
    {
        if (!directory.Exists) throw new DirectoryNotFoundException("The authorized document folder is missing.");
        for (DirectoryInfo? ancestor = directory; ancestor is not null; ancestor = ancestor.Parent)
        {
            if ((ancestor.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new InvalidOperationException("The document folder path contains a junction or symbolic link.");
        }
    }

    private StagedDocument CreateStagedDocument() =>
        new(Path.Combine(directory, $".portable-doc-{Guid.NewGuid():N}.tmp"));

    private sealed class StagedDocument(string path) : IDisposable
    {
        public FileStream Stream { get; } = new(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
        private bool moved;

        public void Commit(string destination)
        {
            Stream.Flush(flushToDisk: true);
            Stream.Dispose();
            File.Move(path, destination, overwrite: false);
            moved = true;
        }

        public void Dispose()
        {
            Stream.Dispose();
            if (!moved) File.Delete(path);
        }
    }

    private static string StringValue(JsonElement args, string key) =>
        args.ValueKind == JsonValueKind.Object && args.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()!
            : throw new InvalidOperationException($"Expected a string for {key}.");

    private static int ParagraphIndex(JsonElement args)
    {
        if (args.ValueKind == JsonValueKind.Object && args.TryGetProperty("paragraph_index", out var index))
        {
            if (index.ValueKind == JsonValueKind.Number && index.TryGetInt32(out var value)) return value;
            if (index.ValueKind == JsonValueKind.String &&
                int.TryParse(index.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out value)) return value;
        }
        throw new InvalidOperationException("Paragraph index must be an integer.");
    }

    private static object TextResult(string text, bool isError) =>
        new { content = new[] { new { type = "text", text } }, isError };

    private static object Describe(string name, string description, params (string Name, string Type)[] fields) =>
        new
        {
            name, description,
            inputSchema = new
            {
                type = "object",
                properties = fields.ToDictionary(field => field.Name, field => new { type = field.Type }),
                required = fields.Select(field => field.Name).ToArray()
            }
        };

    [GeneratedRegex(@"\A(?:con|prn|aux|nul|conin\$|conout\$|com[1-9¹²³]|lpt[1-9¹²³])\s*(?:\.|\z)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex DeviceName();
}
