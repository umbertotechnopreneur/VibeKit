[CmdletBinding()]
param(
    [Parameter(Mandatory)][psobject]$Imports,
    [ValidateSet('local','public')][string]$Channel = $(if ($env:GITHUB_ACTIONS -eq 'true') { 'public' } else { 'local' })
)
$ErrorActionPreference = 'Stop'
$root = [IO.Path]::GetFullPath((Split-Path -Parent $PSScriptRoot))
. (Join-Path $PSScriptRoot 'Publish-Installer.ps1')
$packages = Join-Path $root '.imports\packages'
$tools = [IO.Path]::GetFullPath($Imports.ToolRoot)
$toolBase = Join-Path $root '.imports\wix-5.0.2'
if (-not $Imports.Prepared -or $Imports.ProjectRoot -ne $root -or $Imports.PackageRoot -ne $packages -or ($tools -ne $toolBase -and -not $tools.StartsWith($toolBase + '-', [StringComparison]::OrdinalIgnoreCase))) { throw 'Prepare Windows packaging imports in this session first.' }
foreach ($group in @(@{Root=$packages; Entries=@($Imports.Packages)}, @{Root=$tools; Entries=@($Imports.Tools)})) {
    if (-not $group.Entries.Count -or @(Get-ChildItem -LiteralPath $group.Root -Recurse -File).Count -ne $group.Entries.Count) { throw 'Import staging changed since preparation.' }
    foreach ($entry in $group.Entries) {
        $file = [IO.Path]::GetFullPath((Join-Path $group.Root $entry.path))
        if (-not $file.StartsWith($group.Root + [IO.Path]::DirectorySeparatorChar,[StringComparison]::OrdinalIgnoreCase) -or -not (Test-Path -LiteralPath $file) -or (Get-FileHash -LiteralPath $file).Hash -ne $entry.sha256) { throw "Unverified import: $file" }
    }
}
$version = ([xml](Get-Content -LiteralPath (Join-Path $root 'Directory.Build.props') -Raw)).Project.PropertyGroup.Version
$run = [DateTime]::UtcNow.ToString('yyyyMMdd-HHmmss-fff')
$stage = Join-Path $root ('artifacts/.windows-distribution-' + [Guid]::NewGuid().ToString('N'))
Assert-OpenAIArtifactPath $root $stage
$payload = Join-Path $stage "OpenAIUsage-$version-windows-x64"
$msi = Join-Path $stage "OpenAIUsage-$version-windows-x64-$run.msi"
New-Item -ItemType Directory -Path $payload -Force | Out-Null
Push-Location $root
try {
    & dotnet restore Windows/OpenAIUsage.Windows.csproj -r win-x64 --packages $packages --source $packages -p:NuGetAudit=false -p:SelfContained=false
    if ($LASTEXITCODE -ne 0) { throw 'Offline restore failed.' }
    & dotnet build Windows/OpenAIUsage.Windows.csproj -t:Rebuild -c Release -r win-x64 --self-contained false --no-restore
    if ($LASTEXITCODE -ne 0) { throw 'Windows source build failed.' }
    & dotnet publish Windows/OpenAIUsage.Windows.csproj -c Release -r win-x64 --self-contained false --no-build --no-restore -o $payload
    if ($LASTEXITCODE -ne 0) { throw 'Windows publish failed.' }
    foreach ($file in @('OpenAIUsage.Windows.exe','OpenAIUsage.Windows.pri','App.xbf','OpenAIUsage.Windows.runtimeconfig.json')) { if (-not (Test-Path -LiteralPath (Join-Path $payload $file))) { throw "Missing $file" } }
    if ((Get-Item (Join-Path $payload 'OpenAIUsage.Windows.dll')).VersionInfo.FileVersion -ne "$version.0") { throw 'Published version mismatch.' }
    $developmentSigner = Join-Path $root '../../scripts/packaging/Sign-VibeWareDevelopmentFile.ps1'
    if ($Channel -eq 'local') { & $developmentSigner -Path (Join-Path $payload 'OpenAIUsage.Windows.exe') -Publisher 'CN=Umberto Giacobbi' }
    $notices = Join-Path $payload 'licenses'
    New-Item -ItemType Directory -Path $notices | Out-Null
    Get-ChildItem -LiteralPath $packages -Directory | ForEach-Object { $id = $_.Name; Get-ChildItem -LiteralPath $_.FullName -Directory | ForEach-Object { $v = $_.Name; Get-ChildItem -LiteralPath $_.FullName -File | Where-Object Name -Match '(?i)^(license|third[-_]?party|notice)' | ForEach-Object { Copy-Item -LiteralPath $_.FullName -Destination (Join-Path $notices "$id-$v-$($_.Name)") } } }
    $wxs = Join-Path $stage 'OpenAIUsage.wxs'
    & python Packaging/package.py wix $payload $wxs
    if ($LASTEXITCODE -ne 0) { throw 'WiX source generation failed.' }
    $uiExtension = Join-Path $tools 'wixtoolset.ui.wixext/wixext5/WixToolset.UI.wixext.dll'
    $netfxExtension = Join-Path $tools 'wixtoolset.netfx.wixext/wixext5/WixToolset.Netfx.wixext.dll'
    & dotnet (Join-Path $tools 'wix/tools/net6.0/any/wix.dll') build $wxs -arch x64 -o $msi -pdbtype none `
        -intermediatefolder (Join-Path $stage 'wix-intermediate') -ext $uiExtension -ext $netfxExtension
    if ($LASTEXITCODE -ne 0) { throw 'MSI build failed.' }
    if ($Channel -eq 'local') { & $developmentSigner -Path $msi -Publisher 'CN=Umberto Giacobbi' }
    & (Join-Path $PSScriptRoot 'Verify-WindowsRequirement.ps1') -PackagePath $msi
    if ($Channel -eq 'public') {
        $zip = Join-Path $stage "OpenAIUsage-$version-windows-x64-portable.zip"
        & python Packaging/package.py zip $payload $zip
        if ($LASTEXITCODE -ne 0) { throw 'Portable ZIP creation or verification failed.' }
        $publishedZip = Publish-OpenAIInstaller $root $zip $Channel
        Write-Output "ZIP: $publishedZip"
    }
    $published = Publish-OpenAIInstaller $root $msi $Channel
    Write-Output "MSI: $published"
} finally {
    Pop-Location
    Assert-OpenAIArtifactPath $root $stage
    Remove-Item -LiteralPath $stage -Recurse -Force
}
