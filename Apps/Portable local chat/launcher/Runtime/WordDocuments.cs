using System.IO.Compression;
using System.Text.Json;
using System.Xml;

namespace PortableLocalChat;

internal sealed partial class DocumentWorker
{
    private const string WordNamespace = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
    private const string XmlNamespace = "http://www.w3.org/XML/1998/namespace";
    private const string WordDocumentEntry = "word/document.xml";
    private const int WordFileLimit = 32 * 1024 * 1024;
    private const int MainDocumentLimit = 16 * 1024 * 1024;
    private const int ExpandedArchiveLimit = 128 * 1024 * 1024;

    private string ListWordParagraphs(string name)
    {
        using var source = OpenWordDocument(name);
        using var archive = OpenZip(source, ZipArchiveMode.Read);
        var (_, document) = ReadWordArchive(archive);
        var paragraphs = FindParagraphs(document).Select((paragraph, index) => new
        {
            index,
            text = paragraph.InnerText,
            editable = GetSimpleText(paragraph) is not null
        });
        return JsonSerializer.Serialize(paragraphs, JsonOptions);
    }

    private string CreateWordCopy(string original, string target, int index, string text)
    {
        if (TextEncoding.GetByteCount(text) > TextLimit)
            throw new InvalidOperationException("Replacement text exceeds 1 MiB.");
        if (text.Any(character => character < ' ' || character == '\u007f'))
            throw new InvalidOperationException("Replacement text cannot contain line breaks, tabs, or control characters.");
        XmlConvert.VerifyXmlChars(text);

        var destination = ResolveDocument(target, WordExtensions);
        using var source = OpenWordDocument(original);
        using var staged = CreateStagedDocument();
        source.CopyTo(staged.Stream);
        staged.Stream.Position = 0;
        using (var archive = OpenZip(staged.Stream, ZipArchiveMode.Update))
        {
            var (entry, document) = ReadWordArchive(archive);
            var paragraphs = FindParagraphs(document);
            if (index < 0 || index >= paragraphs.Count)
                throw new InvalidOperationException("Paragraph index is out of range.");
            var textNode = GetSimpleText(paragraphs[index])
                ?? throw new InvalidOperationException("This paragraph contains formatting or structures that cannot be safely edited.");
            textNode.InnerText = text;
            var preserve = document.CreateAttribute("xml", "space", XmlNamespace);
            preserve.Value = "preserve";
            textNode.SetAttributeNode(preserve);
            entry.Delete();
            var replacement = archive.CreateEntry(WordDocumentEntry, CompressionLevel.Optimal);
            using var output = replacement.Open();
            document.Save(output);
        }
        staged.Commit(destination);
        return $"Created {target}. The original was preserved.";
    }

    private FileStream OpenWordDocument(string name, FileAttributes additionalExcludedAttributes = 0) =>
        OpenRegularDocument(ResolveDocument(name, WordExtensions), WordFileLimit, "DOCX exceeds the 32 MiB limit.",
            additionalExcludedAttributes);

    private static ZipArchive OpenZip(Stream stream, ZipArchiveMode mode)
    {
        try { return new ZipArchive(stream, mode, leaveOpen: true); }
        catch (InvalidDataException ex)
        {
            throw new InvalidOperationException("Cannot open DOCX archive. The file may be encrypted or invalid.", ex);
        }
    }

    private static (ZipArchiveEntry Entry, XmlDocument Document) ReadWordArchive(ZipArchive archive)
    {
        var entry = FindWordDocumentEntry(archive);
        return (entry, ReadWordXml(entry));
    }

    private static ZipArchiveEntry FindWordDocumentEntry(ZipArchive archive)
    {
        if (archive.Entries.Count > 5000)
            throw new InvalidOperationException("DOCX has too many archive entries.");
        long expanded = 0;
        ZipArchiveEntry? mainEntry = null;
        foreach (var entry in archive.Entries)
        {
            if (entry.Length > ExpandedArchiveLimit - expanded)
                throw new InvalidOperationException("DOCX expanded size exceeds 128 MiB.");
            expanded += entry.Length;
            if (entry.FullName.StartsWith("_xmlsignatures/", StringComparison.OrdinalIgnoreCase) ||
                entry.FullName.Equals("EncryptionInfo", StringComparison.OrdinalIgnoreCase) ||
                entry.FullName.Equals("EncryptedPackage", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Signed or encrypted documents are not supported.");
            if (!entry.FullName.Equals(WordDocumentEntry, StringComparison.OrdinalIgnoreCase)) continue;
            if (mainEntry is not null || entry.Length > MainDocumentLimit)
                throw new InvalidOperationException("DOCX main document is duplicated or too large.");
            mainEntry = entry;
        }
        if (mainEntry is null) throw new InvalidOperationException("DOCX main document is missing.");
        return mainEntry;
    }

    private static XmlDocument ReadWordXml(ZipArchiveEntry mainEntry)
    {
        var document = new XmlDocument { PreserveWhitespace = true, XmlResolver = null };
        var settings = new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            MaxCharactersInDocument = MainDocumentLimit
        };
        try
        {
            using var stream = mainEntry.Open();
            using var reader = XmlReader.Create(stream, settings);
            document.Load(reader);
        }
        catch (Exception ex) when (ex is InvalidDataException or XmlException)
        {
            throw new InvalidOperationException("Cannot read DOCX main document. The file may be encrypted or invalid.", ex);
        }
        if (document.DocumentElement is not { LocalName: "document", NamespaceURI: WordNamespace })
            throw new InvalidOperationException("This DOCX uses an unsupported Word XML namespace.");
        return document;
    }

    private static List<XmlElement> FindParagraphs(XmlDocument document)
    {
        var namespaces = new XmlNamespaceManager(document.NameTable);
        namespaces.AddNamespace("w", WordNamespace);
        var nodes = document.SelectNodes("/w:document/w:body//w:p", namespaces)!;
        if (nodes.Count > 2000)
            throw new InvalidOperationException("DOCX has more than 2000 paragraphs.");
        return nodes.OfType<XmlElement>().ToList();
    }

    private static XmlElement? GetSimpleText(XmlElement paragraph)
    {
        var children = paragraph.ChildNodes.OfType<XmlElement>().ToArray();
        if (children.Any(node => node.NamespaceURI != WordNamespace || node.LocalName is not ("pPr" or "r")))
            return null;
        var runs = children.Where(node => node.LocalName == "r").ToArray();
        if (runs.Length != 1) return null;
        var run = runs[0].ChildNodes.OfType<XmlElement>().ToArray();
        if (run.Any(node => node.NamespaceURI != WordNamespace || node.LocalName is not ("rPr" or "t")))
            return null;
        var text = run.Where(node => node.LocalName == "t").ToArray();
        if (text.Length != 1 || text[0].ChildNodes.OfType<XmlElement>().Any()) return null;
        return text[0];
    }
}
