#requires -Version 7.0
# VBWR B
#
# Project: WorkTrail
# Repository: https://github.com/umbertotechnopreneur/WorkTrail
# Creator: Umberto Giacobbi | https://umbertogiacobbi.biz
#
# VibeWare: Human intent, AI execution, and plenty of tokens
# Manifesto: https://umbertogiacobbi.biz/vibeware/manifesto
#
# Modified with AI: OpenAI Codex; added this header on 2026-10-10.
# Human guidance: Umberto Giacobbi; requested VibeWare branding.
#
# Copyright (c) 2026 Umberto Giacobbi
# License: MIT - see LICENSE
# SPDX-License-Identifier: MIT
#
# VBWR E

<#
.SYNOPSIS
Builds one signed or explicitly unsigned WorkTrail MSIX package.

.DESCRIPTION
Uses the shared MeUp packaging contract without sharing implementation files:
artifacts/msix/<debug|store>/<version>/<architecture>. Signed Debug packages
default to the shared development certificate. Signed Store packages require
an explicit certificate thumbprint matching the Store publisher. Successful builds replace superseded packages for the same channel, architecture, identity and signing state.

.EXAMPLE
pwsh -NoProfile -File .\scripts\package-msix.ps1 -CertificateThumbprint <thumbprint>

.EXAMPLE
pwsh -NoProfile -File .\scripts\package-msix.ps1 -Channel Store -Architecture arm64 -Version 1.2.3 -CertificateThumbprint <thumbprint>
#>
[CmdletBinding()]
param(
    [ValidateSet('Debug', 'Store')]
    [string]$Channel = 'Debug',

    [ValidateSet('x64', 'arm64')]
    [string]$Architecture = 'x64',

    [string]$Version,

    [string]$CertificateThumbprint,

    [switch]$Unsigned
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

if ($Unsigned -and -not [string]::IsNullOrWhiteSpace($CertificateThumbprint)) {
    throw 'Unsigned packaging cannot use CertificateThumbprint.'
}

if ($Channel -eq 'Store' -and -not $Unsigned -and [string]::IsNullOrWhiteSpace($CertificateThumbprint)) {
    throw 'Signed MSIX packaging requires CertificateThumbprint. It must identify a certificate whose Subject matches WorkTrail\Package.appxmanifest.'
}

$repositoryRoot = [System.IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$configuration = if ($Channel -eq 'Debug') { 'Debug' } else { 'Release' }
$platform = if ($Architecture -eq 'arm64') { 'ARM64' } else { 'x64' }
$versionDirectory = if ([string]::IsNullOrWhiteSpace($Version)) { 'local' } else { $Version }
if ($versionDirectory -cne 'local' -and $versionDirectory -cnotmatch '^\d+\.\d+\.\d+(?:\.\d+)?$') {
    throw 'Version must be X.Y.Z or X.Y.Z.W.'
}
$artifactsRoot = Join-Path $repositoryRoot 'artifacts'
$channelRoot = Join-Path $artifactsRoot "msix/$($Channel.ToLowerInvariant())"
$packageOutputPath = Join-Path $channelRoot "$versionDirectory/$Architecture"
$workRoot = Join-Path $artifactsRoot ".work/msix/$([guid]::NewGuid().ToString('N'))"
$stagedOutput = Join-Path $workRoot 'package'

function Assert-ArtifactDirectory([string]$Path) {
    $absolute = [IO.Path]::GetFullPath($Path)
    $prefix = $artifactsRoot + [IO.Path]::DirectorySeparatorChar
    if (-not $absolute.StartsWith($prefix, [StringComparison]::OrdinalIgnoreCase)) {
        throw "WorkTrail package directory is outside artifacts: $absolute"
    }
    for ($cursor = $absolute; $cursor.Length -ge $artifactsRoot.Length; $cursor = Split-Path -Parent $cursor) {
        if ((Test-Path -LiteralPath $cursor) -and
            ((Get-Item -LiteralPath $cursor -Force).Attributes -band [IO.FileAttributes]::ReparsePoint)) {
            throw "WorkTrail package directory cannot traverse a link: $cursor"
        }
    }
}

function Get-ArtifactPackage([string]$Directory) {
    Assert-ArtifactDirectory $Directory
    if (-not (Test-Path -LiteralPath $Directory -PathType Container)) { return }
    $items = @(Get-ChildItem -LiteralPath $Directory -Recurse -Force)
    if (@($items | Where-Object LinkType).Count) { return }
    $packages = @($items | Where-Object {
        -not $_.PSIsContainer -and $_.Extension -in '.msix', '.appx' -and
        $_.FullName -notmatch '[\\/]Dependencies[\\/]'
    })
    if ($packages.Count -ne 1) { return }
    $archive = [IO.Compression.ZipFile]::OpenRead($packages[0].FullName)
    try {
        $entry = $archive.GetEntry('AppxManifest.xml')
        if (-not $entry) { return }
        $reader = [IO.StreamReader]::new($entry.Open())
        try { [xml]$manifest = $reader.ReadToEnd() }
        finally { $reader.Dispose() }
        $identity = $manifest.Package.Identity
        [pscustomobject]@{
            Directory = $Directory
            Name = [string]$identity.Name
            Publisher = [string]$identity.Publisher
            Architecture = [string]$identity.ProcessorArchitecture
            Version = [version]$identity.Version
            Signed = $null -ne $archive.GetEntry('AppxSignature.p7x')
        }
    }
    finally { $archive.Dispose() }
}

$arguments = @(
    '-NoProfile',
    '-NonInteractive',
    '-File',
    (Join-Path $PSScriptRoot 'WorkTrail.ps1'),
    '-Action',
    'PackageMsix',
    '-Platform',
    $platform,
    '-Configuration',
    $configuration,
    '-PackageOutputPath',
    $stagedOutput
)

if (-not [string]::IsNullOrWhiteSpace($Version)) {
    $arguments += @('-ReleaseVersion', $Version)
}

if ($Unsigned) {
    $arguments += '-Unsigned'
}
elseif ($CertificateThumbprint) {
    $arguments += @('-PackageCertificateThumbprint', $CertificateThumbprint)
}

Assert-ArtifactDirectory $workRoot
Assert-ArtifactDirectory $packageOutputPath
$preserveBackup = $false
try {
    & pwsh @arguments
    if ($LASTEXITCODE -ne 0) {
        throw "MSIX packaging failed with exit code $LASTEXITCODE."
    }
    $package = Get-ArtifactPackage $stagedOutput
    if ($null -eq $package) { throw 'The validated WorkTrail package is missing.' }

    $priorPackages = @(
        if (Test-Path -LiteralPath $channelRoot) {
            foreach ($directory in Get-ChildItem -LiteralPath $channelRoot -Directory) {
                if ($directory.LinkType -or $directory.Name -cnotmatch '^(local|\d+\.\d+\.\d+(?:\.\d+)?)$') { continue }
                try {
                    $prior = Get-ArtifactPackage (Join-Path $directory.FullName $Architecture)
                    if ($null -ne $prior -and $prior.Name -ceq $package.Name -and
                        $prior.Publisher -ceq $package.Publisher -and $prior.Architecture -eq $Architecture -and
                        $prior.Signed -eq $package.Signed) {
                        $prior
                    }
                }
                catch {
                    Write-Warning "Could not inspect earlier WorkTrail package under $($directory.FullName): $($_.Exception.Message)"
                }
            }
        }
    )
    if (@($priorPackages | Where-Object { $_.Version -gt $package.Version }).Count) {
        throw 'A newer WorkTrail package already exists for this channel, architecture and signing state.'
    }

    $backup = Join-Path $workRoot 'previous'
    if (Test-Path -LiteralPath $packageOutputPath) {
        $previous = $priorPackages | Where-Object Directory -EQ $packageOutputPath
        if (-not $previous -or $previous.Version -ge $package.Version) {
            throw "The destination already contains a current package or unmanaged files: $packageOutputPath"
        }
        [IO.Directory]::Move($packageOutputPath, $backup)
    }
    try {
        [IO.Directory]::CreateDirectory((Split-Path -Parent $packageOutputPath)) | Out-Null
        [IO.Directory]::Move($stagedOutput, $packageOutputPath)
    }
    catch {
        if (Test-Path -LiteralPath $backup) {
            try { [IO.Directory]::Move($backup, $packageOutputPath) }
            catch {
                $preserveBackup = $true
                throw "Could not restore the previous WorkTrail package. Backup: $backup. $($_.Exception.Message)"
            }
        }
        throw
    }

    foreach ($prior in $priorPackages) {
        if ($prior.Directory -ne $packageOutputPath) {
            Assert-ArtifactDirectory $prior.Directory
            Remove-Item -LiteralPath $prior.Directory -Recurse -Force
            $parent = Split-Path -Parent $prior.Directory
            if (-not @(Get-ChildItem -LiteralPath $parent -Force).Count) {
                Remove-Item -LiteralPath $parent -Force
            }
        }
    }
    Write-Host "WorkTrail $Channel MSIX available in $packageOutputPath"
}
finally {
    if (-not $preserveBackup -and (Test-Path -LiteralPath $workRoot)) {
        Assert-ArtifactDirectory $workRoot
        if (@(Get-ChildItem -LiteralPath $workRoot -Recurse -Force | Where-Object LinkType).Count) {
            throw "Unexpected link in WorkTrail package work directory: $workRoot"
        }
        Remove-Item -LiteralPath $workRoot -Recurse -Force
    }
}
