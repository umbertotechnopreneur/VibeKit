[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$WixPath,
    [string[]]$WixExtensions,
    [ValidateSet('x64','arm64')][string]$Architecture = 'x64',
    [string]$PublishDirectory ,
    [string]$OutputDirectory,
    [ValidateSet('Debug','Release')][string]$Configuration = 'Release',
    [ValidateSet('local','public')][string]$Channel = $(if ($env:GITHUB_ACTIONS -eq 'true') { 'public' } else { 'local' })
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
Import-Module (Join-Path $PSScriptRoot 'Windows-Package.psm1') -Force
$root = Split-Path $PSScriptRoot -Parent
$version = Get-StudioVersion -ProjectRoot $root
if ($Channel -eq 'public' -and $Configuration -ne 'Release') { throw 'Public packages require Release configuration.' }
$artifactRoot = Join-Path $root 'artifacts'
$defaultOutput = Join-Path $artifactRoot "installers/$Channel/windows-$Architecture"
if ($Configuration -eq 'Debug') { $defaultOutput = Join-Path $artifactRoot "installers/local/debug/windows-$Architecture" }
if (-not $PublishDirectory) {
    $PublishDirectory = Join-Path $artifactRoot "windows-$Architecture"
    if ($Configuration -eq 'Debug') { $PublishDirectory = Join-Path $artifactRoot "debug/windows-$Architecture" }
    elseif ($Channel -eq 'public') { $PublishDirectory = Join-Path $artifactRoot "public/windows-$Architecture" }
}
if (-not $OutputDirectory) { $OutputDirectory = $defaultOutput }
$source = [IO.Path]::GetFullPath($PublishDirectory)
$output = [IO.Path]::GetFullPath($OutputDirectory).TrimEnd('\')
$managed = $output -eq [IO.Path]::GetFullPath($defaultOutput)
$name = "StudioControls-$version-windows-$Architecture"
$msi = Join-Path $output "$name.msi"
if ($managed) { Assert-StudioArtifactPath -Path $output -ArtifactRoot $artifactRoot }
elseif (Test-Path -LiteralPath $msi) { throw "Choose a new output directory: $msi" }
Assert-PublishLayout -Directory $source
$signature = Get-AuthenticodeSignature -LiteralPath (Join-Path $source 'StudioControls.Windows.exe')
if ($Channel -eq 'local') {
    $certificate = & (Join-Path $root '../../scripts/packaging/Get-VibeWareDevelopmentCertificate.ps1') -Publisher 'CN=Umberto Giacobbi'
    try {
        if (-not $signature.SignerCertificate -or $signature.SignerCertificate.Thumbprint -ne $certificate.Thumbprint) {
            throw 'The local MSI requires a publish signed with the shared VibeWare development certificate.'
        }
    } finally { $certificate.Dispose() }
} elseif ($signature.Status -ne 'NotSigned') { throw 'Use an unsigned public publish for the public MSI.' }
$stage = Join-Path $output ('.studio-package-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $stage -Force | Out-Null
try {
    $wxs = Join-Path $stage "$name.wxs"
    $stagedMsi = Join-Path $stage "$name.msi"
    & python (Join-Path $PSScriptRoot 'create-wix.py') $source $wxs --architecture $Architecture
    if ($LASTEXITCODE -ne 0) { throw 'Studio Controls WiX source generation failed.' }
    $extensionArgs = @{}
    if ($PSBoundParameters.ContainsKey('WixExtensions')) { $extensionArgs.Extensions = $WixExtensions }
    & (Join-Path $root '../../Widgets/Shared/Build-WindowsMsi.ps1') -WixPath $WixPath -Source $wxs -Output $stagedMsi -IntermediateDirectory (Join-Path $stage 'wix') -SkipSigning -Architecture $Architecture @extensionArgs
    if ($Channel -eq 'local') {
        & (Join-Path $root '../../scripts/packaging/Sign-VibeWareDevelopmentFile.ps1') -Path $stagedMsi -Publisher 'CN=Umberto Giacobbi'
    }
    if ((Get-Item -LiteralPath $stagedMsi).Length -eq 0) { throw 'The staged MSI is empty.' }
    if ($managed) {
        $lockPath = Join-Path $output '.publish.lock'
        Assert-StudioArtifactPath -Path $lockPath -ArtifactRoot $artifactRoot
        $lock = [IO.File]::Open($lockPath, [IO.FileMode]::OpenOrCreate, [IO.FileAccess]::ReadWrite, [IO.FileShare]::None)
        try {
            Assert-StudioArtifactPath -Path $msi -ArtifactRoot $artifactRoot
            [IO.File]::Move($stagedMsi, $msi, $true)
            Get-ChildItem -LiteralPath $output -File -Filter "StudioControls-*-windows-$Architecture.msi" |
                Where-Object { $_.Name -match "^StudioControls-[0-9]+(\.[0-9]+){2,3}-windows-$Architecture\.msi$" -and
                    $_.FullName -ne $msi -and -not ($_.Attributes -band [IO.FileAttributes]::ReparsePoint) } |
                ForEach-Object { Remove-Item -LiteralPath $_.FullName -Force }
        } finally { $lock.Dispose() }
    } else {
        [IO.File]::Move($stagedMsi, $msi)
    }
    if ($Channel -eq 'public') {
        $portable = Join-Path $stage 'portable'
        foreach ($file in Get-PublishFiles -Directory $source) {
            $target = Join-Path $portable ([IO.Path]::GetRelativePath($source, $file.FullName))
            [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($target)) | Out-Null
            Copy-Item -LiteralPath $file.FullName -Destination $target
        }
        $stagedZip = Join-Path $stage "$name-portable.zip"
        & python (Join-Path $root '../../Widgets/Shared/package-portable.py') --payload $portable --executable StudioControls.Windows.exe --architecture $Architecture --native Microsoft.UI.Xaml.dll --output $stagedZip
        if ($LASTEXITCODE -ne 0) { throw 'Studio Controls portable packaging failed.' }
        [IO.File]::Move($stagedZip, (Join-Path $output "$name-portable.zip"), $managed)
    }
    Write-Output "MSI: $msi"
} finally {
    $resolved = (Resolve-Path -LiteralPath $stage).Path
    if ((Split-Path $resolved -Parent) -ne $output -or
        (Split-Path $resolved -Leaf) -notmatch '^\.studio-package-[0-9a-f]{32}$' -or
        ((Get-Item -LiteralPath $resolved).Attributes -band [IO.FileAttributes]::ReparsePoint)) {
        throw "Unexpected package staging directory: $resolved"
    }
    Remove-Item -LiteralPath $resolved -Recurse -Force
}
