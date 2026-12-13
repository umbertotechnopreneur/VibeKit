param(
    [Parameter(Mandatory)][string]$Atlas,
    [Parameter(Mandatory)][string]$OutputPath
)

$ErrorActionPreference = 'Stop'
# Use the Windows build host's drawing library only. The widget needs no GDI+ dependency.
$sources = @(
    (Join-Path $PSScriptRoot '..\Windows\NixieLayout.cs')
    (Join-Path $PSScriptRoot 'NixieSprites.cs')
)
Add-Type -Path $sources -ReferencedAssemblies System.Drawing.dll,System.dll
[NixieSprites]::Build($Atlas, $OutputPath)
