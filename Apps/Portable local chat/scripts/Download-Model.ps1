# File: Download-Model.ps1 | Date: 2026-10-27 | Author: Umberto Giacobbi
# Copyright (c) 2026 UmbertoGiacobbiDotBiz. All rights reserved.
# Proprietary. No disclosure outside UmbertoGiacobbiDotBiz without an explicit agreement.

[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

try {
    $root = Split-Path -Parent $PSScriptRoot
    Import-Module (Join-Path $PSScriptRoot 'ModelGuidance.psm1') -Force -DisableNameChecking
    Show-LLMHardwareGuidance -Root $root
    [Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
    Write-Host '1. Qwen3 4B - text chat and instructions, lower memory requirements'
    Write-Host '2. Qwen3 8B - text chat and instructions, larger model'
    Write-Host '3. Another public Hugging Face GGUF repository'
    Write-Host '4. Qwen3-VL 8B Instruct - text and image understanding, requires a matching image projector'
    Write-Host '5. Gemma 3 4B - text and images, model license and terms apply'
    Write-Host '6. Qwen2.5-VL 3B - text and images, smaller vision model'
    Write-Host '7. Gemma 3 1B - lightweight text chat, Gemma model terms apply'
    Write-Host '8. SmolLM2 1.7B Instruct - lightweight text chat, primarily English'
    Write-Host '9. Qwen3.5 9B - text and images, candidate for 16 GB GPUs'
    Write-Host '10. Qwen3.8 27B - text and images, larger memory requirement'
    Write-Host '11. Qwen3.5 35B-A3B MoE - text and images, CPU/GPU sharing likely needed'
    Write-Host 'Qwen3.5 and Qwen3.8 compatibility with this runtime has not been verified.'
    Write-Host 'The size and capability notes are estimates. Actual speed and quality depend on hardware and workload.'
    $choice = Read-Host 'Choice [4] (0 to cancel)'
    if ([string]::IsNullOrWhiteSpace($choice)) { $choice = '4' }
    switch ($choice) {
        '1' { $repository = 'Qwen/Qwen3-4B-GGUF' }
        '2' { $repository = 'Qwen/Qwen3-8B-GGUF' }
        '3' { $repository = Read-Host 'Repository, for example Qwen/Qwen3-8B-GGUF' }
        '4' { $repository = 'Qwen/Qwen3-VL-8B-Instruct-GGUF' }
        '5' { $repository = 'ggml-org/gemma-3-4b-it-GGUF' }
        '6' { $repository = 'ggml-org/Qwen2.5-VL-3B-Instruct-GGUF' }
        '7' { $repository = 'ggml-org/gemma-3-1b-it-GGUF' }
        '8' { $repository = 'HuggingFaceTB/SmolLM2-1.7B-Instruct-GGUF' }
        '9' { $repository = 'William-WSDS/Qwen3.5-9B-GGUF' }
        '10' { $repository = 'ggml-org/Qwen3.8-27B-GGUF' }
        '11' { $repository = 'unsloth/Qwen3.5-35B-A3B-GGUF' }
        '0' { exit 0 }
        default { throw 'Invalid choice.' }
    }
    if ($repository -notmatch '^[A-Za-z0-9_.-]+/[A-Za-z0-9_.-]+$') { throw 'Use an owner/repository identifier.' }

    # Pin downloads to the exact repository revision returned by Hugging Face.
    $metadata = Invoke-RestMethod -Uri ('https://huggingface.co/api/models/' + $repository + '?blobs=true') -TimeoutSec 30
    if ($metadata.sha -notmatch '^[0-9a-f]{40}$') { throw 'The repository revision is missing or invalid.' }
    $files = @($metadata.siblings | Where-Object {
        $_.rfilename -match '^[A-Za-z0-9._-]+\.gguf$' -and
        $_.rfilename -notmatch '^(mmproj|mtp-|dflash-)' -and
        ($_.rfilename -notmatch '-\d{5}-of-\d{5}\.gguf$' -or $_.rfilename -match '-00001-of-\d{5}\.gguf$')
    } | Sort-Object rfilename)
    if ($files.Count -eq 0) { throw 'No supported top-level GGUF files found. Download manually into models instead.' }
    for ($index = 0; $index -lt $files.Count; $index++) {
        Write-Host ('{0}. {1}' -f ($index + 1), $files[$index].rfilename)
    }
    $defaultModelNumber = 0
    $suggestedModels = @{
        'Qwen/Qwen3-VL-8B-Instruct-GGUF' = 'Qwen3VL-8B-Instruct-Q4_K_M.gguf'
        'ggml-org/gemma-3-4b-it-GGUF' = 'gemma-3-4b-it-Q4_K_M.gguf'
        'ggml-org/Qwen2.5-VL-3B-Instruct-GGUF' = 'Qwen2.5-VL-3B-Instruct-Q4_K_M.gguf'
        'ggml-org/gemma-3-1b-it-GGUF' = 'gemma-3-1b-it-Q4_K_M.gguf'
        'HuggingFaceTB/SmolLM2-1.7B-Instruct-GGUF' = 'smollm2-1.7b-instruct-q4_k_m.gguf'
        'William-WSDS/Qwen3.5-9B-GGUF' = 'Qwen3.5-9B-Q4_K_M.gguf'
        'ggml-org/Qwen3.8-27B-GGUF' = 'Qwen3.8-27B-Q4_K_M.gguf'
        'unsloth/Qwen3.5-35B-A3B-GGUF' = 'Qwen3.5-35B-A3B-Q4_K_M.gguf'
    }
    if ($suggestedModels.ContainsKey($repository)) {
        for ($index = 0; $index -lt $files.Count; $index++) {
            if ($files[$index].rfilename -eq $suggestedModels[$repository]) { $defaultModelNumber = $index + 1; break }
        }
    }
    if ($defaultModelNumber -gt 0) {
        $answer = Read-Host ("File number [$defaultModelNumber, Q4_K_M] (0 to cancel)")
        if ([string]::IsNullOrWhiteSpace($answer)) { $answer = [string]$defaultModelNumber }
    }
    else { $answer = Read-Host 'File number (Q4_K_M is a practical starting point; Enter to cancel)' }
    if ([string]::IsNullOrWhiteSpace($answer) -or $answer -eq '0') { exit 0 }
    $selection = 0
    if (-not [int]::TryParse($answer, [ref]$selection) -or $selection -lt 1 -or $selection -gt $files.Count) {
        throw 'Invalid file number.'
    }
    $selected = $files[$selection - 1]
    $downloads = @($selected)

    # Retrieve all shards of a split model before exposing it to the launcher.
    if ($selected.rfilename -match '^(.*)-00001-of-(\d{5})\.gguf$') {
        $baseName = $Matches[1]
        $shardCount = [int]$Matches[2]
        $pattern = '^' + [regex]::Escape($baseName) + '-\d{5}-of-' + ('{0:D5}' -f $shardCount) + '\.gguf$'
        $downloads = @($metadata.siblings | Where-Object { $_.rfilename -match $pattern } | Sort-Object rfilename)
        if ($downloads.Count -ne $shardCount) { throw 'The repository does not contain all model shards.' }
    }

    # Vision models require a compatible projector from the same model release.
    $projectors = @($metadata.siblings | Where-Object {
        $_.rfilename -match '^mmproj[A-Za-z0-9._-]*\.gguf$'
    } | Sort-Object rfilename)
    if ($projectors.Count -gt 0) {
        Write-Host 'Available image projectors in this repository:'
        for ($index = 0; $index -lt $projectors.Count; $index++) {
            Write-Host ('{0}. {1}' -f ($index + 1), $projectors[$index].rfilename)
        }
        $defaultProjectorNumber = 0
        $suggestedProjectors = @{
            'Qwen/Qwen3-VL-8B-Instruct-GGUF' = 'mmproj-Qwen3VL-8B-Instruct-Q8_0.gguf'
            'ggml-org/gemma-3-4b-it-GGUF' = 'mmproj-model-f16.gguf'
            'ggml-org/Qwen2.5-VL-3B-Instruct-GGUF' = 'mmproj-Qwen2.5-VL-3B-Instruct-Q8_0.gguf'
            'William-WSDS/Qwen3.5-9B-GGUF' = 'mmproj-Qwen3.5-9B-F16.gguf'
            'ggml-org/Qwen3.8-27B-GGUF' = 'mmproj-Qwen3.8-27B-Q8_0.gguf'
            'unsloth/Qwen3.5-35B-A3B-GGUF' = 'mmproj-F16.gguf'
        }
        if ($suggestedProjectors.ContainsKey($repository) -and $selected.rfilename -eq $suggestedModels[$repository]) {
            for ($index = 0; $index -lt $projectors.Count; $index++) {
                if ($projectors[$index].rfilename -eq $suggestedProjectors[$repository]) { $defaultProjectorNumber = $index + 1; break }
            }
        }
        if ($defaultProjectorNumber -gt 0) {
            $projectorAnswer = Read-Host ("Projector number [$defaultProjectorNumber, $($suggestedProjectors[$repository])] (0 for text only)")
            if ([string]::IsNullOrWhiteSpace($projectorAnswer)) { $projectorAnswer = [string]$defaultProjectorNumber }
            if ($projectorAnswer -eq '0') { $projectorAnswer = '' }
        }
        else { $projectorAnswer = Read-Host 'Projector number (Enter for text only; choose one compatible with the model)' }
        if (-not [string]::IsNullOrWhiteSpace($projectorAnswer)) {
            $projectorSelection = 0
            if (-not [int]::TryParse($projectorAnswer, [ref]$projectorSelection) -or
                $projectorSelection -lt 1 -or $projectorSelection -gt $projectors.Count) {
                throw 'Invalid projector number.'
            }
            $downloads += $projectors[$projectorSelection - 1]
        }
    }

    Write-Host 'The selected files will be downloaded, checked against their published SHA256, and scanned with Microsoft Defender.'
    Write-Host 'The import is stored inside this portable folder.'
    if ((Read-Host 'Authorize this model import and targeted Defender scan? Type YES to continue') -cne 'YES') {
        Write-Host 'Import cancelled.'
        exit 0
    }

    # Reuse a clean import only while its pinned revision and actual file hashes match.
    foreach ($manifest in @(Get-ChildItem -LiteralPath (Join-Path $root 'models') -Filter 'source.json' -File -Recurse)) {
        try {
            $existing = Get-Content -LiteralPath $manifest.FullName -Raw | ConvertFrom-Json
            if ($existing.repository -ne $repository -or $existing.revision -ne $metadata.sha -or
                $existing.defender_exit_code -ne 0 -or
                -not (Test-Path -LiteralPath (Join-Path $manifest.DirectoryName 'defender-scan.txt') -PathType Leaf)) { continue }
            $unchanged = $true
            foreach ($file in $downloads) {
                $evidence = @($existing.files | Where-Object { $_.name -eq $file.rfilename -and $_.sha256 -eq $file.lfs.sha256 })
                $installedFile = Join-Path $manifest.DirectoryName $file.rfilename
                if ($evidence.Count -ne 1 -or -not (Test-Path -LiteralPath $installedFile -PathType Leaf)) { $unchanged = $false; break }
                if ((Get-FileHash -LiteralPath $installedFile -Algorithm SHA256).Hash -ine $evidence[0].sha256) { $unchanged = $false; break }
            }
            if ($unchanged) {
                Write-Host ('Already installed and unchanged: ' + $manifest.DirectoryName) -ForegroundColor Green
                Write-Host 'Existing first-import scan evidence reused. No repeat download or scan.'
                exit 0
            }
        }
        catch { continue } # Unrelated or incomplete manifests cannot certify an import.
    }

    $importName = 'model-' + [guid]::NewGuid().ToString('N')
    $staging = Join-Path $root ('downloads\' + $importName)
    [void][IO.Directory]::CreateDirectory($staging)
    $records = @()
    foreach ($file in $downloads) {
        if ($file.rfilename -notmatch '^[A-Za-z0-9._-]+\.gguf$') { throw 'Unsupported model filename.' }
        $lfsProperty = $file.PSObject.Properties['lfs']
        if ($null -eq $lfsProperty -or $null -eq $lfsProperty.Value) { throw 'Hugging Face did not provide a SHA256 for this model.' }
        $expectedHash = [string]$file.lfs.sha256
        if ($expectedHash -notmatch '^[0-9a-f]{64}$') { throw 'The model SHA256 is missing or invalid.' }
        $url = 'https://huggingface.co/' + $repository + '/resolve/' + $metadata.sha + '/' + [Uri]::EscapeDataString($file.rfilename)
        $destination = Join-Path $staging $file.rfilename
        Write-Host ('Downloading ' + $file.rfilename)
        & curl.exe --fail --location --retry 3 --connect-timeout 20 --progress-bar --output $destination $url
        if ($LASTEXITCODE -ne 0) { throw 'Download failed. Partial files remain in downloads for inspection.' }
        $actualHash = (Get-FileHash -LiteralPath $destination -Algorithm SHA256).Hash.ToLowerInvariant()
        if ($actualHash -ne $expectedHash) { throw 'Model SHA256 mismatch. The model has not been installed.' }
        $records += [ordered]@{ name=$file.rfilename; url=$url; sha256=$actualHash }
    }

    # Scan only this new import once; normal server starts never run a scan.
    $defender = Join-Path $env:ProgramFiles 'Windows Defender\MpCmdRun.exe'
    if (-not (Test-Path -LiteralPath $defender)) { throw 'Microsoft Defender is unavailable. The import remains staged.' }
    $status = Get-MpComputerStatus
    if (-not $status.AntivirusEnabled -or -not $status.AMServiceEnabled) { throw 'Microsoft Defender is disabled. The import remains staged.' }
    & $defender -Scan -ScanType 3 -File $staging -DisableRemediation 2>&1 |
        Tee-Object -FilePath (Join-Path $staging 'defender-scan.txt')
    if ($LASTEXITCODE -ne 0) { throw 'Defender did not finish cleanly. The import remains staged.' }
    [ordered]@{
        repository=$repository; revision=$metadata.sha; files=$records;
        defender_command=('MpCmdRun.exe -Scan -ScanType 3 -File "' + $staging + '" -DisableRemediation');
        defender_exit_code=0; imported_utc=[DateTime]::UtcNow.ToString('o')
    } | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath (Join-Path $staging 'source.json') -Encoding UTF8

    $targetName = ($repository -replace '/', '--') + '-' + $importName
    $target = Join-Path $root ('models\' + $targetName)
    $resolvedStaging = [IO.Path]::GetFullPath($staging)
    $resolvedTarget = [IO.Path]::GetFullPath($target)
    if (-not $resolvedStaging.StartsWith(($root + '\downloads\'), [StringComparison]::OrdinalIgnoreCase) -or
        -not $resolvedTarget.StartsWith(($root + '\models\'), [StringComparison]::OrdinalIgnoreCase)) {
        throw 'Unexpected import directory.'
    }
    Move-Item -LiteralPath $resolvedStaging -Destination $resolvedTarget
    Write-Host ('Model installed in ' + $resolvedTarget) -ForegroundColor Green
    Write-Host 'Use LLM.cmd to select the model and its matching projector before starting the server.'
}
catch {
    Write-Host ('Error: ' + $_.Exception.Message) -ForegroundColor Red
    exit 1
}

