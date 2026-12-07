function Assert-OpenAIArtifactPath([string]$Root, [string]$Path) {
    $relative = [IO.Path]::GetRelativePath($Root, [IO.Path]::GetFullPath($Path))
    if ($relative -notmatch '^artifacts[\\/]' -or $relative -match '(?:^|[\\/])\.\.(?:[\\/]|$)') {
        throw "Package path escapes project artifacts: $Path"
    }
    $current = $Root
    foreach ($part in $relative -split '[\\/]') {
        $current = Join-Path $current $part
        $item = Get-Item -LiteralPath $current -Force -ErrorAction SilentlyContinue
        if ($item -and ($item.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
            throw "Package path is redirected: $current"
        }
    }
}

function Publish-OpenAIInstaller([string]$Root, [string]$Candidate, [string]$Channel) {
    $file = Get-Item -LiteralPath $Candidate
    if ($file.PSIsContainer -or $file.Length -eq 0) { throw "Invalid staged installer: $Candidate" }
    if ($file.Extension -eq '.msi') {
        $platform = if ($file.Name -match '-windows-(x64|arm64)(?:-|\.)') { 'windows-' + $Matches[1] } else { throw 'Missing package architecture.' }
        $pattern = '^OpenAIUsage-[0-9]+(\.[0-9]+){2,3}-windows-(?:x64|arm64)(?:-[0-9]{8}-[0-9]{6}-[0-9]{3})?\.msi$'
    } elseif ($file.Extension -eq '.zip') {
        $platform = if ($file.Name -match '-windows-(x64|arm64)(?:-|\.)') { 'windows-' + $Matches[1] } else { throw 'Missing package architecture.' }
        $pattern = '^OpenAIUsage-[0-9]+(\.[0-9]+){2,3}-windows-(?:x64|arm64)-portable\.zip$'
    } else {
        $platform = 'linux-amd64'
        $pattern = '^openai-usage_[0-9]+(\.[0-9]+){2,3}-1_amd64\.deb$'
    }
    if ($file.Name -notmatch $pattern) { throw "Unexpected package name: $($file.Name)" }
    $output = Join-Path $Root "artifacts/installers/$Channel/$platform"
    Assert-OpenAIArtifactPath $Root $output
    New-Item -ItemType Directory -Path $output -Force | Out-Null
    $destination = Join-Path $output $file.Name
    $lockPath = Join-Path $output '.windows-publisher.lock'
    Assert-OpenAIArtifactPath $Root $lockPath
    $lock = [IO.File]::Open($lockPath, [IO.FileMode]::OpenOrCreate, [IO.FileAccess]::ReadWrite, [IO.FileShare]::None)
    try {
        Assert-OpenAIArtifactPath $Root $destination
        [IO.File]::Move($Candidate, $destination, $true)
        Get-ChildItem -LiteralPath $output -File -Filter "*$($file.Extension)" |
            Where-Object { $_.Name -match $pattern -and $_.FullName -ne $destination -and
                -not ($_.Attributes -band [IO.FileAttributes]::ReparsePoint) } |
            ForEach-Object { Remove-Item -LiteralPath $_.FullName -Force }
    } finally { $lock.Dispose() }
    return $destination
}
