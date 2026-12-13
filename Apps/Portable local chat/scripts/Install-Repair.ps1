# Local inpainting assets used by the browser worker. No global npm or Python installation.
[CmdletBinding()]
param()
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$root = Split-Path -Parent $PSScriptRoot
$web = Join-Path $root 'artifacts\web-ui'
$dest = Join-Path $web 'repair'
$downloads = Join-Path $root 'downloads'
$modelHash = '1faef5301d78db7dda502fe59966957ec4b79dd64e16f03ed96913c7a4eb68d6'
$archiveHash = 'd521349a11a1f6012ce6b21fcdafce310b3111bbb7552a1d1f7dcb2714b76d78'
$archive = Join-Path $downloads 'onnxruntime-web-1.24.3.tgz'
$stage = Join-Path $downloads ('repair-' + [guid]::NewGuid().ToString('N'))

function Get-RepairDownload([string]$Url,[string]$Path,[string]$Hash) {
    if (-not (Test-Path -LiteralPath $Path)) {
        & curl.exe -fsSL --retry 3 --connect-timeout 20 --output $Path $Url
        if ($LASTEXITCODE -ne 0) { throw "Download failed for $Url" }
    }
    if ((Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash -ine $Hash) {
        throw "Unexpected SHA256 for $Path. Check the download before retrying."
    }
}

function Invoke-RepairScan([string]$Path) {
    $scanner = Join-Path $env:ProgramFiles 'Windows Defender\MpCmdRun.exe'
    $status = Get-MpComputerStatus
    if (-not $status.AntivirusEnabled -or -not $status.AMServiceEnabled) { throw 'Microsoft Defender must be active.' }
    & $scanner -Scan -ScanType 3 -File $Path -DisableRemediation
    if ($LASTEXITCODE -ne 0) { throw "Defender scan failed for $Path." }
}

if (Test-Path -LiteralPath $dest) {
    foreach ($file in @('ort.js','ort-wasm-simd-threaded.wasm','lama.onnx')) {
        if (-not (Test-Path -LiteralPath (Join-Path $dest $file) -PathType Leaf)) { throw "Incomplete repair package. Move $dest aside before reinstalling." }
    }
    Write-Host 'Background repair is installed. No download needed.' -ForegroundColor Green
    return
}
Write-Host 'Background repair  |  LaMa FP32 (208 MB) and ONNX Runtime Web 1.24.3 (local CPU)'
Write-Host 'Allow 400 MB of disk space during import. Only the selected area is replaced.'
Write-Host ('Destination: ' + $dest)
if ((Read-Host 'Type YES to install and scan with Microsoft Defender') -cne 'YES') { return }
[void][IO.Directory]::CreateDirectory($stage)
Get-RepairDownload 'https://registry.npmjs.org/onnxruntime-web/-/onnxruntime-web-1.24.3.tgz' $archive $archiveHash
Invoke-RepairScan $archive
& tar.exe -xf $archive -C $stage --strip-components 2 package/dist/ort.wasm.bundle.min.mjs package/dist/ort-wasm-simd-threaded.wasm
if ($LASTEXITCODE -ne 0) { throw 'Cannot extract ONNX Runtime Web with Windows tar.exe.' }
Rename-Item -LiteralPath (Join-Path $stage 'ort.wasm.bundle.min.mjs') -NewName 'ort.js'
Write-Host 'Downloading LaMa from Carve/LaMa-ONNX ...'
Get-RepairDownload 'https://huggingface.co/Carve/LaMa-ONNX/resolve/c3c0c9e468934d62e79c329e35d82dd09ff8c444/lama_fp32.onnx' (Join-Path $stage 'lama.onnx') $modelHash
Invoke-RepairScan $stage
[void][IO.Directory]::CreateDirectory($web)
[IO.Directory]::Move($stage,$dest)
Write-Host 'Background repair is available in the image editor.' -ForegroundColor Green
