# File: PortableSetup.psm1 | Date: 2026-12-13 | Author: Umberto Giacobbi
# Copyright (c) 2026 UmbertoGiacobbiDotBiz. All rights reserved.
# Proprietary. No disclosure outside UmbertoGiacobbiDotBiz without an explicit agreement.

Set-StrictMode -Version Latest

# Keep the release pins with the launcher. A fresh kit has an empty downloads directory.
# Sources: downloads/cpu-runtime-source.json and downloads/sources.json from the original import.
$script:ReleaseUrl = 'https://github.com/ggml-org/llama.cpp/releases/download/b11669/'
$script:Packages = @{
    cpu = [ordered]@{
        'llama-b11669-bin-win-cpu-x64.zip' = '37b3efcf962847ca869745fd4ccf7f5e7e8dacfeff9fa3523b4ca8cdc66d632b'
    }
    cuda = [ordered]@{
        'llama-b11669-bin-win-cuda-12.4-x64.zip' = 'c2da1f73ed176ae093ac5aceb978a7b167a16113f6d74c6789eeaee2135cb8dc'
        'cudart-llama-bin-win-cuda-12.4-x64.zip' = '8c79a9b226de4b3cacfd1f83d24f962d0773be79f1e7b75c6af4ded7e32ae1d6'
    }
}
$script:VisualCppFiles = @(
    'concrt140.dll', 'msvcp140.dll', 'msvcp140_1.dll', 'msvcp140_2.dll',
    'msvcp140_atomic_wait.dll', 'msvcp140_codecvt_ids.dll', 'vccorlib140.dll',
    'vcruntime140.dll', 'vcruntime140_1.dll', 'vcruntime140_threads.dll'
)

function Assert-PortablePath {
    param([string]$Path)

    # Do not follow links to private files or redirect installation to a different tree.
    $current = [IO.Path]::GetFullPath($Path)
    while ($current) {
        if (Test-Path -LiteralPath $current) {
            $item = Get-Item -LiteralPath $current -Force -ErrorAction Stop
            if ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) {
                throw "Portable setup cannot follow a junction or symbolic link: $current"
            }
        }
        $current = [IO.Path]::GetDirectoryName($current)
    }
}

function Remove-PortableStage {
    param([string]$Parent, [string]$Stage)

    if (-not [IO.Directory]::Exists($Stage)) { return }
    $absolute = [IO.Path]::GetFullPath($Stage)
    if ([IO.Path]::GetDirectoryName($absolute) -ine [IO.Path]::GetFullPath($Parent) -or
        [IO.Path]::GetFileName($absolute) -notmatch '^\.chat-stage-[a-f0-9]{32}$') {
        throw "Refusing to delete an unexpected staging path: $absolute"
    }
    Assert-PortablePath $absolute
    Remove-Item -LiteralPath $absolute -Recurse -Force -ErrorAction Stop
}

function Copy-PortableTree {
    param([string]$Source, [string]$Target, [switch]$Web, [switch]$WebRoot)

    [void][IO.Directory]::CreateDirectory($Target)
    foreach ($item in Get-ChildItem -LiteralPath $Source -Force -ErrorAction Stop) {
        if ($item.Name -in @('desktop.ini', 'Thumbs.db')) { continue }
        if ($WebRoot) {
            # Only static UI entry points and generated assets belong in the bootstrap.
            # In particular, keep the optional repair folder and local config out.
            if ($item.PSIsContainer) {
                if ($item.Name -notin @('_app','recommended-mcp')) { continue }
            }
            elseif ($item.Name -notin @('index.html','build.json','sw.js','manifest.webmanifest','repair-worker.js','ocr-worker.js') -and
                $item.Name -notmatch '^(workbox-[\w-]+\.js|favicon(-dark)?\.(ico|svg)|(pwa|apple-(splash|touch-icon)|maskable-icon)-[\w-]+\.png)$') {
                continue
            }
        }
        if ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) {
            throw "Cannot export a linked item: $($item.FullName)"
        }
        $path = Join-Path $Target $item.Name
        if ($item.PSIsContainer) {
            Copy-PortableTree -Source $item.FullName -Target $path -Web:$Web
        }
        elseif (-not $Web -or $item.Extension -in @(
            '.js','.mjs','.html','.css','.json','.webmanifest','.wasm','.svg','.png','.ico',
            '.webp','.jpg','.jpeg','.woff','.woff2','.ttf','.otf'
        )) {
            [IO.File]::Copy($item.FullName, $path)
        }
    }
}

function Copy-PortableGuide {
    param([string]$Source, [string]$Stage, [string]$Destination)

    $name = [IO.Path]::GetFileName($Source)
    $path = Join-Path $Destination $name
    $location = @(
        ('> **File name** `{0}`<br>' -f $name)
        ('> **Full path** `{0}`<br>' -f $path)
        ('> **Path relative to the portable kit root** `{0}`' -f $name)
    ) -join [Environment]::NewLine
    $text = [IO.File]::ReadAllText($Source)
    $body = $text -replace '(?m)^> \*\*File name\*\* [^\n]*\n> \*\*Full path\*\* [^\n]*\n> \*\*Path relative to [^\n]*(?:\n|$)', ''
    $document = @($location, $body.Trim(), $location) -join ([Environment]::NewLine * 2)
    [IO.File]::WriteAllText((Join-Path $Stage $name), $document + [Environment]::NewLine)
}

function New-PortableChatKit {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)][string]$Root,
        [Parameter(Mandatory)][ValidateNotNullOrEmpty()][string]$Destination
    )

    $ErrorActionPreference = 'Stop'
    $rootPath = (Resolve-Path -LiteralPath $Root).ProviderPath
    $target = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Destination)
    if (Test-Path -LiteralPath $target) { throw "Choose a new folder. Destination already exists: $target" }
    $target = $target.TrimEnd('\')
    $parent = [IO.Path]::GetDirectoryName($target)
    $stage = Join-Path $parent ('.chat-stage-' + [guid]::NewGuid().ToString('N'))
    Assert-PortablePath $rootPath
    Assert-PortablePath $parent
    foreach ($relative in @('licenses', 'artifacts\web-ui', 'scripts', 'runtime')) {
        $source = Join-Path $rootPath $relative
        Assert-PortablePath $source
        if ($target.StartsWith(($source + '\'), [StringComparison]::OrdinalIgnoreCase)) {
            throw "Choose a destination outside $source"
        }
    }
    if (-not [IO.File]::Exists((Join-Path $rootPath 'artifacts\web-ui\index.html'))) {
        throw 'Publish the local web UI from source before exporting a portable kit.'
    }

    # Publish by renaming a complete sibling folder. Never merge with a previous kit.
    try {
        foreach ($folder in @('cache','downloads','logs','models','runtime\cpu','temp','scripts\modules\MenuManager')) {
            [void][IO.Directory]::CreateDirectory((Join-Path $stage $folder))
        }
        $files = @(
            'LLM.cmd', 'LLM.ps1', 'Start-LLM.cmd', 'Download-Model.cmd',
            'scripts\DocumentServer.ps1', 'scripts\Download-Model.ps1', 'scripts\Start-LLM.ps1',
            'scripts\New-ScanSample.ps1',
            'scripts\PortableLLM.psm1', 'scripts\ModelGuidance.psm1', 'scripts\PortableSetup.psm1',
            'scripts\ChatSetup.psm1', 'scripts\Install-Repair.ps1', 'scripts\Install-Ocr.ps1',
            'scripts\Creative.psm1', 'scripts\CreativeServer.ps1', 'scripts\Install-Creative.ps1',
            'scripts\modules\MenuManager\MenuManager.psm1', 'scripts\modules\MenuManager\SOURCE.txt'
        )
        foreach ($relative in $files) {
            $source = Join-Path $rootPath $relative
            Assert-PortablePath $source
            [IO.File]::Copy($source, (Join-Path $stage $relative))
        }
        foreach ($name in @('README.md','INSTALLATION.md','PORTABILITY.md')) {
            $guide = Join-Path $rootPath $name
            Assert-PortablePath $guide
            Copy-PortableGuide -Source $guide -Stage $stage -Destination $target
        }
        Copy-PortableTree -Source (Join-Path $rootPath 'licenses') -Target (Join-Path $stage 'licenses')
        Copy-PortableTree -Source (Join-Path $rootPath 'artifacts\web-ui') -Target (Join-Path $stage 'artifacts\web-ui') -Web -WebRoot

        # The redistributable travels with the application, even on a CPU-only PC.
        foreach ($name in $script:VisualCppFiles) {
            $source = Join-Path $rootPath "runtime\$name"
            if (-not [IO.File]::Exists($source)) { $source = Join-Path $rootPath "runtime\cpu\$name" }
            Assert-PortablePath $source
            [IO.File]::Copy($source, (Join-Path $stage "runtime\$name"))
            [IO.File]::Copy($source, (Join-Path $stage "runtime\cpu\$name"))
        }

        [ordered]@{
            port = 8080
            model_alias = 'local-model'
            context_size = 4096
            gpu_layers = 'auto'
            cache_type = 'f16'
            runtime_backend = 'cpu'
            creative_enabled = $false
            creative_model = 'flux'
            selected_model = ''
            selected_projector = ''
            documents_folder = ''
        } | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $stage 'settings.json') -Encoding UTF8
        [IO.Directory]::Move($stage, $target)
        Write-Host "Created portable chat kit at $target" -ForegroundColor Green
        Write-Host 'Use LLM.cmd on the destination PC to install a runtime and choose a model.'
    }
    finally {
        Remove-PortableStage -Parent $parent -Stage $stage
    }
}

function Invoke-PortableDefenderScan {
    param([string]$Scanner, [string]$Path)

    Write-Host "Microsoft Defender is scanning $Path"
    & $Scanner -Scan -ScanType 3 -File $Path -DisableRemediation
    if ($LASTEXITCODE -ne 0) {
        throw "Microsoft Defender did not clear $Path (exit $LASTEXITCODE). Runtime installation stopped."
    }
}

function Expand-PortableRuntime {
    param(
        [string]$Downloads, [string]$Stage, [string]$Name, [string]$Digest,
        [string]$Scanner, [string[]]$Required
    )

    $archive = Join-Path $Downloads $Name
    if ([IO.File]::Exists($archive)) {
        Assert-PortablePath $archive
        Write-Host "Checking cached archive $Name"
    }
    else {
        $archive = Join-Path $Stage $Name
        $curl = Join-Path $env:SystemRoot 'System32\curl.exe'
        Write-Host "Downloading $Name"
        & $curl --disable --fail --location --proto '=https' --proto-redir '=https' --connect-timeout 20 --retry 3 --output $archive ($script:ReleaseUrl + $Name)
        if ($LASTEXITCODE -ne 0) { throw "Failed to download $Name. curl exited with $LASTEXITCODE." }
    }

    # Keep the archive read-locked from verification through extraction.
    $stream = [IO.File]::OpenRead($archive)
    try {
        if ((Get-FileHash -InputStream $stream -Algorithm SHA256).Hash -ine $Digest) {
            throw "Incorrect SHA256 for $archive. Move any invalid cached file aside before retrying."
        }
        Invoke-PortableDefenderScan -Scanner $Scanner -Path $archive
        $stream.Position = 0
        $zip = [IO.Compression.ZipArchive]::new($stream, [IO.Compression.ZipArchiveMode]::Read, $true)
        try {
            foreach ($entry in $zip.Entries) {
                # Ignore tools and benchmarks. Only permit flat server filenames.
                $nameOnly = $entry.Name
                if ($nameOnly -notin $Required -and $nameOnly -notmatch '^ggml-(cpu-[a-z0-9-]+|rpc)\.dll$') { continue }
                $path = Join-Path $Stage ('payload\' + $nameOnly)
                [IO.Compression.ZipFileExtensions]::ExtractToFile($entry, $path, $false)
            }
        }
        finally { $zip.Dispose() }
    }
    finally { $stream.Dispose() }
}

function Install-ChatRuntime {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)][string]$Root,
        [Parameter(Mandatory)][ValidateSet('cpu','cuda')][string]$Backend
    )

    $ErrorActionPreference = 'Stop'
    $rootPath = (Resolve-Path -LiteralPath $Root).ProviderPath
    $downloads = Join-Path $rootPath 'downloads'
    $destination = Join-Path $rootPath 'runtime'
    if ($Backend -eq 'cpu') { $destination = Join-Path $destination 'cpu' }
    Assert-PortablePath $destination
    Assert-PortablePath $downloads

    $required = @(
        'llama-server.exe', 'llama-server-impl.dll', 'llama-common.dll', 'llama.dll', 'mtmd.dll',
        'ggml.dll', 'ggml-base.dll', 'ggml-cpu-x64.dll', 'libomp.dll', 'LICENSE-LLVM-OpenMP'
    )
    if ($Backend -eq 'cuda') {
        $required += @('ggml-cuda.dll', 'cublas64_12.dll', 'cublasLt64_12.dll', 'cudart64_12.dll')
    }
    $present = @($required | Where-Object { [IO.File]::Exists((Join-Path $destination $_)) })
    if ($present.Count -eq $required.Count) {
        Write-Host "The $Backend runtime is already present. No files changed."
        return
    }
    if ($present.Count -gt 0) {
        throw "Incomplete $Backend runtime in $destination. Use a fresh kit to avoid overwriting files."
    }
    foreach ($name in $script:VisualCppFiles) {
        if (-not [IO.File]::Exists((Join-Path $destination $name))) {
            throw "Missing app-local Microsoft runtime file $name. Export a complete kit first."
        }
    }
    if ($env:PROCESSOR_ARCHITECTURE -ne 'AMD64' -and $env:PROCESSOR_ARCHITEW6432 -ne 'AMD64') {
        throw 'The pinned llama.cpp runtime requires an x64 Windows PC.'
    }

    Write-Host "Install llama.cpp b11669 for Windows x64 ($Backend) in $destination"
    if ($Backend -eq 'cuda') {
        Write-Host 'CUDA 12.4. Up to 628 MiB to download. Requires an existing compatible NVIDIA driver.'
    }
    else { Write-Host 'CPU only. Up to 19 MiB to download. No graphics driver required.' }
    foreach ($name in $script:Packages[$Backend].Keys) { Write-Host ($script:ReleaseUrl + $name) }
    Write-Host 'Cached ZIPs may be reused. Each archive must match its pinned SHA256.'
    if ((Read-Host 'Type YES to install this runtime and scan archives and extracted files with Microsoft Defender') -cne 'YES') {
        Write-Host 'Installation cancelled.'
        return
    }

    $status = Get-MpComputerStatus -ErrorAction Stop
    $scanner = Join-Path $env:ProgramW6432 'Windows Defender\MpCmdRun.exe'
    if (-not $status.AntivirusEnabled -or -not $status.AMServiceEnabled -or -not [IO.File]::Exists($scanner)) {
        throw 'Microsoft Defender must be active and MpCmdRun.exe available to install the runtime.'
    }
    Add-Type -AssemblyName System.IO.Compression
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $stage = Join-Path $downloads ('.chat-stage-' + [guid]::NewGuid().ToString('N'))
    $payload = Join-Path $stage 'payload'
    try {
        [void][IO.Directory]::CreateDirectory($payload)
        foreach ($name in $script:Packages[$Backend].Keys) {
            $digest = $script:Packages[$Backend][$name]
            Expand-PortableRuntime -Downloads $downloads -Stage $stage -Name $name -Digest $digest -Scanner $scanner -Required $required
        }
        Invoke-PortableDefenderScan -Scanner $scanner -Path $payload
        foreach ($name in $required) {
            if (-not [IO.File]::Exists((Join-Path $payload $name))) { throw "Missing runtime component: $name" }
        }

        # Publish the launcher last so an incomplete runtime cannot be started.
        $files = Get-ChildItem -LiteralPath $payload -File | Sort-Object { $_.Name -eq 'llama-server.exe' }
        foreach ($file in $files) {
            $path = Join-Path $destination $file.Name
            if (Test-Path -LiteralPath $path) { throw "Cannot replace an existing file: $path" }
        }
        $published = [Collections.Generic.List[string]]::new()
        try {
            foreach ($file in $files) {
                $path = Join-Path $destination $file.Name
                [IO.File]::Move($file.FullName, $path)
                $published.Add($path)
            }
        }
        catch {
            foreach ($path in $published) {
                [IO.File]::Move($path, (Join-Path $payload ([IO.Path]::GetFileName($path))))
            }
            throw
        }
        Write-Host "Installed llama.cpp b11669 ($Backend) in $destination. Backend selection is unchanged." -ForegroundColor Green
    }
    finally {
        Remove-PortableStage -Parent $downloads -Stage $stage
    }
}

Export-ModuleMember -Function New-PortableChatKit, Install-ChatRuntime
