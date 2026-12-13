# File: ModelGuidance.psm1 | Date: 2026-12-13 | Author: Umberto Giacobbi
# Copyright (c) 2026 UmbertoGiacobbiDotBiz. All rights reserved.
# Proprietary. No disclosure outside UmbertoGiacobbiDotBiz without an explicit agreement.

Set-StrictMode -Version Latest

# Read system-reported information only. This does not start or evaluate a model.
function Show-LLMHardwareGuidance {
    param([Parameter(Mandatory)][string]$Root)

    $freeRam = $null
    $freeVram = @()
    $backend = ''
    try {
        $config = Get-Content -LiteralPath (Join-Path $Root 'settings.json') -Raw -ErrorAction Stop | ConvertFrom-Json
        $backend = [string]$config.runtime_backend
    }
    catch { }
    Write-Host ''
    Write-Host 'Hardware reported by Windows' -ForegroundColor Cyan
    try {
        $processors = @(Get-CimInstance -ClassName Win32_Processor -ErrorAction Stop)
        foreach ($processor in $processors) {
            Write-Host ('  CPU: {0}' -f $processor.Name.Trim())
        }
    }
    catch { Write-Host '  CPU: unavailable' }

    try {
        $system = Get-CimInstance -ClassName Win32_ComputerSystem -ErrorAction Stop
        $os = Get-CimInstance -ClassName Win32_OperatingSystem -ErrorAction Stop
        $totalRam = [math]::Round([double]$system.TotalPhysicalMemory / 1GB, 1)
        $freeRam = ([double]$os.FreePhysicalMemory * 1KB) / 1GB
        Write-Host ('  RAM: {0:N1} GiB total, {1:N1} GiB currently available' -f $totalRam, $freeRam)
    }
    catch { Write-Host '  RAM: unavailable' }

    try {
        $adapters = @(Get-CimInstance -ClassName Win32_VideoController -ErrorAction Stop)
        foreach ($adapter in $adapters) { Write-Host ('  GPU: {0}' -f $adapter.Name) }
        if ($adapters.Count -eq 0) { Write-Host '  GPU: none reported' }
    }
    catch { Write-Host '  GPU: unavailable' }

    # nvidia-smi reports real-time VRAM where installed with an NVIDIA driver.
    # Win32_VideoController.AdapterRAM can truncate modern GPUs, so do not use it.
    $reportedVram = $false
    $nvidia = Get-Command -Name 'nvidia-smi.exe' -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1
    if ($null -ne $nvidia) {
        try {
            $vramLines = @(& $nvidia.Source '--query-gpu=name,memory.total,memory.free' '--format=csv,noheader,nounits' 2>$null)
            if ($LASTEXITCODE -eq 0) {
                foreach ($line in $vramLines) {
                    if ($line -match '^\s*(.+?),\s*(\d+),\s*(\d+)\s*$') {
                        Write-Host ('  NVIDIA VRAM ({0}): {1:N1} GiB total, {2:N1} GiB currently free' -f $Matches[1], ([double]$Matches[2] / 1024), ([double]$Matches[3] / 1024))
                        $freeVram += ([double]$Matches[3] / 1024)
                        $reportedVram = $true
                    }
                }
            }
        }
        catch { }
    }
    if (-not $reportedVram) { Write-Host '  Free GPU memory: unavailable. CPU mode remains available.' }

    try {
        $rootPath = (Resolve-Path -LiteralPath $Root -ErrorAction Stop).ProviderPath
        $driveRoot = [IO.Path]::GetPathRoot($rootPath)
        $drive = [IO.DriveInfo]::new($driveRoot)
        Write-Host ('  Portable folder drive {0}: {1:N1} GiB free' -f $driveRoot, ($drive.AvailableFreeSpace / 1GB))
    }
    catch { Write-Host '  Portable folder free space: unavailable' }

    Write-Host ''
    Write-Host 'Model guide' -ForegroundColor Cyan
    if ($backend -in @('cpu', 'cuda')) { Write-Host ('  Selected backend: {0}' -f $backend) }
    else { Write-Host '  Selected backend: unavailable' }
    Write-Host '  SmolLM2 135M: very small text model for basic experimentation.'
    Write-Host '  SmolLM2 1.7B Instruct: small text model, primarily English. Q4_K_M: 1.06 GB on disk.'
    Write-Host '  Gemma 3 1B Instruct: small text model, subject to Gemma terms. Q4_K_M: 0.806 GB on disk.'
    Write-Host '  Qwen3 0.6B: small text model. Qwen3 4B: more capable, with higher memory use.'
    Write-Host '  Qwen3 8B: larger text model for more demanding requests.'
    Write-Host '  Qwen2.5-VL 3B Instruct: smaller image-understanding option.'
    Write-Host '    Example files: Q4_K_M model 1.93 GB plus Q8 projector 0.845 GB.'
    Write-Host '  Gemma 3 4B Instruct: another image-understanding option, subject to Gemma terms.'
    Write-Host '    Example files: Q4_K_M model 2.49 GB plus F16 projector 0.851 GB.'
    Write-Host '  Qwen3-VL 8B Instruct: candidate for understanding images and scanned pages.'
    Write-Host '    Example files: Q4_K_M model 5.03 GB plus Q8_0 projector 0.752 GB on disk.'
    Write-Host '  Qwen3.5 9B: candidate for images and documents on a 16 GB GPU.'
    Write-Host '    Example files: Q4_K_M 5.83 GB plus F16 projector 0.918 GB on disk.'
    Write-Host '  Qwen3.8 27B: larger model for images and documents.'
    Write-Host '    Example files: Q4_K_M 19.4 GB plus Q8_0 projector 0.629 GB on disk.'
    Write-Host '    A 16 GB GPU cannot hold these files entirely. CUDA and CPU layer sharing'
    Write-Host '    may be possible with sufficient RAM, with slower inference. Fit is unverified.'
    Write-Host '  Qwen3.5 35B-A3B MoE: text and images, 35B total / 3B active parameters.'
    Write-Host '    Example files: Q4_K_M 22.0 GB plus F16 projector 0.899 GB on disk.'
    Write-Host '    All model weights still need memory. On a 16 GB GPU, use CUDA and CPU'
    Write-Host '    layer sharing or CPU mode; speed and fit on this computer are unverified.'
    Write-Host '  Qwen3.5 and Qwen3.8 compatibility with this bundled runtime is unverified.'
    Write-Host '  Each vision model needs its matching projector for images.'
    # A rough planning margin, not a measured model requirement. Workloads vary.
    if ($backend -eq 'cpu' -and $null -ne $freeRam) {
        if ($freeRam -ge 10) {
            Write-Host '  Vision 8B on CPU: available RAM suggests a plausible starting point.'
        }
        else {
            Write-Host '  Vision 8B on CPU: less than 10 GiB RAM free; a smaller vision model may be more practical.'
        }
    }
    elseif ($backend -eq 'cuda' -and $freeVram.Count -eq 1 -and $null -ne $freeRam) {
        if ($freeVram[0] -ge 8 -and $freeRam -ge 4) {
            Write-Host '  Vision 8B on CUDA: available GPU memory suggests a plausible starting point.'
        }
        else {
            Write-Host '  Vision 8B on CUDA: free memory is limited; use a smaller model or consider CPU mode.'
        }
    }
    else {
        Write-Host '  Vision 8B fit cannot be estimated from the available hardware information.'
    }
    Write-Host '  This rough guidance assumes one GPU and modest context and image sizes.'
    Write-Host '  Model file size is not total memory use. Context, images and other applications'
    Write-Host '  need additional RAM or VRAM. CPU inference can be slower than GPU inference.'
    Write-Host '  Availability, speed, model quality and fit have not been measured here.'
    Write-Host '  Reading an image does not by itself enable editing or generating documents.'
    Write-Host ''
}

Export-ModuleMember -Function Show-LLMHardwareGuidance
