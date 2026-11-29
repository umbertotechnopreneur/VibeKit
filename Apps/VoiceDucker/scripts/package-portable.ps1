# VBWR B
# Project: VoiceDucker
# Repository: https://github.com/umbertotechnopreneur/VoiceDucker
# Creator: Umberto Giacobbi | https://umbertogiacobbi.biz
# VibeWare: Human intent, AI execution, and plenty of tokens
# Manifesto: https://umbertogiacobbi.biz/vibeware/manifesto
# Created with AI: OpenAI Codex; portable release packaging, 2026-10-09.
# Human guidance: Umberto Giacobbi requested public Windows x64 and ARM64 ZIPs.
# Evidence: Git history and GitHub Actions; interactive audio checks are separate.
# Copyright (c) 2026 Umberto Giacobbi
# License: MIT - see LICENSE
# VBWR E

[CmdletBinding()]
param(
    [ValidateSet('win-x64', 'win-arm64')]
    [string]$Runtime = 'win-x64'
)

$ErrorActionPreference = 'Stop'
$root = [System.IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$folder = Join-Path $root "artifacts/app/$Runtime"
if (-not (Test-Path -LiteralPath (Join-Path $folder 'VoiceDucker.exe'))) {
    throw 'Build the portable Release app before packaging.'
}
Copy-Item -LiteralPath (Join-Path $root 'README.md'), (Join-Path $root 'LICENSE') -Destination $folder
New-Item -ItemType Directory -Force -Path (Join-Path $folder 'docs/screenshots') | Out-Null
Copy-Item -LiteralPath (Join-Path $root 'docs/RELEASING.md'), (Join-Path $root 'docs/DEVELOPMENT.md') -Destination (Join-Path $folder 'docs')
Copy-Item -LiteralPath (Join-Path $root 'docs/screenshots/main-window.png') -Destination (Join-Path $folder 'docs/screenshots')
& python (Join-Path $PSScriptRoot 'collect-notices.py') --mode nuget --target $Runtime --output (Join-Path $folder 'third-party-notices')
if ($LASTEXITCODE -ne 0) { throw 'Dependency notice collection failed.' }
New-Item -ItemType Directory -Force -Path (Join-Path $folder 'docs/releases') | Out-Null
Copy-Item -LiteralPath (Join-Path $root 'docs/releases/0.2.0.md') -Destination (Join-Path $folder 'docs/releases')
$zip = Join-Path $root "artifacts/VoiceDucker-$Runtime.zip"
& (Join-Path $root '../../scripts/packaging/Sign-VibeWareDevelopmentFile.ps1') -Path (Join-Path $folder 'VoiceDucker.exe') -WhenConfigured
$stagedZip = Join-Path (Split-Path $zip -Parent) ('.' + [guid]::NewGuid() + '.tmp.zip')
try {
    Compress-Archive -Path (Join-Path $folder '*') -DestinationPath $stagedZip
    $hash = (Get-FileHash -LiteralPath $stagedZip -Algorithm SHA256).Hash.ToLowerInvariant()
    "$hash  $([System.IO.Path]::GetFileName($zip))" | Set-Content -LiteralPath "$stagedZip.sha256" -Encoding ascii
    [IO.File]::Move($stagedZip, $zip, $true)
    [IO.File]::Move("$stagedZip.sha256", "$zip.sha256", $true)
}
finally {
    foreach ($file in @($stagedZip, "$stagedZip.sha256")) {
        if (Test-Path -LiteralPath $file) { Remove-Item -LiteralPath $file -Force }
    }
}
Write-Host "Package ready: $zip"
