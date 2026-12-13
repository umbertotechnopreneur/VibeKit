# File: ChatSetup.psm1 | Date: 2026-12-13 | Author: Umberto Giacobbi
# Copyright (c) 2026 UmbertoGiacobbiDotBiz. All rights reserved.
# Proprietary. No disclosure outside UmbertoGiacobbiDotBiz without an explicit agreement.

Set-StrictMode -Version Latest
foreach ($module in @('PortableLLM', 'PortableSetup', 'Creative', 'ModelGuidance')) {
    Import-Module (Join-Path $PSScriptRoot "$module.psm1") -Scope Local -DisableNameChecking -ErrorAction Stop
}

function Get-SetupFileState {
    param([string]$Root, [string[]]$Files)

    $found = 0
    foreach ($relative in $Files) {
        if ([IO.File]::Exists((Join-Path $Root $relative))) { $found++ }
    }
    if ($found -eq 0) { return 'Missing' }
    if ($found -lt $Files.Count) { return 'Incomplete' }
    return 'Present'
}

function Get-SetupSelection {
    param([string]$Root, [string]$Reference)

    if ([string]::IsNullOrWhiteSpace($Reference)) { return 'None selected' }
    $name = [IO.Path]::GetFileName($Reference)
    if (-not [IO.Path]::IsPathRooted($Reference)) { $Reference = Join-Path $Root $Reference }
    if (-not [IO.File]::Exists($Reference)) { return "Missing file - $name" }
    return $name
}

function Show-ChatSetupHardware {
    param([string]$Root)

    try {
        $cpu = Get-CimInstance -ClassName Win32_Processor -ErrorAction Stop | Select-Object -First 1
        $os = Get-CimInstance -ClassName Win32_OperatingSystem -ErrorAction Stop
        Write-Host ('  CPU              {0}' -f $cpu.Name.Trim())
        Write-Host ('  RAM              {0:N1} GiB free of {1:N1} GiB' -f ($os.FreePhysicalMemory * 1KB / 1GB), ($os.TotalVisibleMemorySize * 1KB / 1GB))
    }
    catch { Write-Host '  CPU and RAM      Unavailable' }
    try {
        $gpus = @(Get-CimInstance -ClassName Win32_VideoController -ErrorAction Stop)
        foreach ($gpu in $gpus) { Write-Host ('  GPU              {0}' -f $gpu.Name) }
        if ($gpus.Count -eq 0) { Write-Host '  GPU              None reported' }
    }
    catch { Write-Host '  GPU              Unavailable' }
    try {
        $drive = [IO.DriveInfo]::new([IO.Path]::GetPathRoot($Root))
        Write-Host ('  Free storage     {0:N1} GiB on {1}' -f ($drive.AvailableFreeSpace / 1GB), $drive.Name)
    }
    catch { Write-Host '  Free storage     Unavailable' }
}

function Get-SetupCreativeBackends {
    param([string]$Root, [string]$Model)
    foreach ($backend in @('cpu','cuda')) {
        try {
            $null = Get-CreativePaths -Root $Root -Backend $backend -Model $Model
            $backend.ToUpperInvariant()
        }
        catch { continue }
    }
}

function Show-ChatSetupStatus {
    param([string]$Root, [switch]$Hardware)

    $settings = Get-LLMSettings -Root $Root
    $worker = Get-CreativeStatus -Root $Root
    $server = @('llama-server.exe','llama-server-impl.dll','llama.dll','ggml.dll','ggml-cpu-x64.dll')
    $cuda = $server + @('ggml-cuda.dll','cublas64_12.dll','cublasLt64_12.dll','cudart64_12.dll')
    $repair = @('ort.js','ort-wasm-simd-threaded.wasm','lama.onnx')
    $flux = @(Get-SetupCreativeBackends $Root 'flux')
    $ideogram = @(Get-SetupCreativeBackends $Root 'ideogram')
    $name = Get-CreativeModelName -Model $settings.creative_model
    $next = if ($settings.creative_enabled) { $name } else { "Disabled ($name selected)" }
    $live = if ($worker.Running) {
        "$(Get-CreativeModelName -Model $worker.Model) on $($worker.Backend) at 127.0.0.1:$($worker.Port)"
    } else { 'Stopped' }
    $rows = [ordered]@{
        'Web editor' = Get-SetupFileState $Root @('artifacts\web-ui\index.html')
        'CPU runtime' = Get-SetupFileState (Join-Path $Root 'runtime\cpu') $server
        'CUDA runtime' = Get-SetupFileState (Join-Path $Root 'runtime') $cuda
        'Chat backend' = $settings.runtime_backend.ToUpperInvariant()
        'Chat model' = Get-SetupSelection $Root $settings.selected_model
        'Image projector' = Get-SetupSelection $Root $settings.selected_projector
        'LaMa repair' = Get-SetupFileState (Join-Path $Root 'artifacts\web-ui\repair') $repair
        'PP-OCRv5 Latin' = Get-SetupFileState (Join-Path $Root 'artifacts\web-ui\ocr') @('det.onnx','rec.onnx','dict.json','ort.js','ort-wasm-simd-threaded.wasm')
        'FLUX files' = if ($flux) { $flux -join ', ' } else { 'Missing or incomplete' }
        'Ideogram files' = if ($ideogram) { $ideogram -join ', ' } else { 'Missing or incomplete' }
        'Creative model' = $next
        'Image service' = $live
    }

    Write-Host ''
    Write-Host 'Portable chat / setup' -ForegroundColor Cyan
    Write-Host ('  ' + $Root)
    if ($Hardware) { Show-ChatSetupHardware -Root $Root }
    Write-Host ''
    foreach ($row in $rows.GetEnumerator()) {
        Write-Host ('  {0,-17}{1}' -f $row.Key, $row.Value)
    }
    $available = if ($settings.creative_model -eq 'ideogram') { $ideogram } else { $flux }
    if ($settings.creative_enabled -and $settings.runtime_backend -notin $available) {
        Write-Host "  $name is missing files for $($settings.runtime_backend)." -ForegroundColor Yellow
    }
    Write-Host ''
}

function Invoke-SetupInstaller {
    param([string]$Root, [string]$ScriptName, [string[]]$Arguments = @())

    # Isolate installer prompts and exit codes from the parent console.
    $shell = Join-Path $env:WINDIR 'System32\WindowsPowerShell\v1.0\powershell.exe'
    $scriptFile = Join-Path $Root "scripts\$ScriptName"
    if (-not [IO.File]::Exists($scriptFile)) { throw "Missing installer: $scriptFile" }
    & $shell -NoLogo -NoProfile -ExecutionPolicy Bypass -File $scriptFile @Arguments
    if ($LASTEXITCODE -ne 0) { throw "$ScriptName stopped with exit code $LASTEXITCODE." }
}

function Set-ChatImageService {
    param([string]$Root, [bool]$Enabled, [ValidateSet('flux','ideogram')][string]$Model)

    $settings = Get-LLMSettings -Root $Root
    if (-not $Model) { $Model = $settings.creative_model }
    if ($Enabled) {
        if ([int]$settings.port -gt 65534) { throw 'The creative model uses the next port. Set the chat port between 1024 and 65534.' }
        $null = Get-CreativePaths -Root $Root -Backend $settings.runtime_backend -Model $Model
    }
    try {
        if ($settings.creative_enabled -ne $Enabled -or $settings.creative_model -ne $Model) {
            $settings.creative_enabled = $Enabled
            $settings.creative_model = $Model
            Save-LLMSettings -Root $Root -Settings $settings
        }
    }
    finally {
        # Honor a stop even if the settings file is read-only.
        if (-not $Enabled) { Stop-CreativeServer -Root $Root }
    }
    if ($Enabled) {
        $name = Get-CreativeModelName -Model $Model
        Write-Host "$name will start with the next chat session on 127.0.0.1:$([int]$settings.port + 1)." -ForegroundColor Green
        Write-Host 'Restart chat when you are ready to apply the change.'
    }
    else {
        Write-Host 'Image service disabled.' -ForegroundColor Green
    }
}

function Select-ChatImageModel {
    param([string]$Root, [ValidateSet('flux','ideogram')][string]$Model)
    $settings = Get-LLMSettings -Root $Root
    $name = Get-CreativeModelName -Model $Model
    if ($settings.creative_enabled -and $settings.creative_model -eq $Model) {
        Write-Host "$name is selected." -ForegroundColor Green
        return
    }
    if ((Read-Host "Type YES to use $name on the next chat start [keep current selection]") -ceq 'YES') {
        Set-ChatImageService -Root $Root -Enabled $true -Model $Model
    }
}

function Show-IdeogramSetup {
    param([string]$Root)
    $backend = (Get-LLMSettings -Root $Root).runtime_backend
    $paths = Get-CreativePaths -Root $Root -Backend $backend -Model ideogram -AllowMissing
    Write-Host "Ideogram 4.6 Dev ($backend)" -ForegroundColor Cyan
    $missing = $false
    foreach ($component in $paths.PSObject.Properties) {
        $state = if ([IO.File]::Exists($component.Value)) { 'Present' } else { $missing = $true; 'Missing' }
        Write-Host ('  {0,-10} {1,-8} {2}' -f $component.Name, $state, $component.Value)
    }
    if ($missing) {
        Write-Host '  Use a Windows x64 stable-diffusion.cpp release with Ideogram 4.6 support (2026-12-10 or newer).'
        Write-Host '  Runtime     https://github.com/leejet/stable-diffusion.cpp/releases'
        Write-Host '  Model       https://huggingface.co/ideogram-ai/Ideogram-4.6-dev'
        Write-Host '  GGUF        https://huggingface.co/leejet/Ideogram-4.6-dev-GGUF'
        Write-Host '  Encoder     https://huggingface.co/Qwen/Qwen3-VL-8B-Instruct-GGUF'
        Write-Host '  See the Ideogram section in README.md for file placement and the VAE.'
        return
    }
    Select-ChatImageModel -Root $Root -Model ideogram
}

function Show-ChatSetupMenu {
    param([string]$Root)

    $actions = @('Cpu','Cuda','Vision','Repair','Flux','Enable','Disable','Export','Ocr','Ideogram')
    $first = $true
    while ($true) {
        Show-ChatSetupStatus -Root $Root -Hardware:$first
        $first = $false
        Write-Host '  Chat and image understanding' -ForegroundColor Cyan
        Write-Host '  1  CPU runtime       Default for Windows x64'
        Write-Host '  2  CUDA runtime      For a compatible NVIDIA driver'
        Write-Host '  3  Vision model      Download a GGUF and its matching projector'
        Write-Host ''
        Write-Host '  Optional image tools' -ForegroundColor Cyan
        Write-Host '  4  LaMa repair       Fill a selected area using nearby pixels'
        Write-Host '  5  FLUX.2 Klein      Install or select the local model'
        Write-Host '  6  Enable images     Start the selected model with the next chat session'
        Write-Host '  7  Disable images    Stop the image service'
        Write-Host ''
        Write-Host '  8  Export a clean kit to a new folder'
        Write-Host '  9  PP-OCRv5 Latin    Read printed text locally, including Italian and Vietnamese'
        Write-Host ' 10  Ideogram 4.6 Dev  Show required files or select the local model'
        Write-Host '  H  Hardware and model guidance     0  Back'
        $choice = Read-Host 'Choose a component [0]'
        if ([string]::IsNullOrWhiteSpace($choice) -or $choice -eq '0') { return }
        try {
            if ($choice -eq 'H') { Show-LLMHardwareGuidance -Root $Root }
            elseif ($choice -match '^(?:[1-9]|10)$') {
                $action = $actions[[int]$choice - 1]
                $folder = ''
                if ($action -eq 'Export') {
                    $folder = (Read-Host 'New folder path [Enter to cancel]').Trim().Trim('"')
                    if (-not $folder) { continue }
                }
                Invoke-ChatSetup -Root $Root -Component $action -Destination $folder
            }
            else { Write-Host 'Choose a number from 0 to 10 or H.' -ForegroundColor Yellow; continue }
        }
        catch { Write-Host $_.Exception.Message -ForegroundColor Red }
        $null = Read-Host 'Press Enter to return to setup'
    }
}

function Invoke-ChatSetup {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)][string]$Root,
        [ValidateSet('Menu','Status','Cpu','Cuda','Vision','Repair','Flux','Ideogram','Enable','Disable','Export','Ocr')]
        [string]$Component = 'Menu',
        [string]$Destination = ''
    )

    $ErrorActionPreference = 'Stop'
    $Root = Resolve-LLMRoot -Root $Root
    switch ($Component) {
        'Menu' { Show-ChatSetupMenu -Root $Root }
        'Status' {
            Show-ChatSetupStatus -Root $Root -Hardware
            Write-Host '  File presence only. Setup status does not start models or contact a server.'
            Write-Host '  For a new kit, install a runtime, download a model and choose it with -Action Select.'
        }
        { $_ -in @('Cpu','Cuda') } {
            $backend = $Component.ToLowerInvariant()
            Install-ChatRuntime -Root $Root -Backend $backend
            $exe = if ($backend -eq 'cpu') { 'runtime\cpu\llama-server.exe' } else { 'runtime\llama-server.exe' }
            if ([IO.File]::Exists((Join-Path $Root $exe)) -and (Get-LLMSettings -Root $Root).runtime_backend -ne $backend) {
                Write-Host "Select this backend with LLM.cmd -Action Settings -Backend $backend"
            }
        }
        'Vision' {
            Write-Host 'For PNG artwork, choose 4 for Qwen3-VL 8B Instruct.' -ForegroundColor Cyan
            Write-Host 'The defaults pair a Q4_K_M model with a Q8_0 projector (about 5.8 GB).'
            Write-Host 'For less memory, choose 5 for Gemma 3 4B or 6 for Qwen2.5-VL 3B Instruct.'
            Write-Host 'Attach an image in chat and describe the change. OCR reads text and the creative model handles visual changes.'
            Write-Host 'After downloading, run LLM.cmd -Action Select and choose both files.'
            Invoke-LLMDownloader -Root $Root
        }
        'Repair' { Invoke-SetupInstaller -Root $Root -ScriptName 'Install-Repair.ps1' }
        'Ocr' { Invoke-SetupInstaller -Root $Root -ScriptName 'Install-Ocr.ps1' }
        'Flux' {
            $backend = (Get-LLMSettings -Root $Root).runtime_backend
            Write-Host "FLUX.2 Klein uses the selected chat backend ($backend)." -ForegroundColor Cyan
            $present = $false
            try { $null = Get-CreativePaths -Root $Root -Backend $backend; $present = $true }
            catch { $present = $false }
            if ($present) {
                Write-Host 'The required FLUX files are already present. No download needed.'
            }
            else {
                Invoke-SetupInstaller -Root $Root -ScriptName 'Install-Creative.ps1' -Arguments @('-Backend', $backend)
                try { $null = Get-CreativePaths -Root $Root -Backend $backend }
                catch { Write-Host "FLUX for $backend is unavailable. Settings unchanged." -ForegroundColor Yellow; return }
            }
            Select-ChatImageModel -Root $Root -Model flux
        }
        'Ideogram' { Show-IdeogramSetup -Root $Root }
        'Enable' { Set-ChatImageService -Root $Root -Enabled $true }
        'Disable' { Set-ChatImageService -Root $Root -Enabled $false }
        'Export' {
            if ([string]::IsNullOrWhiteSpace($Destination)) { throw 'Supply -Destination with a new folder path.' }
            New-PortableChatKit -Root $Root -Destination $Destination
        }
    }
}

Export-ModuleMember -Function Invoke-ChatSetup
