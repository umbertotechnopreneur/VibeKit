# File: PortableLLM.psm1 | Date: 2026-10-27 | Author: Umberto Giacobbi
# Copyright (c) 2026 UmbertoGiacobbiDotBiz. All rights reserved.
# Proprietary. No disclosure outside UmbertoGiacobbiDotBiz without an explicit agreement.

Set-StrictMode -Version Latest

# Resolve an existing installation without inventing settings or runtime files.
function Resolve-LLMRoot {
    param([Parameter(Mandatory)][string]$Root)

    $resolved = (Resolve-Path -LiteralPath $Root -ErrorAction Stop).ProviderPath.TrimEnd('\')
    foreach ($relative in @('settings.json')) {
        if (-not (Test-Path -LiteralPath (Join-Path $resolved $relative) -PathType Leaf)) {
            throw "Not a portable LLM installation: $resolved (missing $relative)."
        }
    }
    return $resolved
}

# Read and validate the shared engine configuration before displaying or using it.
function Get-LLMSettings {
    param([Parameter(Mandatory)][string]$Root)

    $settings = Get-Content -LiteralPath (Join-Path $Root 'settings.json') -Raw | ConvertFrom-Json
    if ([int]$settings.port -lt 1024 -or [int]$settings.port -gt 65535) {
        throw 'Port must be between 1024 and 65535.'
    }
    if ([int]$settings.context_size -lt 512 -or [int]$settings.context_size -gt 262144) {
        throw 'Context size must be between 512 and 262144 tokens.'
    }
    if ([string]$settings.model_alias -notmatch '^[A-Za-z0-9._-]+$') {
        throw 'API model name must contain only letters, digits, dots, underscores or hyphens.'
    }
    if ([string]$settings.gpu_layers -notmatch '^(auto|all|\d+)$') {
        throw 'GPU layers must be auto, all or a nonnegative integer.'
    }
    if ([string]$settings.cache_type -notin @('f16', 'q8_0', 'q4_0')) {
        throw 'KV cache type must be f16, q8_0 or q4_0.'
    }
    if ([string]$settings.runtime_backend -notin @('cpu', 'cuda')) {
        throw 'Runtime backend must be cpu or cuda. CPU requires no graphics driver.'
    }
    if ($null -eq $settings.PSObject.Properties['selected_model']) {
        $settings | Add-Member -NotePropertyName selected_model -NotePropertyValue ''
    }
    if ($null -eq $settings.PSObject.Properties['selected_projector']) {
        $settings | Add-Member -NotePropertyName selected_projector -NotePropertyValue ''
    }
    if ($null -eq $settings.PSObject.Properties['documents_folder']) {
        $settings | Add-Member -NotePropertyName documents_folder -NotePropertyValue ''
    }
    if ($null -eq $settings.PSObject.Properties['creative_enabled']) {
        $settings | Add-Member -NotePropertyName creative_enabled -NotePropertyValue $false
    }
    if ($settings.creative_enabled -isnot [bool]) { throw 'Use true or false for creative_enabled.' }
    if ($null -eq $settings.PSObject.Properties['creative_model']) {
        $settings | Add-Member -NotePropertyName creative_model -NotePropertyValue 'flux'
    }
    if ($settings.creative_model -isnot [string] -or $settings.creative_model -notin @('flux', 'ideogram')) {
        throw 'Use flux or ideogram for creative_model.'
    }
    if ($settings.creative_enabled -and [int]$settings.port -eq 65535) {
        throw 'The creative model needs the next port. Choose a chat port between 1024 and 65534.'
    }
    return $settings
}

# Preserve unrelated configuration keys and replace settings only after validation.
function Save-LLMSettings {
    param([Parameter(Mandatory)][string]$Root, [Parameter(Mandatory)]$Settings)

    $path = Join-Path $Root 'settings.json'
    $original = [IO.File]::ReadAllText($path)
    try {
        $Settings | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath $path -Encoding UTF8
        $null = Get-LLMSettings -Root $Root
    }
    catch {
        [IO.File]::WriteAllText($path, $original, [Text.UTF8Encoding]::new($true))
        throw
    }
}

# List loadable model entry files, excluding projectors and later GGUF shards.
function Get-LLMModels {
    param([Parameter(Mandatory)][string]$Root)

    Get-ChildItem -LiteralPath (Join-Path $Root 'models') -Filter '*.gguf' -Recurse -File |
        Where-Object {
            $_.Name -notmatch '^mmproj' -and
            ($_.Name -notmatch '-\d{5}-of-\d{5}\.gguf$' -or $_.Name -match '-00001-of-\d{5}\.gguf$')
        } | Sort-Object FullName | ForEach-Object {
            [pscustomobject]@{
                Name = $_.Name
                Path = $_.FullName
                RelativePath = $_.FullName.Substring($Root.Length + 1)
                GiB = [math]::Round($_.Length / 1GB, 2)
            }
        }
}

# Save a portable relative model selection without changing a running session.
function Set-LLMModel {
    param([Parameter(Mandatory)][string]$Root, [Parameter(Mandatory)][string]$ModelPath)

    $file = Get-LLMModelFile -Root $Root -ModelPath $ModelPath
    $settings = Get-LLMSettings -Root $Root
    $reference = Get-LLMModelReference -Root $Root -File $file
    if (-not ([string]$settings.selected_model).Equals($reference, [StringComparison]::OrdinalIgnoreCase)) {
        $settings.selected_projector = ''
    }
    $settings.selected_model = $reference
    Save-LLMSettings -Root $Root -Settings $settings
}

# Select an explicitly paired vision projector or clear the current selection.
function Set-LLMProjector {
    param([Parameter(Mandatory)][string]$Root, [AllowEmptyString()][string]$ProjectorPath = '')

    $settings = Get-LLMSettings -Root $Root
    if ([string]::IsNullOrWhiteSpace($ProjectorPath)) {
        $settings.selected_projector = ''
    }
    else {
        if ([string]::IsNullOrWhiteSpace([string]$settings.selected_model)) {
            throw 'Select the associated model before selecting a projector.'
        }
        $model = Get-LLMModelFile -Root $Root -ModelPath $settings.selected_model
        $projector = Get-LLMProjectorFile -Root $Root -ProjectorPath $ProjectorPath
        if ($model.FullName.Equals($projector.FullName, [StringComparison]::OrdinalIgnoreCase)) {
            throw 'The projector must be a separate GGUF file from the model.'
        }
        $settings.selected_projector = Get-LLMModelReference -Root $Root -File $projector
    }
    Save-LLMSettings -Root $Root -Settings $settings
}

function Get-LLMProjectorFile {
    param([Parameter(Mandatory)][string]$Root, [Parameter(Mandatory)][string]$ProjectorPath)

    if (-not [IO.Path]::IsPathRooted($ProjectorPath)) { $ProjectorPath = Join-Path $Root $ProjectorPath }
    $file = Get-Item -LiteralPath $ProjectorPath -ErrorAction Stop
    if ($file.PSIsContainer -or $file.Extension -ine '.gguf') {
        throw 'Select a GGUF projector file.'
    }
    return $file
}

function Get-LLMDocumentsFolder {
    param([Parameter(Mandatory)][string]$Root, [Parameter(Mandatory)][string]$Folder)
    if (-not [IO.Path]::IsPathRooted($Folder)) { $Folder = Join-Path $Root $Folder }
    $item = Get-Item -LiteralPath $Folder -ErrorAction Stop
    if (-not $item.PSIsContainer) { throw 'The authorized documents path must be a folder.' }
    $ancestor = $item
    while ($null -ne $ancestor) {
        if (($ancestor.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) {
            throw 'The document folder path cannot contain junctions or symbolic links.'
        }
        $ancestor = $ancestor.Parent
    }
    return $item
}

# Keep internal model references relative while preserving explicit external paths.
function Get-LLMModelReference {
    param([string]$Root, [IO.FileInfo]$File)

    if ($File.FullName.StartsWith(($Root + '\'), [StringComparison]::OrdinalIgnoreCase)) {
        return $File.FullName.Substring($Root.Length + 1)
    }
    return $File.FullName
}

# Require a GGUF entry file and a complete set of model shards.
function Get-LLMModelFile {
    param([Parameter(Mandatory)][string]$Root, [Parameter(Mandatory)][string]$ModelPath)

    if (-not [IO.Path]::IsPathRooted($ModelPath)) { $ModelPath = Join-Path $Root $ModelPath }
    $file = Get-Item -LiteralPath $ModelPath -ErrorAction Stop
    if ($file.PSIsContainer -or $file.Extension -ine '.gguf' -or $file.Name -match '^mmproj') {
        throw 'Select a GGUF model file, not a projector or directory.'
    }
    if ($file.Name -match '^(.*)-(\d{5})-of-(\d{5})\.gguf$') {
        $baseName = $Matches[1]
        $part = [int]$Matches[2]
        $total = [int]$Matches[3]
        if ($part -ne 1 -or $total -lt 1) { throw 'Select the first GGUF shard.' }
        for ($index = 1; $index -le $total; $index++) {
            $name = '{0}-{1:D5}-of-{2:D5}.gguf' -f $baseName, $index, $total
            if (-not (Test-Path -LiteralPath (Join-Path $file.DirectoryName $name) -PathType Leaf)) {
                throw "Model shard is missing: $name"
            }
        }
    }
    return $file
}

# Resolve the selected engine without loading optional GPU libraries in CPU mode.
function Get-LLMExecutable {
    param([string]$Root, [string]$Backend)

    $relative = 'runtime\cpu\llama-server.exe'
    if ($Backend -eq 'cuda') { $relative = 'runtime\llama-server.exe' }
    $executable = Join-Path $Root $relative
    if (-not (Test-Path -LiteralPath $executable -PathType Leaf)) {
        throw "Selected $Backend runtime is missing: $executable"
    }
    return $executable
}

# Discover only processes running one of this installation's two exact server paths.
function Get-LLMProcesses {
    param([Parameter(Mandatory)][string]$Root)

    $expected = @(
        (Join-Path $Root 'runtime\llama-server.exe')
        (Join-Path $Root 'runtime\cpu\llama-server.exe')
    )
    Get-CimInstance Win32_Process -Filter "Name = 'llama-server.exe'" -ErrorAction Stop |
        Where-Object { $_.ExecutablePath -and $_.ExecutablePath -in $expected }
}

# Describe process state without generating inference or probing an HTTP endpoint.
function Get-LLMStatus {
    param([Parameter(Mandatory)][string]$Root)

    $processes = @(Get-LLMProcesses -Root $Root)
    $session = $null
    $sessionPath = Join-Path $Root 'logs\console-session.json'
    if (Test-Path -LiteralPath $sessionPath -PathType Leaf) {
        $session = Get-Content -LiteralPath $sessionPath -Raw | ConvertFrom-Json
    }
    $activeSession = $null
    foreach ($process in $processes) {
        if ($null -ne $session -and [int]$session.process_id -eq [int]$process.ProcessId -and
            $session.started_utc -eq $process.CreationDate.ToUniversalTime().ToString('o')) {
            $activeSession = $session
        }
    }
    return [pscustomobject]@{
        Running = $processes.Count -gt 0
        ProcessIds = @($processes | ForEach-Object { [int]$_.ProcessId })
        Session = $activeSession
        ApiReadiness = 'Not probed'
    }
}

# Build engine flags once for both the console and the direct launcher.
function Get-LLMServerArguments {
    param([Parameter(Mandatory)]$Settings, [string]$ModelPath, [string]$LogPath, [string]$ProjectorPath, [string]$DocumentsConfig, [string]$WebUiPath)

    $gpuLayers = [string]$Settings.gpu_layers
    $deviceArguments = @()
    if ($Settings.runtime_backend -eq 'cpu') {
        $gpuLayers = '0'
        $deviceArguments = @('--device', 'none')
    }
    $projectorArguments = @()
    if (-not [string]::IsNullOrWhiteSpace($ProjectorPath)) {
        $projectorArguments = @('--mmproj', $ProjectorPath)
    }
    $documentsArguments = @()
    if (-not [string]::IsNullOrWhiteSpace($DocumentsConfig)) {
        $documentsArguments = @('--mcp-servers-config', $DocumentsConfig)
    }
    $webUiArguments = @()
    if (-not [string]::IsNullOrWhiteSpace($WebUiPath)) {
        $webUiArguments = @('--path', $WebUiPath)
    }
    return @(
        '--model', $ModelPath, '--host', '127.0.0.1', '--port', [string]$Settings.port,
        '--alias', [string]$Settings.model_alias, '--ctx-size', [string]$Settings.context_size,
        '--n-gpu-layers', $gpuLayers, '--parallel', '1',
        '--batch-size', '256', '--ubatch-size', '128', '--flash-attn', 'auto',
        '--cache-type-k', [string]$Settings.cache_type, '--cache-type-v', [string]$Settings.cache_type,
        '--jinja', '--log-file', $LogPath
    ) + $deviceArguments + $projectorArguments + $documentsArguments + $webUiArguments
}

# Quote Windows native arguments, including spaces and trailing backslashes.
function ConvertTo-LLMArgumentString {
    param([string[]]$Arguments)

    $quoted = foreach ($argument in $Arguments) {
        $escaped = [regex]::Replace($argument, '(\\*)"', '$1$1\"')
        $escaped = [regex]::Replace($escaped, '(\\+)$', '$1$1')
        '"' + $escaped + '"'
    }
    return $quoted -join ' '
}

# Scope engine cache locations to child processes and restore the caller's environment.
function Invoke-LLMEnvironment {
    param([string]$Root, [scriptblock]$Operation)

    $paths = @{
        LLAMA_CACHE = (Join-Path $Root 'cache\llama')
        CUDA_CACHE_PATH = (Join-Path $Root 'cache\cuda')
        HF_HOME = (Join-Path $Root 'cache\huggingface')
        XDG_CACHE_HOME = (Join-Path $Root 'cache')
        TEMP = (Join-Path $Root 'temp')
        TMP = (Join-Path $Root 'temp')
        GGML_BACKEND_PATH = $null
    }
    $previous = @{}

    try {
        foreach ($name in $paths.Keys) {
            $previous[$name] = [Environment]::GetEnvironmentVariable($name, 'Process')
            if ($paths[$name]) { [void][IO.Directory]::CreateDirectory($paths[$name]) }
            [Environment]::SetEnvironmentVariable($name, $paths[$name], 'Process')
        }
        & $Operation
    }
    finally {
        foreach ($name in $previous.Keys) {
            [Environment]::SetEnvironmentVariable($name, $previous[$name], 'Process')
        }
    }
}

function Start-LLMImageService {
    param([string]$Root, $Settings, [int]$ChatPid)
    if (-not $Settings.creative_enabled) { return }
    try {
        Import-Module (Join-Path $PSScriptRoot 'Creative.psm1') -ErrorAction Stop
        Start-CreativeServer -Root $Root -ChatPid $ChatPid -ChatPort $Settings.port `
            -Backend $Settings.runtime_backend -Model $Settings.creative_model
    }
    catch {
        Write-Warning "Chat started without the creative model. $($_.Exception.Message) See LLM.cmd -Action Setup."
    }
}

# Start only on a free loopback port; background starts return control to the menu.
function Start-PortableLLM {
    param([Parameter(Mandatory)][string]$Root, [string]$ModelPath, [switch]$Foreground)

    $settings = Get-LLMSettings -Root $Root
    if ([string]::IsNullOrWhiteSpace($ModelPath)) { $ModelPath = $settings.selected_model }
    if ([string]::IsNullOrWhiteSpace($ModelPath)) { throw 'Select a model first. Use the Models menu or -ModelPath.' }
    $model = Get-LLMModelFile -Root $Root -ModelPath $ModelPath
    $projectorPath = ''
    if (-not [string]::IsNullOrWhiteSpace([string]$settings.selected_projector) -and
        -not [string]::IsNullOrWhiteSpace([string]$settings.selected_model)) {
        $selectedModelPath = [string]$settings.selected_model
        if (-not [IO.Path]::IsPathRooted($selectedModelPath)) { $selectedModelPath = Join-Path $Root $selectedModelPath }
        $selectedModelPath = [IO.Path]::GetFullPath($selectedModelPath)
        if ($model.FullName.Equals($selectedModelPath, [StringComparison]::OrdinalIgnoreCase)) {
            $projector = Get-LLMProjectorFile -Root $Root -ProjectorPath $settings.selected_projector
            if ($projector.FullName.Equals($model.FullName, [StringComparison]::OrdinalIgnoreCase)) {
                throw 'The projector must be a separate GGUF file from the model.'
            }
            $projectorPath = $projector.FullName
        }
    }
    if (@(Get-LLMProcesses -Root $Root).Count -gt 0) { throw 'This installation already has a running server. Stop it or choose Restart.' }
    $listener = [Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback, [int]$settings.port)
    try { $listener.Start() }
    catch { throw "Port $($settings.port) is occupied. No existing process has been stopped." }
    finally { $listener.Stop() }

    $null = [IO.Directory]::CreateDirectory((Join-Path $Root 'logs'))
    $prefix = Join-Path $Root ('logs\server-' + (Get-Date -Format 'yyyyMMdd-HHmmss-fff'))
    if (-not [Environment]::Is64BitOperatingSystem) { throw 'This kit requires 64-bit Windows on an x64 processor.' }
    $executable = Get-LLMExecutable -Root $Root -Backend $settings.runtime_backend
    $runtimeDirectory = Split-Path -Parent $executable
    $documentsConfig = ''
    if (-not [string]::IsNullOrWhiteSpace([string]$settings.documents_folder)) {
        $folderItem = Get-LLMDocumentsFolder -Root $Root -Folder $settings.documents_folder
        $documentServer = Join-Path $Root 'scripts\DocumentServer.ps1'
        if (-not (Test-Path -LiteralPath $documentServer -PathType Leaf)) { throw 'Document server is missing.' }
        $powershell = Join-Path $env:WINDIR 'System32\WindowsPowerShell\v1.0\powershell.exe'
        $configJson = @{ mcpServers = @{ documents = @{ command = $powershell; args = @('-NoLogo', '-NoProfile', '-NonInteractive', '-ExecutionPolicy', 'Bypass', '-File', $documentServer, '-Directory', $folderItem.FullName) } } } | ConvertTo-Json -Depth 8 -Compress
        $null = [IO.Directory]::CreateDirectory((Join-Path $Root 'temp'))
        $documentsConfig = Join-Path $Root 'temp\documents-mcp.json'
        [IO.File]::WriteAllText($documentsConfig, $configJson, [Text.UTF8Encoding]::new($false))
    }
    $webUiPath = Join-Path $Root 'artifacts\web-ui'
    if (-not (Test-Path -LiteralPath (Join-Path $webUiPath 'index.html') -PathType Leaf)) { $webUiPath = $null }
    $arguments = @(Get-LLMServerArguments -Settings $settings -ModelPath $model.FullName -LogPath ($prefix + '.log') -ProjectorPath $projectorPath -DocumentsConfig $documentsConfig -WebUiPath $webUiPath)
    Invoke-LLMEnvironment -Root $Root -Operation {
        if ($Foreground) {
            $info = [Diagnostics.ProcessStartInfo]::new($executable, (ConvertTo-LLMArgumentString -Arguments $arguments))
            $info.UseShellExecute = $false
            $info.WorkingDirectory = $runtimeDirectory
            $child = [Diagnostics.Process]::Start($info)
            try {
                Start-LLMImageService -Root $Root -Settings $settings -ChatPid $child.Id
                while (-not $child.WaitForExit(400)) { }
                if ($child.ExitCode -ne 0) { throw "Server exited with code $($child.ExitCode). See $prefix.log and the console output." }
            }
            finally {
                if (-not $child.HasExited) { $child.Kill() }
                $child.Dispose()
            }
        }
        else {
            $nativeArguments = ConvertTo-LLMArgumentString -Arguments $arguments
            $process = Start-Process -FilePath $executable -ArgumentList $nativeArguments -WorkingDirectory $runtimeDirectory `
                -WindowStyle Hidden -PassThru -RedirectStandardOutput ($prefix + '.stdout.log') `
                -RedirectStandardError ($prefix + '.stderr.log')
            $process.Refresh()
            if ($process.HasExited) { throw "Server exited during launch. Read $prefix.stderr.log." }
            $details = Get-CimInstance Win32_Process -Filter ("ProcessId = {0}" -f $process.Id) -ErrorAction Stop
            if ($null -eq $details) { throw "Server exited during launch. Read $prefix.stderr.log." }
            [ordered]@{
                process_id = $process.Id
                started_utc = $details.CreationDate.ToUniversalTime().ToString('o')
                model = (Get-LLMModelReference -Root $Root -File $model)
                projector = $(if ($projectorPath) { Get-LLMModelReference -Root $Root -File $projector } else { '' })
                port = [int]$settings.port
                model_alias = [string]$settings.model_alias
                runtime_backend = [string]$settings.runtime_backend
                log_prefix = [IO.Path]::GetFileName($prefix)
            } | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $Root 'logs\console-session.json') -Encoding UTF8
            Write-Host "Server process started: PID $($process.Id)." -ForegroundColor Green
            Start-LLMImageService -Root $Root -Settings $settings -ChatPid $process.Id
            Write-Host 'Model loading continues in the background. Read Logs for readiness or errors.' -ForegroundColor Yellow
        }
    }
}

# Stop only this installation's server; recheck executable and birth time before termination.
function Stop-PortableLLM {
    param([Parameter(Mandatory)][string]$Root)

    $owned = @(Get-LLMProcesses -Root $Root)
    if (Test-Path -LiteralPath (Join-Path $Root 'temp\creative-session.json') -PathType Leaf) {
        Import-Module (Join-Path $PSScriptRoot 'Creative.psm1') -ErrorAction Stop
        Stop-CreativeServer -Root $Root
    }
    if ($owned.Count -eq 0) { Write-Host 'This installation has no running server.' -ForegroundColor Yellow; return }
    foreach ($entry in $owned) {
        $process = Get-Process -Id $entry.ProcessId -ErrorAction SilentlyContinue
        if ($null -eq $process) { continue }
        $birthDifference = [math]::Abs(($process.StartTime.ToUniversalTime() - $entry.CreationDate.ToUniversalTime()).TotalMilliseconds)
        if (-not $process.Path.Equals($entry.ExecutablePath, [StringComparison]::OrdinalIgnoreCase) -or
            $birthDifference -gt 1) {
            throw 'Process identity changed. Refresh the menu before stopping it.'
        }
        Stop-Process -InputObject $process -ErrorAction Stop
        $null = $process.WaitForExit(5000)
        if (-not $process.HasExited) { throw "PID $($entry.ProcessId) has not exited. Do not unplug the drive." }
        Write-Host "Stopped PID $($entry.ProcessId). Active requests were cancelled." -ForegroundColor Yellow
    }
}

# Run the existing interactive downloader in its own shell so its exit cannot close the menu.
function Invoke-LLMDownloader {
    param([Parameter(Mandatory)][string]$Root)

    $shell = Join-Path $env:WINDIR 'System32\WindowsPowerShell\v1.0\powershell.exe'
    Invoke-LLMEnvironment -Root $Root -Operation {
        & $shell -NoLogo -NoProfile -ExecutionPolicy Bypass -File (Join-Path $Root 'scripts\Download-Model.ps1')
        if ($LASTEXITCODE -ne 0) { throw 'The model download did not complete. See the message above; staged files remain in downloads.' }
    }
}

Export-ModuleMember -Function Resolve-LLMRoot, Get-LLMSettings, Save-LLMSettings, Get-LLMModels, Set-LLMModel, Get-LLMModelFile, Get-LLMProjectorFile, Set-LLMProjector, Get-LLMDocumentsFolder, Get-LLMStatus, Start-PortableLLM, Stop-PortableLLM, Invoke-LLMDownloader
