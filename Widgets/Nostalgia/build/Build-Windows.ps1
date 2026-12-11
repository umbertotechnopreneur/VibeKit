# Build the Nostalgia Windows suite from source.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$WixPath,
    [ValidateSet('local','public')][string]$Channel = $(if ($env:NOSTALGIA_CHANNEL) { $env:NOSTALGIA_CHANNEL } else { 'local' }),
    [string]$OutputDirectory,
    [switch]$Offline
)
$ErrorActionPreference = 'Stop'
$WixPath = (Get-Item -LiteralPath $WixPath -ErrorAction Stop).FullName
if ($Channel -notin 'local','public') { throw "Unknown Nostalgia build channel '$Channel'." }
$family = Split-Path $PSScriptRoot -Parent
$shared = (Resolve-Path -LiteralPath (Join-Path $family '../Shared')).Path
$signer = Join-Path $shared '../../scripts/packaging/Sign-VibeWareDevelopmentFile.ps1'
$managedArtifacts = Join-Path $family 'artifacts'
$artifacts = $managedArtifacts
if ($env:NOSTALGIA_ARTIFACTS) {
    $artifacts = [IO.Path]::GetFullPath([IO.Path]::Combine($family, $env:NOSTALGIA_ARTIFACTS))
}
$run = [guid]::NewGuid().ToString('N').Substring(0,12)
$stage = Join-Path $artifacts "stage/$run/windows/x64"
$payloads = Join-Path $stage 'payloads'
$workRoot = Join-Path $artifacts "work/windows/x64/$run"
New-Item -ItemType Directory -Path $payloads,$workRoot -Force | Out-Null

# Build and sign the MSI in staging, then atomically promote it to the package directory.
function New-EffectInstaller($product, $version, $executableArgument, $payload, $output) {
    $retain = $artifacts -eq $managedArtifacts -and $output -eq (Join-Path $managedArtifacts "packages/$Channel/windows/x64/$product")
    if ($retain) {
        $current = $output
        while ($current.Length -ge $managedArtifacts.Length) {
            $existing = Get-Item -LiteralPath $current -Force -ErrorAction SilentlyContinue
            if ($existing -and ($existing.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
                throw "Managed package output must not traverse a reparse point: $current"
            }
            $current = Split-Path $current -Parent
        }
    }
    New-Item -ItemType Directory -Path $output -Force | Out-Null
    $installer = "$product-$version-windows-x64.msi"
    $wxs = Join-Path $stage "$product.wxs"
    & python (Join-Path $shared 'create-widget-wix.py') $product $version $executableArgument $payload $wxs
    if ($LASTEXITCODE) { throw "$product WiX source generation failed." }
    $stagedMsi = Join-Path $stage $installer
    & (Join-Path $shared 'Build-WindowsMsi.ps1') -WixPath $WixPath -Source $wxs -Output $stagedMsi -IntermediateDirectory (Join-Path $stage "wix/$product") -SkipSigning
    if ($Channel -eq 'local') { & $signer -Path $stagedMsi }

    # Copy next to the destination first so promotion also works across volumes.
    $candidate = Join-Path $output ".$run-$installer"
    $destination = Join-Path $output $installer
    if ((Get-Item -LiteralPath $stagedMsi).Length -eq 0) { throw "Empty MSI: $stagedMsi" }
    [IO.File]::Copy($stagedMsi, $candidate)
    try {
        $lockPath = Join-Path $output '.publish.lock'
        if ($retain) {
            foreach ($path in @($lockPath, $destination)) {
                $existing = Get-Item -LiteralPath $path -Force -ErrorAction SilentlyContinue
                if ($existing -and ($existing.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
                    throw "Managed package path is redirected: $path"
                }
            }
        }
        $lock = [IO.File]::Open($lockPath, 'OpenOrCreate', 'ReadWrite', 'None')
        try {
            [IO.File]::Move($candidate, $destination, $true)
            if ($retain) {
                $pattern = '^{0}-\d+\.\d+\.\d+-windows-x64\.msi$' -f [regex]::Escape($product)
                foreach ($file in Get-ChildItem -LiteralPath $output -File) {
                    if ($file.Name -ne $installer -and $file.Name -match $pattern -and
                        -not ($file.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
                        Remove-Item -LiteralPath $file.FullName -Force
                    }
                }
            }
        } finally { $lock.Dispose() }
    } finally {
        if ([IO.File]::Exists($candidate)) { [IO.File]::Delete($candidate) }
    }
    Write-Output "Package: $destination"

}


try {
    $suite = Get-Content -Raw -LiteralPath (Join-Path $PSScriptRoot 'suite.json') | ConvertFrom-Json
    $project = Join-Path $family 'Launcher/Windows/NostalgiaLauncher.csproj'
    $properties = @('-p:Configuration=Release', '-p:Platform=x64', '-p:RuntimeIdentifier=win-x64',
        '-p:SelfContained=false', '-p:NuGetAudit=false', "-p:NostalgiaBuildDirectory=$workRoot")
    if ($Offline) { $properties += "-p:RestoreSources=$workRoot" }
    & dotnet publish $project @properties -o $payloads | Out-Host
    if ($LASTEXITCODE) { throw 'Nostalgia source publish failed.' }

    $executables = @(Get-ChildItem -LiteralPath $payloads -File -Filter '*.exe' -Recurse)
    if ($executables.Count -ne 1 -or $executables[0].FullName -ne (Join-Path $payloads 'Nostalgia.exe')) {
        throw "Expected only Nostalgia.exe in the suite payload. Found: $($executables.Name -join ', ')."
    }
    if ($Channel -eq 'local') { & $signer -Path $executables[0].FullName | Out-Host }
    $output = if ($OutputDirectory) { $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputDirectory) }
        else { Join-Path $artifacts "packages/$Channel/windows/x64/Nostalgia" }
    New-EffectInstaller 'Nostalgia' $suite.windows_version 'Nostalgia.exe' $payloads $output
} finally {
    # Only remove this invocation's private scratch directories after promotion.
    foreach ($scratch in $workRoot,(Join-Path $artifacts "stage/$run")) {
        $resolved = (Resolve-Path -LiteralPath $scratch).Path
        if ((Split-Path $resolved -Leaf) -ne $run -or
            !$resolved.StartsWith(([IO.Path]::GetFullPath($artifacts).TrimEnd('\') + '\'), [StringComparison]::OrdinalIgnoreCase)) {
            throw "Unexpected build scratch directory: $resolved"
        }
        Remove-Item -LiteralPath $resolved -Recurse -Force -ErrorAction Stop
    }
}
