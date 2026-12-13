# Portable FLUX.2 Klein installer for Windows x64. No administrator access required.
[CmdletBinding()]
param([ValidateSet('both', 'cpu', 'cuda')][string]$Backend = 'both')

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$root = Split-Path -Parent $PSScriptRoot
$destination = Join-Path $root 'runtime\creative'
$staging = Join-Path $root 'downloads\creative-da52b0f'
$defender = Join-Path $env:ProgramFiles 'Windows Defender\MpCmdRun.exe'
$curl = Join-Path $env:WINDIR 'System32\curl.exe'
$backends = if ($Backend -eq 'both') { @('cpu','cuda') } else { @($Backend.ToLowerInvariant()) }
$release = 'https://github.com/leejet/stable-diffusion.cpp/releases/download/master-1236-da52b0f'
$klein = 'https://huggingface.co/black-forest-labs/FLUX.2-klein-4B/resolve/e7b7dc27f91deacad38e78976d1f2b499d76a294'
$qwen = 'https://huggingface.co/Qwen/Qwen3-4B-GGUF/resolve/bc640142c66e1fdd12af0bd68f40445458f3869b'
$encoderName = 'Qwen3-4B-Q4_K_M.gguf'
$encoderHash = '7485fe6f11af29433bc51cab58009521f205840f5b4ae3a32fa7f92e8534fdf5'
$archives = @{
    cpu = @{ Name = 'sd-master-da52b0f-bin-win-cpu-x64.zip'; SHA = '0c45a0dfb7799e6987afb5ea81234f455be16b2dee5a0afcd1bf6415edced0f7' }
    cuda = @{ Name = 'sd-master-da52b0f-bin-win-cuda12-x64.zip'; SHA = '03a971e4261d65a486e55472d1e9181571f2bb5c98214df60657e5d9776c349a' }
    cudart = @{ Name = 'cudart-sd-bin-win-cu12-x64.zip'; SHA = 'fe20366827d357c00797eebb58244dddab7fd9a348d70090c3871004c320f38d' }
}
$runtimeHashes = @{
    cpu = '1FCB4B500B6120BAAD12D93EB3283490A7AFD3D6D41176124C04647AA0CF9179'
    cuda = '9775FDC5FF4AC36CB3DAEE5379B246DE092E35F4D859B381A351861344D5C5A1'
}
$assets = [ordered]@{
    'LICENSE-sd.txt' = @{
        URL = 'https://raw.githubusercontent.com/leejet/stable-diffusion.cpp/da52b0f2ccd6310d0466acc3add1402bdde4d3ed/LICENSE'
        SHA = 'b53fa08f515cb5a6fff7b9fd8fcd0961a4b80df29d74372d25e1f9171aa042ee'
    }
    'models\LICENSE-Klein.txt' = @{ URL = "$klein/LICENSE.md"; SHA = 'ca02bc51900ab07789d1b70283329e7137f5af98f5161c23a1c81fc38a4af1fe' }
    'models\LICENSE-Qwen3.txt' = @{ URL = "$qwen/LICENSE"; SHA = '5de36594c10839788a8c589443a8ef9d8b8d17c65a1b5807206ae037fc36c6bd' }
    'models\flux-2-klein-4b-Q8_0.gguf' = @{
        URL = 'https://huggingface.co/leejet/FLUX.2-klein-4B-GGUF/resolve/3b1f5a9dc3abb32238b053aeb3d823c30afdacbd/flux-2-klein-4b-Q8_0.gguf'
        SHA = '0bba6951258ec8f92d51114a8fa13e66828297bfff58a738f52729b3ef66fa28'
    }
    'models\flux2_ae.safetensors' = @{ URL = "$klein/vae/diffusion_pytorch_model.safetensors"; SHA = 'ca70d2202afe6415bdbcb8793ba8cd99fd159cfe6192381504d6c4d3036e0f04' }
}

function Invoke-CreativeScan([string]$Path) {
    & $defender -Scan -ScanType 3 -File $Path -DisableRemediation
    if ($LASTEXITCODE -ne 0) { throw "Defender did not finish cleanly for $Path. Installation stopped." }
}

function Test-CreativeHash([string]$Path, [string]$Hash) {
    return ([IO.File]::Exists($Path) -and (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash -eq $Hash)
}

function Get-CreativeDownload([string]$Name, [string]$Url, [string]$Hash) {
    $path = Join-Path $staging $Name
    if (-not (Test-CreativeHash $path $Hash)) {
        Write-Host "Downloading $Name"
        & $curl --fail --location --proto '=https' --retry 3 --show-error --progress-bar --output $path $Url
        if ($LASTEXITCODE -ne 0 -or -not (Test-CreativeHash $path $Hash)) {
            throw "The download or SHA-256 verification failed for $Name. Nothing from this file was installed."
        }
    }
    Invoke-CreativeScan $path
}

# SHA-256 over LF-joined, ordinal-sorted lines "filename=UPPERCASE_SHA256".
function Assert-CreativeRuntime([string]$Folder, [string]$Variant) {
    [string[]]$entries = @(Get-ChildItem -LiteralPath $Folder -Force -File |
        Where-Object { $_.Name -ne 'desktop.ini' } |
        ForEach-Object { $_.Name + '=' + (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash })
    [Array]::Sort($entries, [StringComparer]::Ordinal)
    $digest = [Security.Cryptography.SHA256]::Create()
    try {
        $bytes = [Text.Encoding]::UTF8.GetBytes(($entries -join [char]10))
        $hash = [BitConverter]::ToString($digest.ComputeHash($bytes)).Replace('-','')
    }
    finally { $digest.Dispose() }
    if ($hash -ne $runtimeHashes[$Variant]) {
        throw "Unexpected $Variant runtime content. Inspect $Folder before retrying. Existing files were preserved."
    }
    Invoke-CreativeScan $Folder
}

function Install-CreativeRuntime([string]$Variant) {
    $folder = Join-Path $destination $Variant
    if ([IO.Directory]::Exists($folder)) {
        Assert-CreativeRuntime $folder $Variant
        Write-Host "Reusing verified $Variant runtime."
        return
    }
    $parts = @($Variant)
    if ($Variant -eq 'cuda') { $parts += 'cudart' }
    $extraction = Join-Path $staging ($Variant + '-' + [guid]::NewGuid().ToString('N'))
    $null = New-Item -ItemType Directory -Path $extraction
    try {
        foreach ($part in $parts) {
            $info = $archives[$part]
            Get-CreativeDownload "$part.zip" "$release/$($info.Name)" $info.SHA
            $archive = [IO.Compression.ZipFile]::OpenRead((Join-Path $staging "$part.zip"))
            try {
                foreach ($entry in $archive.Entries) {
                    # Skip server binaries and launch scripts. Only allow flat CLI files and notices.
                    if ($entry.FullName -cmatch '^([\w.-]+\.(dll|txt)|sd-cli\.exe)$') {
                        [IO.Compression.ZipFileExtensions]::ExtractToFile($entry, (Join-Path $extraction $entry.Name))
                    }
                }
            }
            finally { $archive.Dispose() }
        }
        Assert-CreativeRuntime $extraction $Variant
        [IO.Directory]::Move($extraction, $folder)
        foreach ($part in $parts) { [IO.File]::Delete((Join-Path $staging "$part.zip")) }
    }
    finally {
        if ([IO.Directory]::Exists($extraction)) {
            foreach ($file in [IO.Directory]::GetFiles($extraction)) { [IO.File]::Delete($file) }
            [IO.Directory]::Delete($extraction, $false)
        }
    }
}

Write-Host "Install local image generation and edits in $destination"
Write-Host "stable-diffusion.cpp master-1236-da52b0f ($Backend, MIT), FLUX.2 Klein 4B Q8_0 and VAE (Apache-2.0)."
Write-Host 'Reuse the verified Qwen3 4B Q4_K_M model or download it (Apache-2.0).'
Write-Host 'Download size up to 8 GB from GitHub and Hugging Face. Use NTFS or exFAT, with at least 10 GB free.'
if ($backends -contains 'cuda') {
    Write-Host 'Includes NVIDIA CUDA 12 runtime libraries. Review https://docs.nvidia.com/cuda/eula/index.html'
}
if ((Read-Host 'Type YES to install the listed components and run targeted Microsoft Defender scans') -cne 'YES') {
    Write-Host 'Image installation cancelled.'
    return
}
if (-not [Environment]::Is64BitProcess) { throw 'Use 64-bit Windows PowerShell on x64 Windows.' }
if (-not [IO.File]::Exists($defender) -or -not [IO.File]::Exists($curl)) { throw 'Windows curl.exe and Microsoft Defender are required.' }
$status = Get-MpComputerStatus
if (-not $status.AntivirusEnabled -or -not $status.AMServiceEnabled) { throw 'Microsoft Defender must be active.' }
Add-Type -AssemblyName System.IO.Compression.FileSystem
$null = [IO.Directory]::CreateDirectory($staging)
$null = [IO.Directory]::CreateDirectory((Join-Path $destination 'models'))

$encoder = $null
$candidates = @((Join-Path $root "models\$encoderName"))
if ([IO.Directory]::Exists((Join-Path $root 'models'))) {
    $candidates += @(Get-ChildItem -LiteralPath (Join-Path $root 'models') -Directory -Filter 'Qwen--Qwen3-4B-GGUF*' |
        Where-Object { $_.Name -match '^[A-Za-z0-9_-]+$' -and -not ($_.Attributes -band [IO.FileAttributes]::ReparsePoint) } |
        ForEach-Object { Join-Path $_.FullName $encoderName })
}
foreach ($candidate in $candidates) {
    if (Test-CreativeHash $candidate $encoderHash) {
        Invoke-CreativeScan $candidate
        $encoder = $candidate.Substring($root.Length + 1)
        Write-Host "Reusing $encoder"
        break
    }
}
if (-not $encoder) {
    $assets["models\$encoderName"] = @{ URL = "$qwen/$encoderName"; SHA = $encoderHash }
}
foreach ($name in $assets.Keys) {
    $file = Join-Path $destination $name
    $info = $assets[$name]
    if ([IO.File]::Exists($file)) {
        if (-not (Test-CreativeHash $file $info.SHA)) { throw "Unexpected file preserved at $file. Inspect it before retrying." }
        Invoke-CreativeScan $file
        continue
    }
    $leaf = [IO.Path]::GetFileName($name)
    Get-CreativeDownload $leaf $info.URL $info.SHA
    [IO.File]::Move((Join-Path $staging $leaf), $file)
}
foreach ($variant in $backends) { Install-CreativeRuntime $variant }
$reference = Join-Path $destination 'encoder.txt'
if ($encoder) { [IO.File]::WriteAllText($reference, $encoder, [Text.UTF8Encoding]::new($false)) }
else { [IO.File]::Delete($reference) }
if ([IO.Directory]::GetFileSystemEntries($staging).Length -eq 0) { [IO.Directory]::Delete($staging, $false) }
Write-Host 'Local image components are ready. Enable images in the launcher when needed.' -ForegroundColor Green
