[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$WixPath,
    [Parameter(Mandatory)][string]$Source,
    [Parameter(Mandatory)][string]$Output,
    [Parameter(Mandatory)][string]$IntermediateDirectory,
    [ValidateSet('x64', 'arm64')][string]$Architecture = 'x64',
    [switch]$SkipSigning,
    [string[]]$Extensions = @('WixToolset.Netfx.wixext/5.0.2', 'WixToolset.UI.wixext/5.0.2')
)
$ErrorActionPreference = 'Stop'
$compiler = (Resolve-Path -LiteralPath $WixPath).Path
$sourcePath = (Resolve-Path -LiteralPath $Source).Path
$outputPath = [IO.Path]::GetFullPath($Output)
$buildDirectory = [IO.Path]::GetFullPath($IntermediateDirectory)
if (Test-Path -LiteralPath $outputPath) { throw "Installer already exists: $outputPath" }

<#
.SYNOPSIS
Run the selected pinned WiX tool and surface tool failures to the caller.
#>
function Invoke-MsiCompiler([string[]]$Arguments) {
    if ([IO.Path]::GetExtension($compiler) -eq '.dll') {
        & dotnet $compiler @Arguments
    } else {
        & $compiler @Arguments
    }
    if ($LASTEXITCODE -ne 0) { throw 'Windows Installer compilation or validation failed.' }
}

# Use existing extension DLLs directly. Package references use the staging cache.
[IO.Directory]::CreateDirectory($buildDirectory) | Out-Null
Push-Location -LiteralPath $buildDirectory
try {
    foreach ($extension in $extensions) {
        if (-not [IO.Path]::IsPathFullyQualified($extension)) {
            Invoke-MsiCompiler @('extension', 'add', $extension)
        }
    }
    $arguments = @('build', $sourcePath, '-arch', $Architecture, '-o', $outputPath, '-pdbtype', 'none', '-intermediatefolder', $buildDirectory)
    foreach ($extension in $extensions) {
        $arguments += '-ext', $extension
    }
    Invoke-MsiCompiler $arguments
} finally {
    Pop-Location
}
if (-not (Test-Path -LiteralPath $outputPath -PathType Leaf)) {
    throw 'Windows Installer compilation did not produce a package.'
}
$installer = New-Object -ComObject WindowsInstaller.Installer
$summary = $installer.SummaryInformation($outputPath, 0)
$template = $summary.Property(7)
if (($template -split ';')[0] -ne $Architecture) {
    throw "MSI template '$template' does not match the requested architecture '$Architecture'."
}
if (-not $SkipSigning) {
    & (Join-Path $PSScriptRoot '../../scripts/packaging/Sign-VibeWareDevelopmentFile.ps1') -Path $outputPath -WhenConfigured
}
Write-Output "MSI: $outputPath"
