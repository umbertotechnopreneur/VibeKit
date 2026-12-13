# Rebuild the customized interface from the local UI checkout.
# Use -PublishStaged after previewing a source build in artifacts\web-ui-stage.
[CmdletBinding()]
param([switch]$PublishStaged)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$source = Join-Path $root 'ui-source\tools\ui'
$artifacts = Join-Path $root 'artifacts'
$live = Join-Path $artifacts 'web-ui'
$stage = Join-Path $artifacts 'web-ui-stage'
$old = Join-Path $artifacts ('web-ui-old-' + [guid]::NewGuid().ToString('N'))

function Assert-WebDirectory([string]$Path) {
    $item = Get-Item -LiteralPath $Path -Force
    if (-not $item.PSIsContainer -or $item.FullName -ine [IO.Path]::GetFullPath($Path) -or
        ($item.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
        throw "Expected local web directory at $Path"
    }
}

[void][IO.Directory]::CreateDirectory($artifacts)
Assert-WebDirectory $artifacts
if (-not $PublishStaged) {
    if (Test-Path -LiteralPath $stage) { throw "Review existing staged output first: $stage" }
    $vite = Join-Path $source 'node_modules\.bin\vite.cmd'
    if (-not [IO.File]::Exists($vite)) { throw 'The UI checkout and its local build dependencies are required.' }
    $previous = $env:LLAMA_UI_OUT_DIR
    Push-Location $source
    try {
        $env:LLAMA_UI_OUT_DIR = $stage
        & $vite build
        if ($LASTEXITCODE -ne 0) { throw 'The source build failed. The published editor was left in place.' }
    }
    finally {
        $env:LLAMA_UI_OUT_DIR = $previous
        Pop-Location
    }
}
Assert-WebDirectory $stage
foreach ($file in @('index.html','repair-worker.js','ocr-worker.js','_app')) {
    if (-not (Test-Path -LiteralPath (Join-Path $stage $file))) { throw "Incomplete UI build. Missing $file" }
}
$packages = @('repair','ocr')
foreach ($name in $packages) {
    if (Test-Path -LiteralPath (Join-Path $stage $name)) { throw "Keep optional $name files in the live editor only." }
}
$hadLive = Test-Path -LiteralPath $live
if ($hadLive) {
    Assert-WebDirectory $live
    if (Get-ChildItem -LiteralPath $live -Force -Recurse -Attributes ReparsePoint) { throw 'Unexpected link in the live editor.' }
    [IO.Directory]::Move($live,$old)
}
try {
    foreach ($name in $packages) {
        $package = Join-Path $old $name
        if ([IO.Directory]::Exists($package)) { [IO.Directory]::Move($package,(Join-Path $stage $name)) }
    }
    [IO.Directory]::Move($stage,$live)
}
catch {
    foreach ($name in $packages) {
        $package = Join-Path $stage $name
        if ([IO.Directory]::Exists($package)) { [IO.Directory]::Move($package,(Join-Path $old $name)) }
    }
    if ($hadLive) { [IO.Directory]::Move($old,$live) }
    throw
}
if ($hadLive) {
    Assert-WebDirectory $old
    if ([IO.Path]::GetDirectoryName($old) -ine $artifacts -or
        [IO.Path]::GetFileName($old) -notmatch '^web-ui-old-[a-f0-9]{32}$') { throw "Unexpected folder $old" }
    Remove-Item -LiteralPath $old -Recurse -Force
}
Write-Host "Published the chat interface to $live" -ForegroundColor Green
