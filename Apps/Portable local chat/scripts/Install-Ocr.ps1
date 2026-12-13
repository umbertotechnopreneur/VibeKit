# Portable PP-OCRv5 for the browser editor. No Python, npm or global installation.
[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$root = Split-Path -Parent $PSScriptRoot
$web = Join-Path $root 'artifacts\web-ui'
$dest = Join-Path $web 'ocr'
$repair = Join-Path $web 'repair'
$downloads = Join-Path $root 'downloads'
$stage = Join-Path $downloads ('ocr-' + [guid]::NewGuid().ToString('N'))
$archive = Join-Path $downloads 'onnxruntime-web-1.24.3.tgz'
$det = 'https://huggingface.co/PaddlePaddle/PP-OCRv5_mobile_det_onnx/resolve/e6f4fa85f00e168c862bc462aebca69eef9b3d3d'
$rec = 'https://huggingface.co/PaddlePaddle/latin_PP-OCRv5_mobile_rec_onnx/resolve/89d3a50e2c27e2e7cceeab0e944c25c807d5db4f'
$runtime = @('ort.js', 'ort-wasm-simd-threaded.wasm')
$scanner = Join-Path $env:ProgramFiles 'Windows Defender\MpCmdRun.exe'

function Get-OcrDownload([string]$Url, [string]$Path, [string]$Hash) {
    if (-not [IO.File]::Exists($Path)) {
        & curl.exe -fsSL --proto '=https' --retry 3 --connect-timeout 20 --output $Path $Url
        if ($LASTEXITCODE -ne 0) { throw "Download failed for $Url" }
    }
    if ((Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash -ine $Hash) {
        throw "Unexpected SHA-256 for $Path. Installation stopped."
    }
}

function Invoke-OcrScan([string]$Path) {
    & $scanner -Scan -ScanType 3 -File $Path -DisableRemediation
    if ($LASTEXITCODE -ne 0) { throw "Microsoft Defender scan failed for $Path." }
}

function Write-OcrDictionary([string]$Config, [string]$OutputPath) {
    # Only the pinned CTC dictionary is read. Keep repeated labels in model order.
    $utf8 = [Text.UTF8Encoding]::new($false, $true)
    $yaml = [IO.File]::ReadAllText($Config, $utf8)
    $pattern = '(?m)^PostProcess:\r?\n  name: CTCLabelDecode\r?\n  character_dict:\r?\n(?<entries>(?:  - [^\r\n]+\r?\n?)+)'
    $section = [regex]::Match($yaml, $pattern)
    if (-not $section.Success) { throw 'Missing PP-OCRv5 character dictionary.' }
    $labels = [Collections.Generic.List[string]]::new()
    foreach ($line in ($section.Groups['entries'].Value -split '\r?\n')) {
        if (-not $line) { continue }
        $symbol = $line.Substring(4)
        if ($symbol.Length -ge 2 -and $symbol.StartsWith("'") -and $symbol.EndsWith("'")) {
            $symbol = $symbol.Substring(1, $symbol.Length - 2).Replace("''", "'")
        }
        if ($symbol.Length -ne 1 -and -not ($symbol.Length -eq 2 -and [char]::IsSurrogatePair($symbol, 0))) {
            throw 'Unexpected character in PP-OCRv5 dictionary.'
        }
        $labels.Add($symbol)
    }
    if ($labels.Count -ne 836) { throw 'Incomplete PP-OCRv5 character dictionary.' }
    # Class zero is the CTC blank. The browser maps class n > 0 to labels[n - 1].
    if (-not $labels.Contains(' ')) { $labels.Add(' ') }
    $json = ConvertTo-Json -InputObject ($labels.ToArray()) -Compress
    [IO.File]::WriteAllText($OutputPath, $json, $utf8)
}

if (Test-Path -LiteralPath $dest) {
    foreach ($name in ($runtime + @('det.onnx', 'rec.onnx', 'dict.json'))) {
        if (-not [IO.File]::Exists((Join-Path $dest $name))) {
            throw "Incomplete OCR package. Move $dest aside before reinstalling."
        }
    }
    Write-Host 'Local OCR is installed. No download needed.' -ForegroundColor Green
    return
}
$reuse = [IO.File]::Exists((Join-Path $repair $runtime[0])) -and [IO.File]::Exists((Join-Path $repair $runtime[1]))
Write-Host 'Local OCR  |  PaddlePaddle PP-OCRv5 mobile detection and Latin recognition (13 MB, Apache-2.0)'
if ($reuse) { Write-Host 'Reuse ONNX Runtime Web from the local background repair package.' }
else { Write-Host 'Also import ONNX Runtime Web 1.24.3 from npm for local CPU inference.' }
Write-Host ('Destination: ' + $dest)
if ((Read-Host 'Type YES to install and scan with Microsoft Defender') -cne 'YES') { return }
$status = Get-MpComputerStatus
if (-not $status.AntivirusEnabled -or -not $status.AMServiceEnabled -or -not [IO.File]::Exists($scanner)) {
    throw 'Microsoft Defender must be active.'
}

$newArchive = -not $reuse -and -not [IO.File]::Exists($archive)
$null = [IO.Directory]::CreateDirectory($stage)
try {
    if ($reuse) {
        foreach ($name in $runtime) {
            [IO.File]::Copy((Join-Path $repair $name), (Join-Path $stage $name))
        }
    }
    else {
        Get-OcrDownload 'https://registry.npmjs.org/onnxruntime-web/-/onnxruntime-web-1.24.3.tgz' $archive 'd521349a11a1f6012ce6b21fcdafce310b3111bbb7552a1d1f7dcb2714b76d78'
        Invoke-OcrScan $archive
        & tar.exe -xf $archive -C $stage --strip-components 2 package/dist/ort.wasm.bundle.min.mjs package/dist/ort-wasm-simd-threaded.wasm
        if ($LASTEXITCODE -ne 0) { throw 'Cannot extract ONNX Runtime Web with Windows tar.exe.' }
        Rename-Item -LiteralPath (Join-Path $stage 'ort.wasm.bundle.min.mjs') -NewName 'ort.js'
    }
    $config = Join-Path $stage 'inference.yml'
    Get-OcrDownload "$det/inference.onnx" (Join-Path $stage 'det.onnx') 'a431985659dc921974177a95adcfbb90fd9e51989a5e04d70d0b75f597b6e61d'
    Get-OcrDownload "$rec/inference.onnx" (Join-Path $stage 'rec.onnx') '7888113072263cb471b93f66dd5e2ad70548dc526fa1ace760d0d973dd121498'
    Get-OcrDownload "$rec/inference.yml" $config '0bbe984570f597af3638e50bdf2e8276f3ab26a61966096538b3b0d1849f5c84'
    Invoke-OcrScan $stage
    Write-OcrDictionary $config (Join-Path $stage 'dict.json')
    [IO.File]::Delete($config)
    $null = [IO.Directory]::CreateDirectory($web)
    [IO.Directory]::Move($stage, $dest)
    Write-Host 'Local OCR is ready in the image editor.' -ForegroundColor Green
}
finally {
    if ($newArchive) { [IO.File]::Delete($archive) }
    if ([IO.Directory]::Exists($stage)) {
        foreach ($file in [IO.Directory]::GetFiles($stage)) { [IO.File]::Delete($file) }
        [IO.Directory]::Delete($stage, $false)
    }
}
