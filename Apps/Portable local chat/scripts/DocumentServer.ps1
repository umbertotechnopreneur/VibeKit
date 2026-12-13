# Local MCP server for user-selected text documents. No dependencies are installed.
[CmdletBinding()]
param([Parameter(Mandatory)][string]$Directory)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
[Console]::InputEncoding = [Text.UTF8Encoding]::new($false)
[Console]::OutputEncoding = [Text.UTF8Encoding]::new($false)
Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.IO.Compression.FileSystem
$directoryItem = Get-Item -LiteralPath $Directory -ErrorAction Stop
if (-not $directoryItem.PSIsContainer) { throw 'Document folder is not a directory.' }
$directoryPath = $directoryItem.FullName
$ancestor = $directoryItem
while ($null -ne $ancestor) {
    if (($ancestor.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) { throw 'Document folder cannot contain a junction or symbolic link in its path.' }
    $ancestor = $ancestor.Parent
}

function Get-DocumentPath([string]$Name) {
    if ([string]::IsNullOrWhiteSpace($Name) -or $Name -match '[\x00-\x1f<>:"/\\|?*]' -or
        $Name -match '[ .]$' -or $Name -notmatch '(?i)\.(txt|md)$' -or
        $Name -match '^(?i:con|prn|aux|nul|com[1-9]|lpt[1-9])(\.|$)') {
        throw 'Use a direct .txt or .md file name without path separators.'
    }
    return [IO.Path]::Combine($directoryPath, $Name)
}

function Read-Document([string]$Name) {
    $path = Get-DocumentPath $Name
    $item = Get-Item -LiteralPath $path -ErrorAction Stop
    if ($item.PSIsContainer -or ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) { throw 'The document must be a regular file, not a link.' }
    $stream = [IO.FileStream]::new($path, [IO.FileMode]::Open, [IO.FileAccess]::Read, [IO.FileShare]::Read)
    try {
        if ($stream.Length -gt 1MB) { throw 'The file exceeds the 1 MiB limit.' }
        $reader = [IO.StreamReader]::new($stream, [Text.UTF8Encoding]::new($false, $true), $true)
        try { return $reader.ReadToEnd() } finally { $reader.Dispose() }
    }
    finally { $stream.Dispose() }
}

function New-ToolResult([string]$Value, [bool]$IsError = $false) {
    return @{ content = @(@{ type = 'text'; text = $Value }); isError = $IsError }
}

function Get-DocxPath([string]$Name) {
    if ([string]::IsNullOrWhiteSpace($Name) -or $Name -match '[\x00-\x1f<>:"/\\|?*]' -or
        $Name -match '[ .]$' -or $Name -notmatch '(?i)\.docx$' -or
        $Name -match '^(?i:con|prn|aux|nul|com[1-9]|lpt[1-9])(\.|$)') {
        throw 'Use a direct .docx file name without path separators.'
    }
    return [IO.Path]::Combine($directoryPath, $Name)
}

function Open-DocxText($Archive) {
    $entries = @($Archive.Entries)
    if ($entries.Count -gt 5000) { throw 'DOCX has too many archive entries.' }
    $expandedBytes = [long]0
    foreach ($entry in $entries) {
        $expandedBytes += $entry.Length
        if ($expandedBytes -gt 128MB) { throw 'DOCX expanded size exceeds 128 MiB.' }
    }
    if (@($entries | Where-Object { $_.FullName -match '(?i)^(_xmlsignatures/|EncryptionInfo$|EncryptedPackage$)' }).Count -gt 0) {
        throw 'Signed or encrypted documents are not supported.'
    }
    $matches = @($entries | Where-Object { $_.FullName -eq 'word/document.xml' })
    if ($matches.Count -ne 1 -or $matches[0].Length -gt 16MB) { throw 'DOCX main document is missing, duplicated, or too large.' }
    $readerSettings = [Xml.XmlReaderSettings]::new()
    $readerSettings.DtdProcessing = [Xml.DtdProcessing]::Prohibit
    $readerSettings.XmlResolver = $null
    $readerSettings.MaxCharactersInDocument = 16MB
    $document = [Xml.XmlDocument]::new()
    $document.PreserveWhitespace = $true
    $document.XmlResolver = $null
    $entryStream = $matches[0].Open()
    try {
        $xmlReader = [Xml.XmlReader]::Create($entryStream, $readerSettings)
        try { $document.Load($xmlReader) } finally { $xmlReader.Dispose() }
    }
    catch { throw 'Cannot read DOCX main document. The file may be encrypted or invalid.' }
    finally { $entryStream.Dispose() }
    if ($document.DocumentElement.NamespaceURI -ne 'http://schemas.openxmlformats.org/wordprocessingml/2006/main') {
        throw 'This DOCX uses an unsupported Word XML namespace.'
    }
    return $document
}

function Get-DocxParagraphs($Document) {
    $ns = [Xml.XmlNamespaceManager]::new($Document.NameTable)
    $ns.AddNamespace('w', 'http://schemas.openxmlformats.org/wordprocessingml/2006/main')
    $paragraphs = @($Document.SelectNodes('//w:body//w:p', $ns))
    if ($paragraphs.Count -gt 2000) { throw 'DOCX has more than 2000 paragraphs.' }
    return ,$paragraphs
}

function Get-SimpleDocxTextNode($Paragraph) {
    $wordNamespace = 'http://schemas.openxmlformats.org/wordprocessingml/2006/main'
    $elements = @($Paragraph.ChildNodes | Where-Object { $_.NodeType -eq [Xml.XmlNodeType]::Element })
    $runs = @($elements | Where-Object { $_.NamespaceURI -eq $wordNamespace -and $_.LocalName -eq 'r' })
    if ($runs.Count -ne 1 -or @($elements | Where-Object { $_.NamespaceURI -ne $wordNamespace -or $_.LocalName -notin @('pPr','r') }).Count -gt 0) { return $null }
    $runElements = @($runs[0].ChildNodes | Where-Object { $_.NodeType -eq [Xml.XmlNodeType]::Element })
    $texts = @($runElements | Where-Object { $_.NamespaceURI -eq $wordNamespace -and $_.LocalName -eq 't' })
    if ($texts.Count -ne 1 -or @($runElements | Where-Object { $_.NamespaceURI -ne $wordNamespace -or $_.LocalName -notin @('rPr','t') }).Count -gt 0) { return $null }
    return $texts[0]
}

function Open-DocxReadStream([string]$Name) {
    $path = Get-DocxPath $Name
    $item = Get-Item -LiteralPath $path -ErrorAction Stop
    if ($item.PSIsContainer -or ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) { throw 'The document must be a regular file, not a link.' }
    $stream = [IO.FileStream]::new($path, [IO.FileMode]::Open, [IO.FileAccess]::Read, [IO.FileShare]::Read)
    if ($stream.Length -gt 32MB) { $stream.Dispose(); throw 'DOCX exceeds the 32 MiB limit.' }
    return $stream
}

function Get-DocxListing([string]$Name) {
    $stream = Open-DocxReadStream $Name
    try {
        try { $archive = [IO.Compression.ZipArchive]::new($stream, [IO.Compression.ZipArchiveMode]::Read, $true) }
        catch { throw 'Cannot open DOCX archive. The file may be encrypted or invalid.' }
        try {
            $document = Open-DocxText $archive
            $paragraphs = Get-DocxParagraphs $document
            $items = @()
            for ($i = 0; $i -lt $paragraphs.Count; $i++) {
                $textNode = Get-SimpleDocxTextNode $paragraphs[$i]
                $items += @{ index = $i; text = $paragraphs[$i].InnerText; editable = ($null -ne $textNode) }
            }
            return (ConvertTo-Json -InputObject $items -Depth 5 -Compress)
        }
        finally { $archive.Dispose() }
    }
    finally { $stream.Dispose() }
}

function New-DocxCopy([string]$Source, [string]$Target, [int]$Index, [string]$Text) {
    if ([Text.Encoding]::UTF8.GetByteCount($Text) -gt 1MB) { throw 'Replacement text exceeds 1 MiB.' }
    if ($Text -match '[\x00-\x1f\x7f]') { throw 'Replacement text cannot contain line breaks, tabs, or control characters.' }
    $targetPath = Get-DocxPath $Target
    $sourceStream = Open-DocxReadStream $Source
    $tempPath = Join-Path $directoryPath ('.portable-doc-' + [guid]::NewGuid().ToString('N') + '.tmp')
    $tempCreated = $false
    try {
        $tempStream = [IO.FileStream]::new($tempPath, [IO.FileMode]::CreateNew, [IO.FileAccess]::ReadWrite, [IO.FileShare]::None)
        $tempCreated = $true
        try {
            $sourceStream.CopyTo($tempStream)
            $tempStream.Position = 0
            try { $archive = [IO.Compression.ZipArchive]::new($tempStream, [IO.Compression.ZipArchiveMode]::Update, $true) }
            catch { throw 'Cannot open DOCX archive. The file may be encrypted or invalid.' }
            try {
                $document = Open-DocxText $archive
                $paragraphs = Get-DocxParagraphs $document
                if ($Index -lt 0 -or $Index -ge $paragraphs.Count) { throw 'Paragraph index is out of range.' }
                $textNode = Get-SimpleDocxTextNode $paragraphs[$Index]
                if ($null -eq $textNode) { throw 'This paragraph contains formatting or structures that cannot be safely edited.' }
                $textNode.InnerText = $Text
                $null = $textNode.SetAttribute('space', 'http://www.w3.org/XML/1998/namespace', 'preserve')
                $oldEntry = $archive.GetEntry('word/document.xml')
                $oldEntry.Delete()
                $newEntry = $archive.CreateEntry('word/document.xml', [IO.Compression.CompressionLevel]::Optimal)
                $entryStream = $newEntry.Open()
                try { $document.Save($entryStream) } finally { $entryStream.Dispose() }
            }
            finally { $archive.Dispose() }
        }
        finally { $tempStream.Dispose() }
        [IO.File]::Move($tempPath, $targetPath)
        $tempCreated = $false
        return ('Created ' + $Target + '. The original was preserved.')
    }
    finally {
        $sourceStream.Dispose()
        if ($tempCreated -and [IO.File]::Exists($tempPath)) { [IO.File]::Delete($tempPath) }
    }
}

function Invoke-DocumentTool($params) {
    $name = [string]$params.name
    $arguments = $params.arguments
    switch ($name) {
        'list_documents' {
            $files = @(Get-ChildItem -LiteralPath $directoryPath -File | Where-Object {
                $_.Extension -in @('.txt', '.md', '.docx') -and ($_.Attributes -band [IO.FileAttributes]::ReparsePoint) -eq 0
            } | Select-Object -ExpandProperty Name)
            return New-ToolResult (ConvertTo-Json -InputObject $files -Compress)
        }
        'read_document' { return New-ToolResult (Read-Document ([string]$arguments.name)) }
        'create_document_copy' {
            $source = [string]$arguments.source_name
            $target = [string]$arguments.new_name
            $content = [string]$arguments.content
            $null = Read-Document $source
            $targetPath = Get-DocumentPath $target
            $bytes = [Text.UTF8Encoding]::new($false).GetBytes($content)
            if ($bytes.Length -gt 1MB) { throw 'The output exceeds the 1 MiB limit.' }
            $stream = [IO.FileStream]::new($targetPath, [IO.FileMode]::CreateNew, [IO.FileAccess]::Write, [IO.FileShare]::None)
            try { $stream.Write($bytes, 0, $bytes.Length) } finally { $stream.Dispose() }
            return New-ToolResult ('Created ' + $target + '. The original was preserved.')
        }
        'list_docx_paragraphs' { return New-ToolResult (Get-DocxListing ([string]$arguments.name)) }
        'create_docx_copy' {
            $index = 0
            if (-not [int]::TryParse([string]$arguments.paragraph_index, [ref]$index)) { throw 'Paragraph index must be an integer.' }
            return New-ToolResult (New-DocxCopy ([string]$arguments.source_name) ([string]$arguments.new_name) $index ([string]$arguments.replacement_text))
        }
        default { throw 'Unknown tool.' }
    }
}

$schemas = @(
    @{ name='list_documents'; description='List direct TXT, Markdown and DOCX files in the authorized folder.'; inputSchema=@{ type='object'; properties=@{} } },
    @{ name='read_document'; description='Read a TXT or Markdown file from the authorized folder.'; inputSchema=@{ type='object'; properties=@{ name=@{ type='string' } }; required=@('name') } },
    @{ name='create_document_copy'; description='Save the complete revised text to a new file in the authorized folder. Never overwrites a file.'; inputSchema=@{ type='object'; properties=@{ source_name=@{ type='string' }; new_name=@{ type='string' }; content=@{ type='string' } }; required=@('source_name','new_name','content') } },
    @{ name='list_docx_paragraphs'; description='List Word DOCX paragraph indexes and whether each is supported for replacement.'; inputSchema=@{ type='object'; properties=@{ name=@{ type='string' } }; required=@('name') } },
    @{ name='create_docx_copy'; description='Create a new DOCX copy with one supported paragraph replaced by index. Never overwrites an existing file.'; inputSchema=@{ type='object'; properties=@{ source_name=@{ type='string' }; new_name=@{ type='string' }; paragraph_index=@{ type='integer' }; replacement_text=@{ type='string' } }; required=@('source_name','new_name','paragraph_index','replacement_text') } }
)

while ($null -ne ($line = [Console]::In.ReadLine())) {
    $request = $null
    try {
        $request = $line | ConvertFrom-Json
        if ($null -eq $request.PSObject.Properties['id']) { continue }
        $id = $request.id
        $result = switch ([string]$request.method) {
            'initialize' { @{ protocolVersion = '2024-11-05'; capabilities = @{ tools = @{} }; serverInfo = @{ name='portable-document-tools'; version='0.1.0' } } }
            'ping' { @{} }
            'tools/list' { @{ tools = $schemas } }
            'tools/call' {
                try { Invoke-DocumentTool $request.params }
                catch { New-ToolResult $_.Exception.Message $true }
            }
            default { throw 'Unknown method.' }
        }
        $response = @{ jsonrpc='2.0'; id=$id; result=$result }
    }
    catch {
        $id = $null
        if ($null -ne $request -and $null -ne $request.PSObject.Properties['id']) { $id = $request.id }
        $response = @{ jsonrpc='2.0'; id=$id; error=@{ code=-32603; message=$_.Exception.Message } }
    }
    [Console]::Out.WriteLine(($response | ConvertTo-Json -Depth 20 -Compress))
    [Console]::Out.Flush()
}
