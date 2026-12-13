# File: LLM.ps1 | Date: 2026-10-27 | Author: Umberto Giacobbi
# Copyright (c) 2026 UmbertoGiacobbiDotBiz. All rights reserved.
# Proprietary. No disclosure outside UmbertoGiacobbiDotBiz without an explicit agreement.
<#
.SYNOPSIS
Portable local LLM console with a numbered menu and direct commands.
.DESCRIPTION
Choose GGUF models, download public Hugging Face weights, manage this installation's
server, edit settings and display OpenAI-compatible client configuration. Menu and
status never send inference requests. All engine data stays under the portable root.
.EXAMPLE
.\LLM.ps1
.EXAMPLE
.\LLM.ps1 -Action Start -ModelPath 'models\example.gguf'
.EXAMPLE
.\LLM.ps1 -Action Settings -Port 8081 -ContextSize 4096
.EXAMPLE
.\LLM.ps1 -Action Stop
#>
[CmdletBinding()]
param(
    [ValidateSet('Menu', 'Start', 'Stop', 'Restart', 'Select', 'Download', 'Settings', 'Api', 'Logs', 'Chat', 'Folder', 'Hardware', 'Documents', 'Setup', 'Status', 'Help')]
    [string]$Action = 'Menu',
    [ValidateSet('Menu','Status','Cpu','Cuda','Vision','Repair','Flux','Ideogram','Enable','Disable','Export','Ocr')]
    [string]$Component = 'Menu',
    [string]$Destination,
    [string]$Root,
    [string]$ModelPath,
    [int]$Port,
    [int]$ContextSize,
    [string]$ModelAlias,
    [string]$GpuLayers,
    [ValidateSet('cpu', 'cuda')][string]$Backend,
    [ValidateSet('f16', 'q8_0', 'q4_0')][string]$CacheType,
    [string]$MenuModulePath,
    [switch]$Help
)

$ErrorActionPreference = 'Stop'
if ([string]::IsNullOrWhiteSpace($Root)) { $Root = $PSScriptRoot }
Import-Module (Join-Path $PSScriptRoot 'scripts\PortableLLM.psm1') -Force -DisableNameChecking
Import-Module (Join-Path $PSScriptRoot 'scripts\ModelGuidance.psm1') -Force -DisableNameChecking
Import-Module (Join-Path $PSScriptRoot 'scripts\Creative.psm1') -Force
if ([string]::IsNullOrWhiteSpace($MenuModulePath)) {
    $MenuModulePath = Join-Path $PSScriptRoot 'scripts\modules\MenuManager\MenuManager.psm1'
}
Import-Module $MenuModulePath -Force -DisableNameChecking

# One registry supplies labels, sections, CLI names and menu choices.
$commands = @(
    [pscustomobject]@{ Number = 1; Action = 'Start'; Section = 'Runtime'; Emoji = '▶'; Label = 'Start server'; Desc = 'Load the selected model and keep the menu available' }
    [pscustomobject]@{ Number = 2; Action = 'Stop'; Section = 'Runtime'; Emoji = '■'; Label = 'Stop server'; Desc = 'Stop only this installation and cancel active requests' }
    [pscustomobject]@{ Number = 3; Action = 'Restart'; Section = 'Runtime'; Emoji = '↻'; Label = 'Restart / apply selected model'; Desc = 'Restart using the saved model and settings' }
    [pscustomobject]@{ Number = 4; Action = 'Select'; Section = 'Models'; Emoji = '◈'; Label = 'Choose local GGUF'; Desc = 'Save the model to use on the next start' }
    [pscustomobject]@{ Number = 5; Action = 'Download'; Section = 'Models'; Emoji = '↓'; Label = 'Download from Hugging Face'; Desc = 'Choose a public GGUF; verify its hash and scan the new import' }
    [pscustomobject]@{ Number = 6; Action = 'Settings'; Section = 'Settings & API'; Emoji = '⚙'; Label = 'Engine settings'; Desc = 'Port, context, GPU layers, KV cache and API model name' }
    [pscustomobject]@{ Number = 7; Action = 'Api'; Section = 'Settings & API'; Emoji = '⇄'; Label = 'Client configuration / copy'; Desc = 'Display base URL, model name and request examples' }
    [pscustomobject]@{ Number = 8; Action = 'Logs'; Section = 'Local files'; Emoji = '≡'; Label = 'Recent server logs'; Desc = 'Inspect startup, model loading and errors' }
    [pscustomobject]@{ Number = 9; Action = 'Chat'; Section = 'Local files'; Emoji = '◉'; Label = 'Open browser chat'; Desc = 'Open the local UI only when explicitly selected' }
    [pscustomobject]@{ Number = 10; Action = 'Folder'; Section = 'Local files'; Emoji = '▣'; Label = 'Open portable folder'; Desc = 'Models, logs, settings and installation evidence' }
    [pscustomobject]@{ Number = 11; Action = 'Hardware'; Section = 'Settings & API'; Emoji = '◈'; Label = 'Hardware and model guidance'; Desc = 'Show detected hardware and indicative model requirements' }
    [pscustomobject]@{ Number = 12; Action = 'Documents'; Section = 'Local files'; Emoji = '▤'; Label = 'Document folder'; Desc = 'Experimental TXT, Markdown and DOCX tools' }
    [pscustomobject]@{ Number = 13; Action = 'Setup'; Section = 'Runtime'; Emoji = '◈'; Label = 'Setup / move to another PC'; Desc = 'Install selected engines, enable images or export a clean kit' }
)

# Print direct commands without needing an installed model or running server.
function Show-LLMHelp {
    Write-Host "`n  LLM PORTABLE / commands" -ForegroundColor Cyan
    foreach ($command in $commands) {
        Write-Host ('  -Action {0,-10} {1}' -f $command.Action, $command.Desc)
    }
    Write-Host '  -Action Status     Show process state; no HTTP probe or inference'
    Write-Host '  -Action Setup [-Component Status|Cpu|Cuda|Vision|Ocr|Repair|Flux|Ideogram|Enable|Disable|Export]'
    Write-Host '  -Action Setup -Component Export -Destination "D:\Portable Chat"'
    Write-Host '  -ModelPath <GGUF>  Relative to the portable root; external absolute paths stay external'
    Write-Host '  -Action Settings [-Backend cpu|cuda] [-Port N] [-ContextSize N] [-ModelAlias NAME] [-GpuLayers auto|all|N] [-CacheType f16|q8_0|q4_0]'
    Write-Host '  -Root <folder>     Use an installation on another drive'
    Write-Host '  -Help              Show this page'
}

if ($Help -or $Action -eq 'Help') { Show-LLMHelp; return }
$installationRoot = Resolve-LLMRoot -Root $Root

# Choose and persist one loadable entry file; Enter leaves the previous choice unchanged.
function Select-LLMMenuModel {
    Show-LLMHardwareGuidance -Root $installationRoot
    $models = @(Get-LLMModels -Root $installationRoot)
    if ($models.Count -eq 0) { throw 'No GGUF models found. Use Download, or copy your model into the models folder.' }
    Write-MenuSectionHeader 'Local GGUF models'
    for ($index = 0; $index -lt $models.Count; $index++) {
        Write-MenuNumber -Number ($index + 1)
        Write-Host $models[$index].Name -ForegroundColor White
        Write-Host ('        {0} GiB entry file / {1}' -f $models[$index].GiB, $models[$index].RelativePath) -ForegroundColor DarkGray
    }
    $answer = Read-Host '  Model number (Enter to cancel)'
    if ([string]::IsNullOrWhiteSpace($answer)) { return $false }
    $number = 0
    if (-not [int]::TryParse($answer, [ref]$number) -or $number -lt 1 -or $number -gt $models.Count) {
        throw 'Invalid model number.'
    }
    Set-LLMModel -Root $installationRoot -ModelPath $models[$number - 1].Path
    $modelDirectory = Split-Path -Parent $models[$number - 1].Path
    $projectors = @(Get-ChildItem -LiteralPath $modelDirectory -Filter 'mmproj*.gguf' -File | Sort-Object Name)
    if ($projectors.Count -gt 0) {
        $currentProjector = (Get-LLMSettings -Root $installationRoot).selected_projector
        if ($currentProjector) { Write-Host ('  Current projector: ' + $currentProjector) -ForegroundColor DarkGray }
        else { Write-Host '  No projector selected. Image input requires a matching projector.' -ForegroundColor Yellow }
        Write-Host '  Image projectors in this model folder:' -ForegroundColor Cyan
        for ($index = 0; $index -lt $projectors.Count; $index++) {
            Write-Host ('  {0}. {1}' -f ($index + 1), $projectors[$index].Name)
        }
        $suggestedProjector = 0
        if (-not $currentProjector -and $models[$number - 1].Name -eq 'Qwen3VL-8B-Instruct-Q4_K_M.gguf') {
            for ($index = 0; $index -lt $projectors.Count; $index++) {
                if ($projectors[$index].Name -eq 'mmproj-Qwen3VL-8B-Instruct-Q8_0.gguf') { $suggestedProjector = $index + 1; break }
            }
        }
        if ($suggestedProjector -gt 0) {
            $projectorAnswer = Read-Host ("  Projector number [$suggestedProjector, Q8_0] (0 for text only)")
            if ([string]::IsNullOrWhiteSpace($projectorAnswer)) { $projectorAnswer = [string]$suggestedProjector }
        }
        else {
            Write-Host '  Choose a matching projector, 0 for text only, or Enter to keep the current choice.' -ForegroundColor Yellow
            $projectorAnswer = Read-Host '  Projector number'
        }
        if (-not [string]::IsNullOrWhiteSpace($projectorAnswer)) {
            $projectorNumber = 0
            if (-not [int]::TryParse($projectorAnswer, [ref]$projectorNumber) -or
                $projectorNumber -lt 0 -or $projectorNumber -gt $projectors.Count) {
                throw 'Invalid projector number. The selected model has been saved.'
            }
            if ($projectorNumber -eq 0) { Set-LLMProjector -Root $installationRoot -ProjectorPath '' }
            else { Set-LLMProjector -Root $installationRoot -ProjectorPath $projectors[$projectorNumber - 1].FullName }
        }
    }
    Write-Host 'Selected for the next start. A running server keeps its current model until Restart.' -ForegroundColor Green
    return $true
}

# Edit a draft, keeping existing values on Enter and saving after explicit input.
function Edit-LLMMenuSettings {
    $settings = Get-LLMSettings -Root $installationRoot
    Write-MenuSectionHeader 'Engine settings / applied on next start'
    foreach ($field in @(
        @{ Name = 'port'; Label = 'Port (1024-65535)' }
        @{ Name = 'context_size'; Label = 'Context tokens (start small on 8 GB)' }
        @{ Name = 'model_alias'; Label = 'API model name' }
        @{ Name = 'runtime_backend'; Label = 'Backend (cpu = no GPU required; cuda = NVIDIA driver required)' }
        @{ Name = 'gpu_layers'; Label = 'GPU layers (auto, all, or a number; 0 = CPU)' }
        @{ Name = 'cache_type'; Label = 'KV cache (f16, q8_0, q4_0)' }
    )) {
        $value = Read-Host ('  {0} [{1}]' -f $field.Label, $settings.($field.Name))
        if (-not [string]::IsNullOrWhiteSpace($value)) { $settings.($field.Name) = $value.Trim() }
    }
    Save-LLMSettings -Root $installationRoot -Settings $settings
    Write-Host 'Settings saved. Restart the server to apply them.' -ForegroundColor Green
}

# Show current and next-start API configuration without contacting either endpoint.
function Show-LLMApi {
    $settings = Get-LLMSettings -Root $installationRoot
    $status = Get-LLMStatus -Root $installationRoot
    $apiPort = $settings.port
    $alias = $settings.model_alias
    if ($null -ne $status.Session) {
        $apiPort = $status.Session.port
        $alias = $status.Session.model_alias
    }
    $baseUrl = 'http://127.0.0.1:{0}/v1' -f $apiPort
    Write-MenuSectionHeader 'OpenAI-compatible client / Chat Completions'
    Write-Host ('  Base URL   ' + $baseUrl) -ForegroundColor Cyan
    Write-Host ('  Model      ' + $alias) -ForegroundColor White
    Write-Host '  API key    local (placeholder only; no real OpenAI key required)'
    Write-Host ('  Chat UI    http://127.0.0.1:{0}' -f $apiPort)
    Write-Host '  API readiness is not checked here. Read Logs for startup results.' -ForegroundColor DarkGray
    if ($null -ne $status.Session -and ($settings.port -ne $apiPort -or $settings.model_alias -ne $alias)) {
        Write-Host ('  After restart: http://127.0.0.1:{0}/v1 / {1}' -f $settings.port, $settings.model_alias) -ForegroundColor Yellow
    }
    Write-Host "`n  Request body:" -ForegroundColor Magenta
    @{ model = $alias; messages = @(@{ role = 'user'; content = 'Ciao!' }); max_tokens = 256; stream = $false } |
        ConvertTo-Json -Depth 5 | Write-Host
    if ($Action -eq 'Menu') {
        $answer = Read-Host '  Copy base URL to clipboard? [c / Enter to skip]'
        if ($answer -ieq 'c') { Set-Clipboard -Value $baseUrl; Write-Host '  Copied.' -ForegroundColor Green }
    }
}

# Read bounded log tails, including stderr when startup failed before its main log opened.
function Show-LLMLogs {
    $files = @(Get-ChildItem -LiteralPath (Join-Path $installationRoot 'logs') -Filter 'server-*.log' -File |
        Sort-Object LastWriteTime -Descending | Select-Object -First 3)
    if ($files.Count -eq 0) { Write-Host 'No server logs yet.' -ForegroundColor Yellow; return }
    foreach ($file in $files) {
        Write-MenuSectionHeader $file.Name
        Get-Content -LiteralPath $file.FullName -Tail 35
    }
}

# Route CLI commands and menu choices through the same handlers.
function Invoke-LLMAction {
    param([string]$Name)

    switch ($Name) {
        'Setup' {
            Import-Module (Join-Path $PSScriptRoot 'scripts\ChatSetup.psm1') -DisableNameChecking
            Invoke-ChatSetup -Root $installationRoot -Component $Component -Destination $Destination
        }
        'Start' {
            $settings = Get-LLMSettings -Root $installationRoot
            if (-not $ModelPath -and -not $settings.selected_model) {
                if ($Action -ne 'Menu') { throw 'Use -ModelPath or run -Action Select first.' }
                if (-not (Select-LLMMenuModel)) { return }
            }
            Start-PortableLLM -Root $installationRoot -ModelPath $ModelPath
        }
        'Stop' { Stop-PortableLLM -Root $installationRoot }
        'Restart' {
            $settings = Get-LLMSettings -Root $installationRoot
            $restartModel = $settings.selected_model
            if ($ModelPath) { $restartModel = $ModelPath }
            if (-not $restartModel) { throw 'Choose a model before restarting.' }
            $null = Get-LLMModelFile -Root $installationRoot -ModelPath $restartModel
            if ($settings.selected_projector -and $restartModel -eq $settings.selected_model) {
                $null = Get-LLMProjectorFile -Root $installationRoot -ProjectorPath $settings.selected_projector
            }
            if ($settings.documents_folder) {
                $null = Get-LLMDocumentsFolder -Root $installationRoot -Folder $settings.documents_folder
                if (-not (Test-Path -LiteralPath (Join-Path $installationRoot 'scripts\DocumentServer.ps1') -PathType Leaf)) {
                    throw 'Document server is missing.'
                }
            }
            Stop-PortableLLM -Root $installationRoot
            Start-PortableLLM -Root $installationRoot -ModelPath $restartModel
        }
        'Select' {
            if ($ModelPath) { Set-LLMModel -Root $installationRoot -ModelPath $ModelPath }
            else { $null = Select-LLMMenuModel }
        }
        'Download' { Invoke-LLMDownloader -Root $installationRoot }
        'Settings' {
            if ($Action -eq 'Menu') { Edit-LLMMenuSettings }
            else {
                $settings = Get-LLMSettings -Root $installationRoot
                $mapping = @{ Port = 'port'; ContextSize = 'context_size'; ModelAlias = 'model_alias'; GpuLayers = 'gpu_layers'; CacheType = 'cache_type'; Backend = 'runtime_backend' }
                foreach ($key in $mapping.Keys) {
                    if ($script:PSBoundParameters.ContainsKey($key)) { $settings.($mapping[$key]) = $script:PSBoundParameters[$key] }
                }
                Save-LLMSettings -Root $installationRoot -Settings $settings
                $settings
            }
        }
        'Hardware' { Show-LLMHardwareGuidance -Root $installationRoot }
        'Documents' {
            $settings = Get-LLMSettings -Root $installationRoot
            Write-MenuSectionHeader 'Experimental document tools / applied on next start'
            Write-Host '  The model may read direct .txt, .md and .docx files in the chosen folder.'
            Write-Host '  It may create new copies in that folder. Existing files are not overwritten.'
            Write-Host '  DOCX edits support one simple text paragraph per copy. This feature is untested.'
            Write-Host '  Files in subfolders are unavailable. The chosen folder must contain no junctions in its path.'
            if ($settings.documents_folder) { Write-Host ('  Current folder: ' + $settings.documents_folder) }
            else { Write-Host '  Current folder: disabled' }
            $folder = Read-Host '  Enter an existing folder path, 0 to disable, or Enter to cancel'
            if ([string]::IsNullOrWhiteSpace($folder)) { return }
            if ($folder -eq '0') { $settings.documents_folder = '' }
            else {
                $item = Get-Item -LiteralPath $folder -ErrorAction Stop
                if (-not $item.PSIsContainer) { throw 'Choose a folder.' }
                $ancestor = $item
                while ($null -ne $ancestor) {
                    if (($ancestor.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) { throw 'Choose a folder without junctions or symbolic links in its path.' }
                    $ancestor = $ancestor.Parent
                }
                if ($item.FullName.StartsWith(($installationRoot + '\'), [StringComparison]::OrdinalIgnoreCase)) {
                    $settings.documents_folder = $item.FullName.Substring($installationRoot.Length + 1)
                }
                else { $settings.documents_folder = $item.FullName }
            }
            Save-LLMSettings -Root $installationRoot -Settings $settings
            Write-Host '  Saved. Restart the server to apply the document folder choice.' -ForegroundColor Green
        }
        'Api' { Show-LLMApi }
        'Logs' { Show-LLMLogs }
        'Chat' {
            $status = Get-LLMStatus -Root $installationRoot
            if (-not $status.Running) { throw 'Start the server first.' }
            $settings = Get-LLMSettings -Root $installationRoot
            $chatPort = $settings.port
            if ($null -ne $status.Session) { $chatPort = $status.Session.port }
            Start-Process ('http://127.0.0.1:{0}' -f $chatPort)
        }
        'Folder' { Invoke-Item -LiteralPath $installationRoot }
        'Status' { Get-LLMStatus -Root $installationRoot | Format-List }
    }
}

if ($Action -ne 'Menu') { Invoke-LLMAction -Name $Action; return }

# Render a compact dashboard using the same MenuManager as the tools launcher.
while ($true) {
    Clear-Host
    $settings = Get-LLMSettings -Root $installationRoot
    $status = Get-LLMStatus -Root $installationRoot
    $width = Resolve-MenuConsoleWidth -Minimum 68 -Maximum 150 -Fallback 100
    Write-Host "`n  PORTABLE LOCAL CHAT" -ForegroundColor Cyan
    Write-Host '  Local models  |  Images  |  Documents' -ForegroundColor Magenta
    Write-Host ('  ' + $installationRoot) -ForegroundColor DarkGray
    Write-Host ''
    if ($status.Running) {
        Write-Host ('  RUNNING  |  PID ' + ($status.ProcessIds -join ', ')) -ForegroundColor Green
        if ($null -ne $status.Session) { Write-Host ('  Active model  ' + [IO.Path]::GetFileName([string]$status.Session.model)) -ForegroundColor White }
        Write-Host '  Loading status is available in Recent server logs.' -ForegroundColor DarkGray
    }
    else { Write-Host '  STOPPED  |  Server is not running' -ForegroundColor Yellow }
    $selected = '(choose a GGUF model)'
    if ($settings.selected_model) { $selected = [IO.Path]::GetFileName([string]$settings.selected_model) }
    Write-Host ('  Next model    ' + $selected) -ForegroundColor White
    if ($settings.selected_projector) { Write-Host ('  Next vision   ' + [IO.Path]::GetFileName([string]$settings.selected_projector)) -ForegroundColor White }
    if ($settings.creative_enabled) {
        $creative = Get-CreativeModelName -Model $settings.creative_model
        Write-Host ('  Next image    {0} at port {1}' -f $creative, ([int]$settings.port + 1)) -ForegroundColor Green
    }
    elseif (-not $settings.selected_model) { Write-Host '  New PC? Choose 13 for runtimes, models and optional PNG tools.' -ForegroundColor Cyan }
    if ($settings.documents_folder) { Write-Host ('  Documents     ' + $settings.documents_folder) -ForegroundColor Yellow }
    Write-Host ('  {0}  |  Port {1}  |  Context {2}  |  Cache {3}' -f $settings.runtime_backend.ToUpperInvariant(), $settings.port, $settings.context_size, $settings.cache_type) -ForegroundColor DarkGray

    foreach ($section in @('Runtime', 'Models', 'Settings & API', 'Local files')) {
        $color = 'Cyan'
        if ($section -eq 'Models') { $color = 'Magenta' }
        if ($section -eq 'Local files') { $color = 'Yellow' }
        Write-MenuCompactSectionHeader -Title $section -AccentColor $color -ConsoleWidth $width
        $items = @($commands | Where-Object { $_.Section -eq $section })
        if ($width -ge 120) {
            for ($index = 0; $index -lt $items.Count; $index += 2) {
                $right = $null
                if ($index + 1 -lt $items.Count) { $right = $items[$index + 1] }
                Write-MenuItemCompactPair -LeftItem $items[$index] -RightItem $right -LabelColor $color -ConsoleWidth $width
            }
        }
        else {
            foreach ($command in $items) {
                Write-MenuItemCompact -Number $command.Number -Emoji $command.Emoji -Label $command.Label -Desc $command.Desc -LabelColor $color -ConsoleWidth $width
            }
        }
    }
    Write-Host ''
    Write-MenuExitItem
    Write-Host '  Exit closes this menu; a started server stays running. Stop it before unplugging.' -ForegroundColor DarkGray
    $choice = Read-MenuChoice -Prompt 'Select option' -MaxIndex $commands.Count
    if ([string]::IsNullOrWhiteSpace($choice) -or $choice -eq '0') { return }
    $entry = $commands | Where-Object { [string]$_.Number -eq $choice } | Select-Object -First 1
    if ($null -eq $entry) { continue }
    try { Invoke-LLMAction -Name $entry.Action }
    catch { Write-Host ("`n  " + $_.Exception.Message) -ForegroundColor Red }
    Wait-ForEnter
}
